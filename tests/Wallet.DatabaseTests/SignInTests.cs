using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Sign-in, called through the real API on a real database (ADR 0014): a Holder who has not
/// enrolled gets an enrol-only session; every refusal is the same 401; five wrong passwords
/// in a row lock sign-in for 15 minutes by the app's clock (ADRs 0010, 0011).
/// </summary>
public sealed class SignInTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string GoodPassword = "correct horse battery";
    private const string WrongPassword = "incorrect horse battery";
    private const string CorrelationIdHeader = "X-Correlation-Id";

    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Sign_up_then_sign_in_gives_an_enrol_only_token_that_the_profile_refuses_with_403()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(new MovableClock(Start), cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);

        using var signIn = await SignInAsync(client, name.ToUpperInvariant(), GoodPassword, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        using var body = JsonDocument.Parse(await signIn.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.True(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        var token = body.RootElement.GetProperty("token").GetString()!;
        Assert.NotEqual(SensitiveValue.Redacted, token);
        Assert.Equal(SessionToken.HashLength, SessionToken.Hash(new SensitiveValue(token)).Length);

        using var withToken = await GetProfileAsync(client, token, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, withToken.StatusCode);

        using var withoutToken = await client.GetAsync("/v1/profile", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutToken.StatusCode);
    }

    [Fact]
    public async Task The_profile_answers_the_Username_and_Display_Name_to_a_full_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);

        // No endpoint gives a full session yet, so the store starts one directly.
        await using var context = database.CreateAccountsContext();
        var accountId = await context.Accounts.Where(a => a.UserName == name).Select(a => a.Id).SingleAsync(cancellationToken);
        var session = await new SessionStore(context, clock).StartAsync(accountId, enrolOnly: false, cancellationToken);

        using var response = await GetProfileAsync(client, session.Token.Reveal(), cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.Equal(name, body.RootElement.GetProperty("username").GetString());
        Assert.Equal("Omar", body.RootElement.GetProperty("displayName").GetString());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("malformed")]
    [InlineData("expired")]
    public async Task An_unknown_malformed_or_expired_token_answers_401(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);

        var sent = kind switch
        {
            "unknown" => SessionToken.Create().Reveal(),
            "malformed" => "not a token at all!",
            "expired" => token,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        if (kind == "expired")
        {
            clock.Advance(SessionLimits.EnrolOnly.Total);
        }

        using var response = await GetProfileAsync(client, sent, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_name_a_wrong_password_a_locked_account_and_an_Operator_get_the_same_answer()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(new MovableClock(Start), cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var locked = await SignUpAsync(client, cancellationToken);
        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var wrong = await SignInAsync(client, locked, WrongPassword, cancellationToken);
        }

        // An Operator may sign in since #49, so this one's one-time password was given more
        // than 24 hours ago: the right password, past its end.
        var operatorName = NewName();
        string operatorPassword;
        await using (var context = database.CreateAccountsContext())
        {
            var created = await new OperatorAccounts(context, new MovableClock(Start - TimeSpan.FromHours(25)))
                .CreateAsync(operatorName, cancellationToken);
            operatorPassword = created.Password!.Reveal();
        }

        var answers = new List<string>();
        foreach (var (username, password) in new[]
        {
            (NewName(), GoodPassword),
            ("not a valid name!", GoodPassword),
            (name, WrongPassword),
            (locked, GoodPassword),
            (operatorName, operatorPassword),
        })
        {
            using var response = await SignInAsync(client, username, password, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            answers.Add(await WithoutCorrelationIdAsync(response, cancellationToken));
        }

        Assert.Single(answers.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task After_five_wrong_passwords_the_right_one_is_refused_for_15_minutes_and_then_works()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);

        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var wrong = await SignInAsync(client, name, WrongPassword, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));

        // A wrong try during the lock does not make it longer.
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, WrongPassword, cancellationToken));

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));
    }

    [Fact]
    public async Task After_the_lock_the_count_starts_again()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var wrong = await SignInAsync(client, name, WrongPassword, cancellationToken);
        }

        clock.Advance(AccountSignIn.LockDuration);
        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 1; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, WrongPassword, cancellationToken));
        }

        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));
    }

    [Fact]
    public async Task A_successful_sign_in_sets_the_count_back_to_zero()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(new MovableClock(Start), cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);

        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 1; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, WrongPassword, cancellationToken));
            }

            Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));
        }
    }

    [Fact]
    public async Task Wrong_tries_sent_at_the_same_instant_are_all_counted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(new MovableClock(Start), cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        using var start = new ManualResetEventSlim();

        var tries = Enumerable.Range(0, AccountSignIn.WrongTriesBeforeLock).Select(_ => Task.Run(
            async () =>
            {
                start.Wait(cancellationToken);
                return await SignInStatusAsync(client, name, WrongPassword, cancellationToken);
            },
            cancellationToken)).ToArray();
        start.Set();
        var statuses = await Task.WhenAll(tries);

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, GoodPassword, cancellationToken));
    }

    [Fact]
    public async Task Neither_the_password_nor_the_token_appears_in_the_log()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var log = new CapturedLog();
        await using var app = await StartAsync(new MovableClock(Start), cancellationToken, log);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);

        var token = await SignInForTokenAsync(client, name, cancellationToken);
        using (var wrong = await SignInAsync(client, name, WrongPassword, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using (var profile = await GetProfileAsync(client, token, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode);
        }

        var text = log.Text;
        Assert.NotEmpty(text);
        Assert.DoesNotContain(GoodPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain(WrongPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
    }

    private async Task<WebApplication> StartAsync(MovableClock clock, CancellationToken cancellationToken, CapturedLog? log = null)
    {
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        // The app's clock, moved by the test (ADR 0014).
        builder.Services.AddSingleton<TimeProvider>(clock);
        if (log is not null)
        {
            builder.Logging.SetMinimumLevel(LogLevel.Trace);
            builder.Logging.AddProvider(log);
        }

        var app = WalletApi.Build(builder);
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };

    private static string NewName() => ("n" + Guid.NewGuid().ToString("N"))[..16];

    private static async Task<string> SignUpAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var name = NewName();
        using var response = await client.PostAsJsonAsync(
            "/v1/sign-up",
            new Dictionary<string, string?> { ["username"] = name, ["displayName"] = "Omar", ["password"] = GoodPassword },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return name;
    }

    private static Task<HttpResponseMessage> SignInAsync(
        HttpClient client, string username, string password, CancellationToken cancellationToken) =>
        client.PostAsJsonAsync(
            "/v1/sign-in",
            new Dictionary<string, string?> { ["username"] = username, ["password"] = password },
            cancellationToken);

    private static async Task<HttpStatusCode> SignInStatusAsync(
        HttpClient client, string username, string password, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, cancellationToken);
        return response.StatusCode;
    }

    private static async Task<string> SignInForTokenAsync(HttpClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, name, GoodPassword, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<HttpResponseMessage> GetProfileAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profile");
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return await client.SendAsync(request, cancellationToken);
    }

    // The whole answer as text: its status, headers and body, without what differs between
    // any two answers. That is the correlation ID, in its header and its field, the
    // framework's traceId field, which is the same trace ID with the request's span ID, and
    // the date.
    private static async Task<string> WithoutCorrelationIdAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var correlationId = response.Headers.GetValues(CorrelationIdHeader).Single();
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key is not CorrelationIdHeader and not "Date" and not "Content-Length")
            .OrderBy(header => header.Key, StringComparer.Ordinal)
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}");

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(correlationId, body.RootElement.GetProperty("correlationId").GetString());
        var fields = body.RootElement.EnumerateObject()
            .Where(field => field.Name is not "correlationId" and not "traceId")
            .Select(field => $"{field.Name}={field.Value.GetRawText()}");
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{string.Join("\n", fields)}";
    }

    /// <summary>A clock that stands still until the test moves it (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Every log entry the app writes, as text, with its state and any exception.</summary>
    private sealed class CapturedLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public string Text => string.Join("\n", _entries);

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturedLog log, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                log._entries.Enqueue($"{category} scope: {state}");
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join(" ", pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                    : string.Empty;
                log._entries.Enqueue($"{category} {logLevel}: {formatter(state, exception)} {values} {exception}");
            }
        }
    }
}
