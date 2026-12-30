using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Sign-up, called through the real API on a real database (ADR 0014): a person becomes a
/// Holder, or is Rejected for the first rule they break and nothing is created (BRD 3.1).
/// </summary>
public sealed class SignUpTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string GoodPassword = "correct horse battery";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_valid_sign_up_answers_201_and_stores_a_Holder_with_the_Username_in_lowercase()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();

        using var response = await SignUpAsync(client, name.ToUpperInvariant(), "عمر Khairy", GoodPassword, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(name, body.RootElement.GetProperty("username").GetString());
        Assert.Equal("عمر Khairy", body.RootElement.GetProperty("displayName").GetString());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.False(response.Headers.Contains("Set-Cookie"));

        await using var context = database.CreateAccountsContext();
        var holder = await context.Accounts.SingleAsync(a => a.UserName == name, cancellationToken);
        Assert.Equal(AccountKind.Holder, holder.Kind);
        Assert.Equal("عمر Khairy", holder.DisplayName);
        Assert.Equal(Now, holder.CreatedAt);
    }

    [Fact]
    public async Task The_stored_row_holds_a_hash_of_the_password_and_not_the_password()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();

        using var response = await SignUpAsync(client, name, "Omar", GoodPassword, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var read = new NpgsqlCommand("SELECT row_to_json(account)::text FROM account WHERE user_name = @name", connection);
        read.Parameters.AddWithValue("name", name);
        var row = (string)(await read.ExecuteScalarAsync(cancellationToken))!;
        Assert.DoesNotContain(GoodPassword, row, StringComparison.Ordinal);

        await using var context = database.CreateAccountsContext();
        var holder = await context.Accounts.SingleAsync(a => a.UserName == name, cancellationToken);
        Assert.False(string.IsNullOrEmpty(holder.PasswordHash));
        Assert.NotEqual(GoodPassword, holder.PasswordHash);
        Assert.Equal(
            PasswordVerificationResult.Success,
            new PasswordHasher<Account>().VerifyHashedPassword(holder, holder.PasswordHash!, GoodPassword));
    }

    public static TheoryData<string?, string?, string?, string> BrokenRules => new()
    {
        { "ab", "Omar", GoodPassword, RejectionCode.UsernameInvalid },
        { "omar-khairy", "Omar", GoodPassword, RejectionCode.UsernameInvalid },
        { null, "Omar", GoodPassword, RejectionCode.UsernameInvalid },
        { "{name}", "", GoodPassword, RejectionCode.DisplayNameInvalid },
        { "{name}", "Omar\nKhairy", GoodPassword, RejectionCode.DisplayNameInvalid },
        { "{name}", new string('a', 51), GoodPassword, RejectionCode.DisplayNameInvalid },
        { "{name}", null, GoodPassword, RejectionCode.DisplayNameInvalid },
        { "{name}", "Omar", new string('p', 11), RejectionCode.PasswordInvalid },
        { "{name}", "Omar", new string('p', 129), RejectionCode.PasswordInvalid },
        { "{name}", "Omar", null, RejectionCode.PasswordInvalid },

        // The rules are checked in order: Username, Display Name, then password.
        { "ab", "", "short", RejectionCode.UsernameInvalid },
        { "{name}", "", "short", RejectionCode.DisplayNameInvalid },
    };

    [Theory]
    [MemberData(nameof(BrokenRules))]
    public async Task A_sign_up_that_breaks_a_rule_is_Rejected_with_its_code_and_creates_nothing(
        string? username, string? displayName, string? password, string code)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();
        var sent = username == "{name}" ? name : username;
        var before = await CountAccountsAsync(cancellationToken);

        using var response = await SignUpAsync(client, sent, displayName, password, cancellationToken);

        await AssertRejectedAsync(response, code, cancellationToken);
        Assert.Equal(before, await CountAccountsAsync(cancellationToken));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(128)]
    public async Task A_password_of_12_or_128_characters_is_accepted(int length)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);

        using var response = await SignUpAsync(client, NewName(), "Omar", new string('p', length), cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task A_password_of_only_spaces_is_accepted_as_the_rule_has_no_required_character_types()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);

        using var response = await SignUpAsync(client, NewName(), "Omar", new string(' ', Password.MinimumLength), cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task A_name_that_differs_only_in_capitals_is_taken()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();
        using (var first = await SignUpAsync(client, name, "Omar", GoodPassword, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }

        using var second = await SignUpAsync(client, name.ToUpperInvariant(), "Someone Else", GoodPassword, cancellationToken);

        await AssertRejectedAsync(second, RejectionCode.UsernameTaken, cancellationToken);
        Assert.Equal(1, await CountAccountsNamedAsync(name, cancellationToken));
    }

    [Fact]
    public async Task A_name_an_Operator_has_is_taken()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();
        await using (var context = database.CreateAccountsContext())
        {
            context.Accounts.Add(Account.CreateOperator(name, TimeProvider.System));
            await context.SaveChangesAsync(cancellationToken);
        }

        using var response = await SignUpAsync(client, name, "Omar", GoodPassword, cancellationToken);

        await AssertRejectedAsync(response, RejectionCode.UsernameTaken, cancellationToken);
        Assert.Equal(1, await CountAccountsNamedAsync(name, cancellationToken));
    }

    [Fact]
    public async Task A_broken_password_is_answered_before_a_taken_name()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();
        using (var first = await SignUpAsync(client, name, "Omar", GoodPassword, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }

        using var response = await SignUpAsync(client, name, "Omar", "short", cancellationToken);

        await AssertRejectedAsync(response, RejectionCode.PasswordInvalid, cancellationToken);
    }

    [Fact]
    public async Task Many_sign_ups_with_the_same_name_at_the_same_instant_create_exactly_one_account()
    {
        const int SignUps = 20;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);
        var name = NewName();
        using var start = new ManualResetEventSlim();

        var attempts = Enumerable.Range(0, SignUps).Select(i => Task.Run(
            async () =>
            {
                start.Wait(cancellationToken);
                using var response = await SignUpAsync(client, name, $"Omar {i}", GoodPassword, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                return (response.StatusCode, Body: body);
            },
            cancellationToken)).ToArray();
        start.Set();
        var answers = await Task.WhenAll(attempts);

        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Created);
        var rejected = answers.Where(answer => answer.StatusCode != HttpStatusCode.Created).ToArray();
        Assert.Equal(SignUps - 1, rejected.Length);
        Assert.All(rejected, answer =>
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);
            using var body = JsonDocument.Parse(answer.Body);
            Assert.Equal(RejectionCode.UsernameTaken, body.RootElement.GetProperty(Rejection.CodeField).GetString());
        });
        Assert.Equal(1, await CountAccountsNamedAsync(name, cancellationToken));
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string code, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(code, body.RootElement.GetProperty(Rejection.CodeField).GetString());
    }

    private static Task<HttpResponseMessage> SignUpAsync(
        HttpClient client, string? username, string? displayName, string? password, CancellationToken cancellationToken) =>
        client.PostAsJsonAsync(
            "/v1/sign-up",
            new Dictionary<string, string?>
            {
                ["username"] = username,
                ["displayName"] = displayName,
                ["password"] = password,
            },
            cancellationToken);

    private async Task<int> CountAccountsAsync(CancellationToken cancellationToken)
    {
        await using var context = database.CreateAccountsContext();
        return await context.Accounts.CountAsync(cancellationToken);
    }

    private async Task<int> CountAccountsNamedAsync(string name, CancellationToken cancellationToken)
    {
        await using var context = database.CreateAccountsContext();
        return await context.Accounts.CountAsync(a => a.UserName == name, cancellationToken);
    }

    private async Task<WebApplication> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        // The app's clock, fixed, so the stored time is known (ADR 0014).
        builder.Services.AddSingleton<TimeProvider>(new FixedClock(Now));
        var app = WalletApi.Build(builder);
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };

    private static string NewName() => ("n" + Guid.NewGuid().ToString("N"))[..16];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
