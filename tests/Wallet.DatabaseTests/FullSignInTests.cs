using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Sign-in of a Holder who has enrolled, called through the real API on a real database
/// (ADR 0014): the password and one code from the authenticator app or one recovery code
/// give a full session; each code works once; wrong passwords and wrong codes share one
/// count of five (ADR 0010).
/// </summary>
public sealed class FullSignInTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string GoodPassword = "correct horse battery";
    private const string WrongPassword = "incorrect horse battery";
    private const string CorrelationIdHeader = "X-Correlation-Id";

    private static readonly DateTimeOffset Start = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_password_and_a_code_give_a_full_session_and_the_profile_answers_the_Username_and_Display_Name()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);

        using var signIn = await SignInAsync(client, holder.Name.ToUpperInvariant(), GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken);

        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        using var body = JsonDocument.Parse(await signIn.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.False(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        var token = body.RootElement.GetProperty("token").GetString()!;

        using var profile = await GetProfileAsync(client, token, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        using var profileBody = JsonDocument.Parse(await profile.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(holder.Name, profileBody.RootElement.GetProperty("username").GetString());
        Assert.Equal("Omar", profileBody.RootElement.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task The_same_code_a_second_time_answers_401()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var code = CodeFor(holder.Secret, clock);

        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));

        // Still within its step's window, and an earlier step's code, are refused too.
        clock.Advance(AuthenticatorCode.Step);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));

        // The next step's code works.
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));
    }

    [Fact]
    public async Task The_same_code_sent_at_the_same_instant_gives_exactly_one_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var code = CodeFor(holder.Secret, clock);
        using var start = new ManualResetEventSlim();

        // Fewer than five, so the refused ones cannot lock the account between them.
        var tries = Enumerable.Range(0, AccountSignIn.WrongTriesBeforeLock - 1).Select(_ => Task.Run(
            async () =>
            {
                start.Wait(cancellationToken);
                return await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken);
            },
            cancellationToken)).ToArray();
        start.Set();
        var statuses = await Task.WhenAll(tries);

        Assert.Single(statuses, status => status == HttpStatusCode.OK);
        Assert.All(statuses.Where(status => status != HttpStatusCode.OK), status => Assert.Equal(HttpStatusCode.Unauthorized, status));
    }

    [Fact]
    public async Task A_recovery_code_works_once_and_the_other_nine_still_work()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        Assert.Equal(RecoveryCodes.Count, holder.RecoveryCodes.Count);

        using (var first = await SignInAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            using var body = JsonDocument.Parse(await first.Content.ReadAsStringAsync(cancellationToken));
            Assert.False(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
            using var profile = await GetProfileAsync(client, body.RootElement.GetProperty("token").GetString()!, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken));

        foreach (var other in holder.RecoveryCodes.Skip(1))
        {
            Assert.Equal(
                HttpStatusCode.OK,
                await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: other, cancellationToken: cancellationToken));
        }
    }

    [Fact]
    public async Task The_same_recovery_code_sent_at_the_same_instant_gives_exactly_one_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        using var start = new ManualResetEventSlim();

        var tries = Enumerable.Range(0, AccountSignIn.WrongTriesBeforeLock - 1).Select(_ => Task.Run(
            async () =>
            {
                start.Wait(cancellationToken);
                return await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken);
            },
            cancellationToken)).ToArray();
        start.Set();
        var statuses = await Task.WhenAll(tries);

        Assert.Single(statuses, status => status == HttpStatusCode.OK);
        Assert.All(statuses.Where(status => status != HttpStatusCode.OK), status => Assert.Equal(HttpStatusCode.Unauthorized, status));
    }

    [Fact]
    public async Task A_missing_code_a_wrong_code_and_both_kinds_of_code_answer_the_same_401_as_a_wrong_password()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var notEnrolled = await SignUpAsync(client, cancellationToken);
        var code = CodeFor(holder.Secret, clock);

        var answers = new List<string>();
        foreach (var (username, password, sentCode, sentRecoveryCode) in new[]
        {
            (holder.Name, WrongPassword, code, (string?)null),
            (holder.Name, GoodPassword, null, null),
            (holder.Name, GoodPassword, WrongCodeFor(holder.Secret, clock), null),
            (holder.Name, GoodPassword, null, "BBBBB-BBBBB"),
            (holder.Name, GoodPassword, code, holder.RecoveryCodes[0]),
            (notEnrolled, GoodPassword, code, null),
        })
        {
            using var response = await SignInAsync(client, username, password, sentCode, sentRecoveryCode, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            answers.Add(await WithoutCorrelationIdAsync(response, cancellationToken));
        }

        Assert.Single(answers.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_right_code_with_a_wrong_password_is_not_used_up()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var code = CodeFor(holder.Secret, clock);

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, WrongPassword, code: code, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, WrongPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken));

        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken));
    }

    [Fact]
    public async Task A_mix_of_five_wrong_passwords_and_codes_locks_the_account_for_15_minutes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var wrongCode = WrongCodeFor(holder.Secret, clock);

        foreach (var (password, code, recoveryCode) in new[]
        {
            (WrongPassword, CodeFor(holder.Secret, clock), (string?)null),
            (GoodPassword, wrongCode, null),
            (GoodPassword, null, "BBBBB-BBBBB"),
            (GoodPassword, null, null),
            (WrongPassword, null, holder.RecoveryCodes[0]),
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, password, code, recoveryCode, cancellationToken));
        }

        // Locked: the right password with a right code, or a right recovery code, is refused.
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[1], cancellationToken: cancellationToken));

        clock.Advance(AccountSignIn.LockDuration - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));

        // The recovery code tried during the lock was not used up.
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[1], cancellationToken: cancellationToken));
    }

    [Fact]
    public async Task Only_a_complete_sign_in_sets_the_count_back_to_zero()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);

        // Four wrong tries, then the right password alone: not complete, so it is the fifth.
        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 1; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, WrongPassword, cancellationToken: cancellationToken));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));

        // After the lock, four wrong tries and a complete sign-in, then four more: no lock.
        clock.Advance(AccountSignIn.LockDuration);
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 1; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, WrongPassword, cancellationToken: cancellationToken));
            }

            clock.Advance(AuthenticatorCode.Step);
            Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken));
        }
    }

    [Fact]
    public async Task A_full_session_ends_after_30_minutes_without_use()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var token = await FullTokenAsync(client, holder, clock, cancellationToken);

        clock.Advance(SessionLimits.Holder.WithoutUse - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await ProfileStatusAsync(client, token, cancellationToken));

        // That use moved the limit, so it is 30 minutes from now again.
        clock.Advance(SessionLimits.Holder.WithoutUse - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await ProfileStatusAsync(client, token, cancellationToken));

        clock.Advance(SessionLimits.Holder.WithoutUse);
        Assert.Equal(HttpStatusCode.Unauthorized, await ProfileStatusAsync(client, token, cancellationToken));
    }

    [Fact]
    public async Task A_full_session_used_all_along_ends_12_hours_after_it_started()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var token = await FullTokenAsync(client, holder, clock, cancellationToken);

        var useEvery = SessionLimits.Holder.WithoutUse - TimeSpan.FromMinutes(1);
        var elapsed = TimeSpan.Zero;
        while (elapsed + useEvery < SessionLimits.Holder.Total)
        {
            clock.Advance(useEvery);
            elapsed += useEvery;
            Assert.Equal(HttpStatusCode.OK, await ProfileStatusAsync(client, token, cancellationToken));
        }

        clock.Advance(SessionLimits.Holder.Total - TimeSpan.FromSeconds(1) - elapsed);
        Assert.Equal(HttpStatusCode.OK, await ProfileStatusAsync(client, token, cancellationToken));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await ProfileStatusAsync(client, token, cancellationToken));
    }

    [Fact]
    public async Task No_code_and_no_recovery_code_appears_in_the_log()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        var log = new CapturedLog();
        await using var app = await StartAsync(clock, cancellationToken, log);
        using var client = ClientFor(app);
        var holder = await EnrolledHolderAsync(client, clock, cancellationToken);
        var code = CodeFor(holder.Secret, clock);
        var wrongCode = WrongCodeFor(holder.Secret, clock);

        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: code, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code: wrongCode, cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, recoveryCode: holder.RecoveryCodes[0], cancellationToken: cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, holder.Name, GoodPassword, code, holder.RecoveryCodes[1], cancellationToken));

        var text = log.Text;
        Assert.NotEmpty(text);
        foreach (var sixDigits in new[] { code, wrongCode })
        {
            // Not inside a longer run of hex digits, such as a trace ID, where six digits
            // can turn up by chance.
            Assert.DoesNotMatch(new Regex($"(?<![0-9a-fA-F]){sixDigits}(?![0-9a-fA-F])"), text);
        }

        foreach (var recoveryCode in holder.RecoveryCodes.Take(2))
        {
            Assert.DoesNotContain(recoveryCode, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(recoveryCode.Replace("-", string.Empty, StringComparison.Ordinal), text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(GoodPassword, text, StringComparison.Ordinal);
    }

    private sealed record EnrolledHolder(string Name, string Secret, IReadOnlyList<string> RecoveryCodes);

    // Signs up, signs in, enrols and confirms through the API, then moves the clock one step
    // on, so the code that confirmed is not the one a test signs in with.
    private static async Task<EnrolledHolder> EnrolledHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        using var signIn = await SignInAsync(client, name, GoodPassword, cancellationToken: cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        using var signInBody = JsonDocument.Parse(await signIn.Content.ReadAsStringAsync(cancellationToken));
        var enrolOnly = signInBody.RootElement.GetProperty("token").GetString()!;

        string secret;
        using (var started = await PostAsync(client, "/v1/authenticator", enrolOnly, null, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            using var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
            secret = body.RootElement.GetProperty("secret").GetString()!;
        }

        List<string> recoveryCodes;
        using (var confirmed = await PostAsync(
            client, "/v1/authenticator/confirm", enrolOnly, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using var body = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync(cancellationToken));
            recoveryCodes = body.RootElement.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        }

        clock.Advance(AuthenticatorCode.Step);
        return new EnrolledHolder(name, secret, recoveryCodes);
    }

    private static async Task<string> FullTokenAsync(HttpClient client, EnrolledHolder holder, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, holder.Name, GoodPassword, code: CodeFor(holder.Secret, clock), cancellationToken: cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.False(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static string CodeFor(string secret, TimeProvider clock) =>
        AuthenticatorCode.Compute(new SensitiveValue(secret), AuthenticatorCode.StepAt(clock.GetUtcNow()));

    // A code that no step around now gives.
    private static string WrongCodeFor(string secret, TimeProvider clock)
    {
        var now = AuthenticatorCode.StepAt(clock.GetUtcNow());
        var right = Enumerable.Range(-AuthenticatorCode.StepsEitherSide, (2 * AuthenticatorCode.StepsEitherSide) + 1)
            .Select(offset => AuthenticatorCode.Compute(new SensitiveValue(secret), now + offset))
            .ToHashSet(StringComparer.Ordinal);
        return Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !right.Contains(c));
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

    // Only the fields given are sent, so a missing code is missing from the request.
    private static Task<HttpResponseMessage> SignInAsync(
        HttpClient client,
        string username,
        string password,
        string? code = null,
        string? recoveryCode = null,
        CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, string> { ["username"] = username, ["password"] = password };
        if (code is not null)
        {
            body["code"] = code;
        }

        if (recoveryCode is not null)
        {
            body["recoveryCode"] = recoveryCode;
        }

        return client.PostAsJsonAsync("/v1/sign-in", body, cancellationToken);
    }

    private static async Task<HttpStatusCode> SignInStatusAsync(
        HttpClient client,
        string username,
        string password,
        string? code = null,
        string? recoveryCode = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SignInAsync(client, username, password, code, recoveryCode, cancellationToken);
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> GetProfileAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profile");
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpStatusCode> ProfileStatusAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var response = await GetProfileAsync(client, token, cancellationToken);
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, string path, string token, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return await client.SendAsync(request, cancellationToken);
    }

    // The whole answer as text: its status, headers and body, without what differs between
    // any two answers: the correlation ID, the framework's traceId field and the date.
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
