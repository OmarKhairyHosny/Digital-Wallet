using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Enrolling an authenticator app, called through the real API on a real database
/// (ADR 0014): an enrol-only session starts enrolment and confirms it with a code, gets 10
/// recovery codes once, and every enrol-only session of the account ends (ADR 0010).
/// </summary>
public sealed class EnrolmentTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string GoodPassword = "correct horse battery";

    private static readonly DateTimeOffset Start = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Sign_up_sign_in_enrol_and_confirm_gives_10_different_recovery_codes_and_ends_the_enrol_only_sessions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);
        var otherToken = await SignInForTokenAsync(client, name, cancellationToken);

        var (secret, uri) = await StartEnrolmentAsync(client, token, cancellationToken);
        Assert.Matches("^[A-Z2-7]{32}$", secret);
        Assert.Equal($"otpauth://totp/Digital%20Wallet:{name}?secret={secret}&issuer=Digital%20Wallet&digits=6", uri);

        using var confirm = await ConfirmAsync(client, token, CodeFor(secret, clock), cancellationToken);

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        var codes = await RecoveryCodesOfAsync(confirm, cancellationToken);
        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct(StringComparer.Ordinal).Count());

        foreach (var ended in new[] { token, otherToken })
        {
            using var after = await PostAsync(client, "/v1/authenticator", ended, null, cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        }
    }

    [Fact]
    public async Task Starting_again_before_confirming_replaces_the_secret()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var token = await SignInForTokenAsync(client, await SignUpAsync(client, cancellationToken), cancellationToken);

        var (first, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        var (second, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        Assert.NotEqual(first, second);

        using var withFirst = await ConfirmAsync(client, token, CodeFor(first, clock), cancellationToken);
        await AssertRejectedAsync(withFirst, cancellationToken);

        using var withSecond = await ConfirmAsync(client, token, CodeFor(second, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, withSecond.StatusCode);
    }

    [Fact]
    public async Task The_stored_rows_hold_neither_the_secret_nor_any_recovery_code_in_readable_form()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);
        var (secret, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        using var confirm = await ConfirmAsync(client, token, CodeFor(secret, clock), cancellationToken);
        var codes = await RecoveryCodesOfAsync(confirm, cancellationToken);

        await using var connection = await database.OpenOwnerConnectionAsync(cancellationToken);
        var rows = await RowsAsTextAsync(
            connection,
            """
            SELECT a::text FROM account a WHERE a.user_name = @name
            UNION ALL
            SELECT r::text FROM recovery_code r JOIN account a ON a.id = r.account_id WHERE a.user_name = @name
            """,
            name,
            cancellationToken);

        Assert.Equal(1 + 10, rows.Count);
        var all = string.Join("\n", rows);
        Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        Assert.All(codes, code =>
        {
            Assert.DoesNotContain(code, all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(code.Replace("-", string.Empty, StringComparison.Ordinal), all, StringComparison.OrdinalIgnoreCase);
        });

        var hashes = await RowsAsTextAsync(
            connection,
            "SELECT encode(r.code_hash, 'hex') FROM recovery_code r JOIN account a ON a.id = r.account_id WHERE a.user_name = @name",
            name,
            cancellationToken);
        Assert.Equal(
            codes.Select(c => Convert.ToHexStringLower(RecoveryCodes.Hash(new SensitiveValue(c)))).Order(StringComparer.Ordinal),
            hashes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_wrong_code_is_Rejected_and_the_fifth_locks_the_account()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);
        var (secret, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        var wrong = WrongCodeFor(secret, clock);

        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 1; i++)
        {
            using var rejected = await ConfirmAsync(client, token, wrong, cancellationToken);
            await AssertRejectedAsync(rejected, cancellationToken);
        }

        // Four wrong tries change nothing else: the password still signs in.
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, cancellationToken));

        // The count started again at that sign-in, so five more lock the account.
        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var rejected = await ConfirmAsync(client, token, wrong, cancellationToken);
            await AssertRejectedAsync(rejected, cancellationToken);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, cancellationToken));
        using (var rightWhileLocked = await ConfirmAsync(client, token, CodeFor(secret, clock), cancellationToken))
        {
            await AssertRejectedAsync(rightWhileLocked, cancellationToken);
        }

        clock.Advance(AccountSignIn.LockDuration);
        var freshToken = await SignInForTokenAsync(client, name, cancellationToken);
        using var right = await ConfirmAsync(client, freshToken, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    public async Task The_code_that_confirms_counts_as_used()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);
        var (secret, _) = await StartEnrolmentAsync(client, token, cancellationToken);

        using var confirm = await ConfirmAsync(client, token, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        await using var context = database.CreateAccountsContext();
        var lastStep = await context.Accounts.Where(a => a.UserName == name).Select(a => a.AuthenticatorLastStep).SingleAsync(cancellationToken);
        Assert.Equal(AuthenticatorCode.StepAt(clock.GetUtcNow()), lastStep);
        Assert.False(AuthenticatorCode.TryMatch(
            new SensitiveValue(secret), new SensitiveValue(CodeFor(secret, clock)), clock.GetUtcNow(), lastStep, out _));
    }

    [Fact]
    public async Task An_account_that_has_enrolled_gets_403_from_both_endpoints()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var token = await SignInForTokenAsync(client, name, cancellationToken);
        var (secret, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        using (var confirm = await ConfirmAsync(client, token, CodeFor(secret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        }

        // Signing in with a code is a later ticket, so the store starts a full session directly.
        await using var context = database.CreateAccountsContext();
        var accountId = await context.Accounts.Where(a => a.UserName == name).Select(a => a.Id).SingleAsync(cancellationToken);
        var full = (await new SessionStore(context, clock).StartAsync(accountId, enrolOnly: false, cancellationToken)).Token.Reveal();

        clock.Advance(AuthenticatorCode.Step * 5);
        using var again = await PostAsync(client, "/v1/authenticator", full, null, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        using var confirmAgain = await ConfirmAsync(client, full, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, confirmAgain.StatusCode);
    }

    [Fact]
    public async Task A_wallet_restarted_with_the_same_keys_folder_can_confirm_an_enrolment_started_before()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        using var keys = new TempFolder();
        string token, secret;
        await using (var before = await StartAsync(clock, cancellationToken, keys.Path))
        {
            using var client = ClientFor(before);
            token = await SignInForTokenAsync(client, await SignUpAsync(client, cancellationToken), cancellationToken);
            (secret, _) = await StartEnrolmentAsync(client, token, cancellationToken);
        }

        await using var after = await StartAsync(clock, cancellationToken, keys.Path);
        using var afterClient = ClientFor(after);
        using var confirm = await ConfirmAsync(afterClient, token, CodeFor(secret, clock), cancellationToken);

        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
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

    private static async Task AssertRejectedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(RejectionCode.CurrentCredentialsInvalid, body.RootElement.GetProperty("code").GetString());
    }

    private static async Task<(string Secret, string Uri)> StartEnrolmentAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var response = await PostAsync(client, "/v1/authenticator", token, null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        return (body.RootElement.GetProperty("secret").GetString()!, body.RootElement.GetProperty("otpauthUri").GetString()!);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string token, string code, CancellationToken cancellationToken) =>
        PostAsync(client, "/v1/authenticator/confirm", token, new Dictionary<string, string> { ["code"] = code }, cancellationToken);

    private static async Task<List<string>> RecoveryCodesOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Single(body.RootElement.EnumerateObject());
        return body.RootElement.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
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

    private static async Task<List<string>> RowsAsTextAsync(
        NpgsqlConnection connection, string sql, string name, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("name", name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private async Task<WebApplication> StartAsync(MovableClock clock, CancellationToken cancellationToken, string? keysPath = null)
    {
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        if (keysPath is null)
        {
            TestKeysFolder.GiveTo(builder);
        }
        else
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DataProtectionKeys.KeysPathSetting] = keysPath,
            });
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        // The app's clock, moved by the test (ADR 0014).
        builder.Services.AddSingleton<TimeProvider>(clock);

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

    private static async Task<HttpStatusCode> SignInStatusAsync(HttpClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "/v1/sign-in",
            new Dictionary<string, string?> { ["username"] = name, ["password"] = GoodPassword },
            cancellationToken);
        return response.StatusCode;
    }

    private static async Task<string> SignInForTokenAsync(HttpClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(
            "/v1/sign-in",
            new Dictionary<string, string?> { ["username"] = name, ["password"] = GoodPassword },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
    }

    /// <summary>A clock that stands still until the test moves it (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
