using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Changing one's password (story 30, ADR 0010), through the real API on a real database
/// (ADR 0014): a Holder under <c>PUT /v1/password</c> and an Operator with a full session
/// under <c>PUT /v1/operator/password</c> give the current password, a new one and one
/// second factor; every other session ends and the current one stays. Each test runs once
/// for a Holder and once for an Operator.
/// </summary>
public sealed class PasswordChangeTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string Holder = "Holder";
    private const string Operator = "Operator";
    private const string HolderPassword = "correct horse battery";
    private const string OperatorPassword = "operator horse battery";
    private const string ChangedPassword = "a brand new passphrase";

    private static readonly DateTimeOffset Start = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Kinds => new(Holder, Operator);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task After_a_change_with_a_code_the_old_password_fails_the_new_one_works_and_only_the_current_session_answers(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, other, cancellationToken));

        clock.Advance(AuthenticatorCode.Step);
        using (var changed = await ChangeAsync(
            client, person, person.Token, person.Password, ChangedPassword, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionsStatusAsync(client, person, other, cancellationToken));

        clock.Advance(AuthenticatorCode.Step);
        using (var old = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        }

        var fresh = await SignInAgainAsync(client, clock, person, ChangedPassword, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, fresh, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_code_used_for_a_change_does_not_work_a_second_time(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);
        using (var first = await ChangeAsync(client, person, person.Token, person.Password, ChangedPassword, code: code, cancellationToken: cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        using (var second = await ChangeAsync(
            client, person, person.Token, ChangedPassword, "yet another passphrase", code: code, cancellationToken: cancellationToken))
        {
            await AssertRejectedAsync(second, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        // The second change did nothing: the password is still the first change's.
        Assert.NotNull(await TrySignInAgainAsync(client, clock, person, ChangedPassword, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_change_works_with_a_recovery_code_and_that_recovery_code_does_not_work_a_second_time(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken);
        var recoveryCode = person.RecoveryCodes[0];

        using (var first = await ChangeAsync(
            client, person, person.Token, person.Password, ChangedPassword, recoveryCode: recoveryCode, cancellationToken: cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionsStatusAsync(client, person, other, cancellationToken));

        using (var second = await ChangeAsync(
            client, person, person.Token, ChangedPassword, "yet another passphrase", recoveryCode: recoveryCode, cancellationToken: cancellationToken))
        {
            await AssertRejectedAsync(second, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        // Used up here, it does not sign in either.
        using (var signIn = await SignInWithRecoveryCodeAsync(client, person.Username, ChangedPassword, recoveryCode, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        }

        Assert.NotNull(await TrySignInAgainAsync(client, clock, person, ChangedPassword, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Wrong_or_missing_current_credentials_are_Rejected_and_change_nothing(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);
        var wrongCode = code == "000000" ? "111111" : "000000";
        var recoveryCode = person.RecoveryCodes[0];

        // A wrong current password with a right code, a wrong code, no second factor, and both.
        (string Current, string? Code, string? RecoveryCode)[] attempts =
        [
            ("not the current password", code, null),
            (person.Password, wrongCode, null),
            (person.Password, null, null),
            (person.Password, code, recoveryCode),
        ];
        foreach (var (current, givenCode, givenRecoveryCode) in attempts)
        {
            using var refused = await ChangeAsync(
                client, person, person.Token, current, ChangedPassword, givenCode, givenRecoveryCode, cancellationToken);
            await AssertRejectedAsync(refused, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        // Nothing changed: the other session still answers, and the right code and the
        // recovery code given alongside the refused tries still work.
        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, other, cancellationToken));
        using (var withRecoveryCode = await SignInWithRecoveryCodeAsync(client, person.Username, person.Password, recoveryCode, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, withRecoveryCode.StatusCode);
        }

        using (var withCode = await SignInAsync(client, person.Username, person.Password, code, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, withCode.StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_new_password_that_breaks_the_rule_is_Rejected_and_changes_nothing(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);

        using (var refused = await ChangeAsync(client, person, person.Token, person.Password, "too short", code: code, cancellationToken: cancellationToken))
        {
            await AssertRejectedAsync(refused, RejectionCode.PasswordInvalid, cancellationToken);
        }

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, other, cancellationToken));
        using var signIn = await SignInAsync(client, person.Username, person.Password, code, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Five_wrong_tries_here_lock_sign_in_and_the_change_for_15_minutes(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var wrong = await ChangeAsync(
                client, person, person.Token, "not the current password", ChangedPassword, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);
            await AssertRejectedAsync(wrong, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        var lockedAt = clock.GetUtcNow();

        // While locked, right credentials get the same answers and change nothing.
        clock.Advance(AuthenticatorCode.Step);
        using (var right = await ChangeAsync(
            client, person, person.Token, person.Password, ChangedPassword, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken))
        {
            await AssertRejectedAsync(right, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        clock.Advance(AuthenticatorCode.Step);
        using (var signIn = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        }

        clock.Advance(lockedAt + AccountSignIn.LockDuration - TimeSpan.FromSeconds(1) - clock.GetUtcNow());
        using (var stillLocked = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, stillLocked.StatusCode);
        }

        // After 15 minutes the old password, never changed, signs in again.
        clock.Advance(TimeSpan.FromSeconds(1));
        using var afterLock = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, afterLock.StatusCode);
    }

    [Theory]
    [InlineData(Holder, "/v1/operator/password")]
    [InlineData(Operator, "/v1/password")]
    public async Task A_session_of_the_wrong_kind_gets_403_from_the_other_areas_password(string kind, string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);

        using var refused = await SendAsync(
            client, HttpMethod.Put, path, person.Token, Body(person.Password, ChangedPassword, CodeFor(person.Secret, clock), null), cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.NotNull(await TrySignInAgainAsync(client, clock, person, person.Password, cancellationToken));
    }

    [Fact]
    public async Task A_Holders_enrol_only_session_gets_403_from_the_change()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, null, cancellationToken);

        using var refused = await SendAsync(
            client, HttpMethod.Put, "/v1/password", enrolOnly, Body(HolderPassword, ChangedPassword, null, null), cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInResponseStatusAsync(client, name, HolderPassword, cancellationToken)));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_sign_in_with_a_code_that_checked_the_old_password_before_a_change_starts_no_session(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);

        // The change, made with a recovery code so the sign-in's code stays unused, commits
        // after the sign-in has read and checked the old password: it asks the clock right after.
        var result = await SignInOverlappingAChangeAsync(
            app, clock, person, code, null, () => ChangeAsync(
                client, person, person.Token, person.Password, ChangedPassword, recoveryCode: person.RecoveryCodes[0], cancellationToken: cancellationToken),
            cancellationToken);

        Assert.Null(result.Session);
        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, person.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_sign_in_with_a_recovery_code_that_checked_the_old_password_before_a_change_starts_no_session(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);
        var recoveryCode = person.RecoveryCodes[0];

        var result = await SignInOverlappingAChangeAsync(
            app, clock, person, null, recoveryCode, () => ChangeAsync(
                client, person, person.Token, person.Password, ChangedPassword, code: code, cancellationToken: cancellationToken),
            cancellationToken);

        Assert.Null(result.Session);

        // The refused sign-in did not use up the recovery code: it still works with the new password.
        using var signIn = await SignInWithRecoveryCodeAsync(client, person.Username, ChangedPassword, recoveryCode, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
    }

    // Signs the person in with the old password and the given second factor, straight through
    // AccountSignIn, and makes the change right after the sign-in has checked the password.
    private async Task<Wallet.Accounts.SignInResult> SignInOverlappingAChangeAsync(
        WebApplication app,
        MovableClock clock,
        Person person,
        string? code,
        string? recoveryCode,
        Func<Task<HttpResponseMessage>> change,
        CancellationToken cancellationToken)
    {
        var overlapping = new HookedClock(clock.GetUtcNow(), () =>
        {
            // On the thread pool, so waiting here does not hold up the test's own context.
            using var changed = Task.Run(change).GetAwaiter().GetResult();
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        });

        await using var context = database.CreateAccountsContext();
        var signIn = new AccountSignIn(
            context,
            new PasswordHasher<Account>(),
            app.Services.GetRequiredService<IAuthenticatorSecretProtector>(),
            new SessionStore(context, overlapping),
            overlapping);
        return await signIn.SignInAsync(
            person.Username,
            new SensitiveValue(person.Password),
            code is null ? null : new SensitiveValue(code),
            recoveryCode is null ? null : new SensitiveValue(recoveryCode),
            cancellationToken);
    }

    /// <summary>A person with a full session, what they need to sign in again, and their recovery codes.</summary>
    private sealed record Person(
        string Username, string Password, string Secret, IReadOnlyList<string> RecoveryCodes, string Token, string PasswordPath, string SessionsPath);

    private async Task<Person> FullPersonAsync(string kind, HttpClient client, MovableClock clock, CancellationToken cancellationToken) =>
        kind == Holder
            ? await FullHolderAsync(client, clock, cancellationToken)
            : await FullOperatorAsync(client, clock, cancellationToken);

    // Signs up, enrols an authenticator app and signs in with a code.
    private static async Task<Person> FullHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, null, cancellationToken);
        var (secret, recoveryCodes) = await EnrolAsync(client, "/v1/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, HolderPassword, secret, recoveryCodes, string.Empty, "/v1/password", "/v1/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken) };
    }

    // Creates an Operator with the command, signs in with the one-time password, sets a
    // password, enrols and signs in with a code.
    private async Task<Person> FullOperatorAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, null, cancellationToken);
        using (var set = await SendAsync(
            client, HttpMethod.Put, "/v1/operator/password", enrolOnly, Body(oneTimePassword, OperatorPassword, null, null), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        var (secret, recoveryCodes) = await EnrolAsync(client, "/v1/operator/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, OperatorPassword, secret, recoveryCodes, string.Empty, "/v1/operator/password", "/v1/operator/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, person.Password, cancellationToken) };
    }

    // A new session for the person, signed in with the next authenticator code.
    private static async Task<string> SignInAgainAsync(
        HttpClient client, MovableClock clock, Person person, string password, CancellationToken cancellationToken) =>
        await TrySignInAgainAsync(client, clock, person, password, cancellationToken)
            ?? throw new InvalidOperationException("The sign-in was refused.");

    private static async Task<string?> TrySignInAgainAsync(
        HttpClient client, MovableClock clock, Person person, string password, CancellationToken cancellationToken)
    {
        clock.Advance(AuthenticatorCode.Step);
        using var response = await SignInAsync(client, person.Username, password, CodeFor(person.Secret, clock), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return null;
        }

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString();
    }

    private static async Task<(string Secret, IReadOnlyList<string> RecoveryCodes)> EnrolAsync(
        HttpClient client, string startPath, string enrolOnly, TimeProvider clock, CancellationToken cancellationToken)
    {
        string secret;
        using (var started = await SendAsync(client, HttpMethod.Post, startPath, enrolOnly, null, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            using var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
            secret = body.RootElement.GetProperty("secret").GetString()!;
        }

        using var confirmed = await SendAsync(
            client, HttpMethod.Post, startPath + "/confirm", enrolOnly, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using var confirmedBody = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync(cancellationToken));
        var recoveryCodes = confirmedBody.RootElement.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        return (secret, recoveryCodes);
    }

    private async Task<(string Name, string Password)> CreateOperatorAsync(TimeProvider clock, CancellationToken cancellationToken)
    {
        var name = "op_" + Guid.NewGuid().ToString("N")[..12];
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await AdminCommands.RunAsync(["create-operator", name], database.Setting, clock, output, error, cancellationToken);
        Assert.True(exitCode == 0, $"create-operator exited with {exitCode}: {error}");
        return (name, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1]);
    }

    private static async Task<string> SignUpAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var name = ("n" + Guid.NewGuid().ToString("N"))[..16];
        using var response = await client.PostAsJsonAsync(
            "/v1/sign-up",
            new Dictionary<string, string?> { ["username"] = name, ["displayName"] = "Omar", ["password"] = HolderPassword },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return name;
    }

    private static async Task<string> SignInForTokenAsync(
        HttpClient client, string username, string password, string? code, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, code, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<HttpStatusCode> SignInResponseStatusAsync(
        HttpClient client, string username, string password, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, null, cancellationToken);
        return response.StatusCode;
    }

    private static Task<HttpResponseMessage> SignInAsync(
        HttpClient client, string username, string password, string? code, CancellationToken cancellationToken)
    {
        var request = new Dictionary<string, string> { ["username"] = username, ["password"] = password };
        if (code is not null)
        {
            request["code"] = code;
        }

        return client.PostAsJsonAsync("/v1/sign-in", request, cancellationToken);
    }

    private static Task<HttpResponseMessage> SignInWithRecoveryCodeAsync(
        HttpClient client, string username, string password, string recoveryCode, CancellationToken cancellationToken) =>
        client.PostAsJsonAsync(
            "/v1/sign-in",
            new Dictionary<string, string> { ["username"] = username, ["password"] = password, ["recoveryCode"] = recoveryCode },
            cancellationToken);

    private static string CodeFor(string secret, TimeProvider clock) =>
        AuthenticatorCode.Compute(new SensitiveValue(secret), AuthenticatorCode.StepAt(clock.GetUtcNow()));

    private static Dictionary<string, string> Body(string currentPassword, string newPassword, string? code, string? recoveryCode)
    {
        var body = new Dictionary<string, string> { ["currentPassword"] = currentPassword, ["newPassword"] = newPassword };
        if (code is not null)
        {
            body["code"] = code;
        }

        if (recoveryCode is not null)
        {
            body["recoveryCode"] = recoveryCode;
        }

        return body;
    }

    private static Task<HttpResponseMessage> ChangeAsync(
        HttpClient client,
        Person person,
        string token,
        string currentPassword,
        string newPassword,
        string? code = null,
        string? recoveryCode = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(client, HttpMethod.Put, person.PasswordPath, token, Body(currentPassword, newPassword, code, recoveryCode), cancellationToken);

    private static async Task<HttpStatusCode> SessionsStatusAsync(HttpClient client, Person person, string token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, HttpMethod.Get, person.SessionsPath, token, null, cancellationToken);
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string token, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string code, CancellationToken cancellationToken)
    {
        Assert.Equal(Rejection.Status, (int)response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(code, body.RootElement.GetProperty(Rejection.CodeField).GetString());
    }

    private async Task<WebApplication> StartAsync(MovableClock clock, CancellationToken cancellationToken)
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

        var app = WalletApi.Build(builder);
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };

    /// <summary>A clock that stands still until the test moves it (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>A clock that stands still and runs an action the first time it is asked.</summary>
    private sealed class HookedClock(DateTimeOffset now, Action onFirstRead) : TimeProvider
    {
        private Action? _pending = onFirstRead;

        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Exchange(ref _pending, null)?.Invoke();
            return now;
        }
    }
}
