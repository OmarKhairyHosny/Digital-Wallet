using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Changing one's authenticator app (story 30, ADR 0010), through the real API on a real
/// database (ADR 0014): with a full session, <c>POST /v1/authenticator</c> (for an Operator,
/// <c>/v1/operator/authenticator</c>) with the current password and one second factor starts
/// the change, and the confirmation with a code from the new app finishes it, gives 10 new
/// recovery codes and ends every other session. Each test runs once for a Holder and once for
/// an Operator.
/// </summary>
public sealed class AuthenticatorChangeTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string Holder = "Holder";
    private const string Operator = "Operator";
    private const string HolderPassword = "correct horse battery";
    private const string OperatorPassword = "operator horse battery";

    private static readonly DateTimeOffset Start = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Kinds => new(Holder, Operator);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task After_a_change_the_old_apps_codes_and_all_old_recovery_codes_fail_the_new_ones_work_and_only_the_current_session_answers(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, other, cancellationToken));

        clock.Advance(AuthenticatorCode.Step);
        var newSecret = await StartChangeAsync(client, person, person.Token, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);
        Assert.NotEqual(person.Secret, newSecret);

        // The new app's code at the same step as the old app's code that started the change.
        IReadOnlyList<string> newRecoveryCodes;
        using (var confirmed = await ConfirmAsync(client, person, person.Token, CodeFor(newSecret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            newRecoveryCodes = await RecoveryCodesOfAsync(confirmed, cancellationToken);
        }

        Assert.Equal(RecoveryCodes.Count, newRecoveryCodes.Count);
        Assert.Equal(RecoveryCodes.Count, newRecoveryCodes.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(newRecoveryCodes.Intersect(person.RecoveryCodes, StringComparer.Ordinal));

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionsStatusAsync(client, person, other, cancellationToken));

        clock.Advance(AuthenticatorCode.Step);
        using (var oldApp = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldApp.StatusCode);
        }

        // Every old recovery code fails. Each failure is a wrong try, so a sign-in with the new
        // app after every three sets the count back before it reaches the lock.
        var changed = person with { Secret = newSecret };
        foreach (var oldRecoveryCodes in person.RecoveryCodes.Chunk(3))
        {
            foreach (var oldRecoveryCode in oldRecoveryCodes)
            {
                using var old = await SignInWithRecoveryCodeAsync(client, person.Username, person.Password, oldRecoveryCode, cancellationToken);
                Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
            }

            var fresh = await SignInAgainAsync(client, clock, changed, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, fresh, cancellationToken));
        }

        using var newRecovery = await SignInWithRecoveryCodeAsync(client, person.Username, person.Password, newRecoveryCodes[0], cancellationToken);
        Assert.Equal(HttpStatusCode.OK, newRecovery.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task An_unconfirmed_change_changes_nothing(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        var newSecret = await StartChangeAsync(client, person, person.Token, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, other, cancellationToken));

        // The old app still signs in, and the new one does not.
        clock.Advance(AuthenticatorCode.Step);
        using (var newApp = await SignInAsync(client, person.Username, person.Password, CodeFor(newSecret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, newApp.StatusCode);
        }

        Assert.NotNull(await TrySignInAgainAsync(client, clock, person, cancellationToken));

        foreach (var recoveryCode in person.RecoveryCodes)
        {
            using var old = await SignInWithRecoveryCodeAsync(client, person.Username, person.Password, recoveryCode, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_person_signed_in_with_a_recovery_code_can_replace_the_app_with_another_recovery_code(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        // The app is lost: the person signs in with one recovery code and replaces it with another.
        string token;
        using (var signIn = await SignInWithRecoveryCodeAsync(client, person.Username, person.Password, person.RecoveryCodes[0], cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
            token = await TokenOfAsync(signIn, cancellationToken);
        }

        var newSecret = await StartChangeAsync(client, person, token, recoveryCode: person.RecoveryCodes[1], cancellationToken: cancellationToken);

        // That recovery code is used up by the start.
        using (var again = await SendStartAsync(client, person, token, person.Password, null, person.RecoveryCodes[1], cancellationToken))
        {
            await AssertRejectedAsync(again, cancellationToken);
        }

        clock.Advance(AuthenticatorCode.Step);
        using (var confirmed = await ConfirmAsync(client, person, token, CodeFor(newSecret, clock), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await SessionsStatusAsync(client, person, token, cancellationToken));
        Assert.NotNull(await TrySignInAgainAsync(client, clock, person with { Secret = newSecret }, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Wrong_or_missing_current_credentials_are_Rejected_and_a_used_code_does_not_start_a_second_time(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        var code = CodeFor(person.Secret, clock);
        var attempts = new (string Password, string? Code, string? RecoveryCode)[]
        {
            ("not the current password", code, null),
            (person.Password, null, null),
            (person.Password, code, person.RecoveryCodes[0]),
        };
        foreach (var (password, attemptCode, recoveryCode) in attempts)
        {
            using var wrong = await SendStartAsync(client, person, person.Token, password, attemptCode, recoveryCode, cancellationToken);
            await AssertRejectedAsync(wrong, cancellationToken);
        }

        _ = await StartChangeAsync(client, person, person.Token, code: code, cancellationToken: cancellationToken);
        using var reused = await SendStartAsync(client, person, person.Token, person.Password, code, null, cancellationToken);
        await AssertRejectedAsync(reused, cancellationToken);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Starting_again_replaces_a_change_not_yet_confirmed(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        var first = await StartChangeAsync(client, person, person.Token, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        var second = await StartChangeAsync(client, person, person.Token, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);
        Assert.NotEqual(first, second);

        using (var withFirst = await ConfirmAsync(client, person, person.Token, CodeFor(first, clock), cancellationToken))
        {
            await AssertRejectedAsync(withFirst, cancellationToken);
        }

        using var withSecond = await ConfirmAsync(client, person, person.Token, CodeFor(second, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, withSecond.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Five_wrong_tries_in_either_step_lock_sign_in_and_the_change_for_15_minutes(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        var newSecret = await StartChangeAsync(client, person, person.Token, code: CodeFor(person.Secret, clock), cancellationToken: cancellationToken);

        // Two wrong starts and three wrong confirmations: five in a row.
        for (var i = 0; i < 2; i++)
        {
            using var wrong = await SendStartAsync(
                client, person, person.Token, "not the current password", CodeFor(person.Secret, clock), null, cancellationToken);
            await AssertRejectedAsync(wrong, cancellationToken);
        }

        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock - 2; i++)
        {
            using var wrong = await ConfirmAsync(client, person, person.Token, WrongCodeFor(newSecret, clock), cancellationToken);
            await AssertRejectedAsync(wrong, cancellationToken);
        }

        var lockedAt = clock.GetUtcNow();

        // While locked, right ones get the same answer and change nothing.
        clock.Advance(AuthenticatorCode.Step);
        using (var rightConfirm = await ConfirmAsync(client, person, person.Token, CodeFor(newSecret, clock), cancellationToken))
        {
            await AssertRejectedAsync(rightConfirm, cancellationToken);
        }

        using (var rightStart = await SendStartAsync(client, person, person.Token, person.Password, CodeFor(person.Secret, clock), null, cancellationToken))
        {
            await AssertRejectedAsync(rightStart, cancellationToken);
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

        // After 15 minutes the old app, never replaced, signs in again.
        clock.Advance(TimeSpan.FromSeconds(1));
        using var afterLock = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, afterLock.StatusCode);
    }

    /// <summary>A person with a full session, what they need to sign in again, and their recovery codes.</summary>
    private sealed record Person(
        string Username, string Password, string Secret, IReadOnlyList<string> RecoveryCodes, string Token, string AuthenticatorPath, string SessionsPath);

    private async Task<Person> FullPersonAsync(string kind, HttpClient client, MovableClock clock, CancellationToken cancellationToken) =>
        kind == Holder
            ? await FullHolderAsync(client, clock, cancellationToken)
            : await FullOperatorAsync(client, clock, cancellationToken);

    // Signs up, enrols an authenticator app and signs in with a code.
    private static async Task<Person> FullHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, cancellationToken);
        var (secret, recoveryCodes) = await EnrolAsync(client, "/v1/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, HolderPassword, secret, recoveryCodes, string.Empty, "/v1/authenticator", "/v1/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, cancellationToken) };
    }

    // Creates an Operator with the command, signs in with the one-time password, sets a
    // password, enrols and signs in with a code.
    private async Task<Person> FullOperatorAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);
        using (var set = await SendAsync(
            client,
            HttpMethod.Put,
            "/v1/operator/password",
            enrolOnly,
            new Dictionary<string, string> { ["currentPassword"] = oneTimePassword, ["newPassword"] = OperatorPassword },
            cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        var (secret, recoveryCodes) = await EnrolAsync(client, "/v1/operator/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, OperatorPassword, secret, recoveryCodes, string.Empty, "/v1/operator/authenticator", "/v1/operator/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, cancellationToken) };
    }

    // A new session for the person, signed in with the next code of their app.
    private static async Task<string> SignInAgainAsync(HttpClient client, MovableClock clock, Person person, CancellationToken cancellationToken) =>
        await TrySignInAgainAsync(client, clock, person, cancellationToken)
            ?? throw new InvalidOperationException("The sign-in was refused.");

    private static async Task<string?> TrySignInAgainAsync(HttpClient client, MovableClock clock, Person person, CancellationToken cancellationToken)
    {
        clock.Advance(AuthenticatorCode.Step);
        using var response = await SignInAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken);
        return response.StatusCode == HttpStatusCode.OK ? await TokenOfAsync(response, cancellationToken) : null;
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
        return (secret, await RecoveryCodesOfAsync(confirmed, cancellationToken));
    }

    // Starts a change of app, which must be done, and gives the new app's secret.
    private static async Task<string> StartChangeAsync(
        HttpClient client, Person person, string token, string? code = null, string? recoveryCode = null, CancellationToken cancellationToken = default)
    {
        using var response = await SendStartAsync(client, person, token, person.Password, code, recoveryCode, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        var secret = body.RootElement.GetProperty("secret").GetString()!;
        Assert.Equal(
            $"otpauth://totp/Digital%20Wallet:{person.Username}?secret={secret}&issuer=Digital%20Wallet&digits=6",
            body.RootElement.GetProperty("otpauthUri").GetString());
        return secret;
    }

    private static Task<HttpResponseMessage> SendStartAsync(
        HttpClient client, Person person, string token, string currentPassword, string? code, string? recoveryCode, CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, string> { ["currentPassword"] = currentPassword };
        if (code is not null)
        {
            body["code"] = code;
        }

        if (recoveryCode is not null)
        {
            body["recoveryCode"] = recoveryCode;
        }

        return SendAsync(client, HttpMethod.Post, person.AuthenticatorPath, token, body, cancellationToken);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Person person, string token, string code, CancellationToken cancellationToken) =>
        SendAsync(client, HttpMethod.Post, person.AuthenticatorPath + "/confirm", token, new Dictionary<string, string> { ["code"] = code }, cancellationToken);

    private static async Task<IReadOnlyList<string>> RecoveryCodesOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Single(body.RootElement.EnumerateObject());
        return body.RootElement.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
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

    private static async Task<string> SignInForTokenAsync(HttpClient client, string username, string password, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TokenOfAsync(response, cancellationToken);
    }

    private static async Task<string> TokenOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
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

    // A code that no step around now gives.
    private static string WrongCodeFor(string secret, TimeProvider clock)
    {
        var now = AuthenticatorCode.StepAt(clock.GetUtcNow());
        var right = Enumerable.Range(-AuthenticatorCode.StepsEitherSide, (2 * AuthenticatorCode.StepsEitherSide) + 1)
            .Select(offset => AuthenticatorCode.Compute(new SensitiveValue(secret), now + offset))
            .ToHashSet(StringComparer.Ordinal);
        return Enumerable.Range(0, 1_000_000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).First(c => !right.Contains(c));
    }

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

    private static async Task AssertRejectedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Assert.Equal(Rejection.Status, (int)response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(RejectionCode.CurrentCredentialsInvalid, body.RootElement.GetProperty(Rejection.CodeField).GetString());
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
}
