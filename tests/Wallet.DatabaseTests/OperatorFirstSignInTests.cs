using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// An Operator's first sign-in (stories 33 and 34), through the <c>Wallet.Admin</c> command
/// and the real API on a real database (ADR 0014): the one-time password gives an enrol-only
/// session, the Operator sets a password, enrols an authenticator app as a Holder does, and
/// then signs in with the password and a code for a full Operator session (ADRs 0010, 0011).
/// </summary>
public sealed class OperatorFirstSignInTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string NewPassword = "operator horse battery";
    private const string HolderPassword = "correct horse battery";
    private const string CorrelationIdHeader = "X-Correlation-Id";
    private const string PasswordPath = "/v1/operator/password";
    private const string StartPath = "/v1/operator/authenticator";
    private const string ConfirmPath = "/v1/operator/authenticator/confirm";

    private static readonly DateTimeOffset Start = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_sign_in_set_a_password_enrol_and_sign_in_again_with_a_code_gives_a_full_Operator_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);

        using var firstSignIn = await SignInAsync(client, name.ToUpperInvariant(), oneTimePassword, cancellationToken: cancellationToken);
        Assert.Equal(HttpStatusCode.OK, firstSignIn.StatusCode);
        using (var body = JsonDocument.Parse(await firstSignIn.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.True(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        }

        var enrolOnly = await TokenOfAsync(firstSignIn, cancellationToken);

        // Until the password is set, the two authenticator endpoints answer 403.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Post, StartPath, enrolOnly, null, cancellationToken));
        Assert.Equal(
            HttpStatusCode.Forbidden,
            await StatusAsync(client, HttpMethod.Post, ConfirmPath, enrolOnly, new Dictionary<string, string> { ["code"] = "123456" }, cancellationToken));

        using (var set = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody(oneTimePassword, NewPassword), cancellationToken))
        {
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        // The enrol-only session stays usable for the next step.
        var secret = await StartEnrolmentAsync(client, enrolOnly, cancellationToken);
        using (var confirmed = await SendAsync(
            client, HttpMethod.Post, ConfirmPath, enrolOnly, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using var body = JsonDocument.Parse(await confirmed.Content.ReadAsStringAsync(cancellationToken));
            Assert.Equal(RecoveryCodes.Count, body.RootElement.GetProperty("recoveryCodes").GetArrayLength());
        }

        clock.Advance(AuthenticatorCode.Step);
        using var fullSignIn = await SignInAsync(client, name, NewPassword, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, fullSignIn.StatusCode);
        using (var body = JsonDocument.Parse(await fullSignIn.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.False(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        }

        var full = await TokenOfAsync(fullSignIn, cancellationToken);
        await using var context = database.CreateAccountsContext();
        var owner = await new SessionStore(context, clock).FindAsync(new SensitiveValue(full), cancellationToken);
        Assert.NotNull(owner);
        Assert.Equal(AccountKind.Operator, owner.Kind);
        Assert.False(owner.EnrolOnly);
    }

    [Fact]
    public async Task A_wrong_current_password_or_a_new_password_that_breaks_the_rule_is_Rejected_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        using (var wrong = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody("not the one-time password", NewPassword), cancellationToken))
        {
            await AssertRejectedAsync(wrong, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        using (var tooShort = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody(oneTimePassword, "short"), cancellationToken))
        {
            await AssertRejectedAsync(tooShort, RejectionCode.PasswordInvalid, cancellationToken);
        }

        // Still the one-time password, and still before the first password is set.
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, NewPassword, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Post, StartPath, enrolOnly, null, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, oneTimePassword, cancellationToken));
    }

    [Fact]
    public async Task A_wrong_current_password_counts_as_a_wrong_try_towards_the_sign_in_lock()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        for (var i = 0; i < AccountSignIn.WrongTriesBeforeLock; i++)
        {
            using var wrong = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody("not the one-time password", NewPassword), cancellationToken);
            await AssertRejectedAsync(wrong, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        // Locked: the right one-time password is refused, here and at sign-in.
        using (var locked = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody(oneTimePassword, NewPassword), cancellationToken))
        {
            await AssertRejectedAsync(locked, RejectionCode.CurrentCredentialsInvalid, cancellationToken);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, oneTimePassword, cancellationToken));

        clock.Advance(AccountSignIn.LockDuration);
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, name, oneTimePassword, cancellationToken));
    }

    [Fact]
    public async Task The_one_time_password_no_longer_works_after_the_new_password_is_set()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        await SetPasswordAsync(client, enrolOnly, oneTimePassword, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, oneTimePassword, cancellationToken));

        // Set once: a second time is not the first sign-in any more.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            await StatusAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody(NewPassword, "another horse battery"), cancellationToken));
    }

    [Fact]
    public async Task The_one_time_password_as_the_new_password_is_Rejected_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        using (var same = await SendAsync(client, HttpMethod.Put, PasswordPath, enrolOnly, PasswordBody(oneTimePassword, oneTimePassword), cancellationToken))
        {
            await AssertRejectedAsync(same, RejectionCode.PasswordInvalid, cancellationToken);
        }

        // Still the one-time password, with its end: after 24 hours it no longer works.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Post, StartPath, enrolOnly, null, cancellationToken));
        clock.Advance(OneTimePassword.Validity);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(client, name, oneTimePassword, cancellationToken));
    }

    [Fact]
    public async Task A_sign_in_with_the_one_time_password_that_overlaps_setting_the_first_password_starts_no_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        long accountId;
        await using (var reader = database.CreateAccountsContext())
        {
            accountId = await reader.Accounts.Where(a => a.UserName == name).Select(a => a.Id).SingleAsync(cancellationToken);
        }

        // The first password is set, as OperatorFirstPassword sets it, after the sign-in has
        // read and checked the one-time password: the sign-in asks the clock right after.
        var newHash = new PasswordHasher<Account>().HashPassword(null!, NewPassword);
        var overlapping = new HookedClock(Start, () =>
        {
            using var other = database.CreateAccountsContext();
            var changed = other.Accounts
                .Where(a => a.Id == accountId)
                .ExecuteUpdate(set => set
                    .SetProperty(a => a.PasswordHash, newHash)
                    .SetProperty(a => a.PasswordExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(a => a.MustChangePassword, false));
            Assert.Equal(1, changed);
        });

        await using var context = database.CreateAccountsContext();
        var signIn = new AccountSignIn(
            context, new PasswordHasher<Account>(), new UnusedProtector(), new SessionStore(context, overlapping), overlapping);
        var result = await signIn.SignInAsync(name, new SensitiveValue(oneTimePassword), null, null, cancellationToken);

        Assert.Null(result.Session);
        await using var check = database.CreateAccountsContext();
        Assert.Empty(await new SessionStore(check, new MovableClock(Start)).ListLiveAsync(accountId, cancellationToken));
    }

    [Fact]
    public async Task Setting_the_first_password_ends_every_other_session_opened_with_the_one_time_password()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var other = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);
        var kept = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        await SetPasswordAsync(client, kept, oneTimePassword, cancellationToken);

        // The other session can no longer enrol an authenticator app on the account.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, HttpMethod.Post, StartPath, other, null, cancellationToken));
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await StatusAsync(client, HttpMethod.Post, ConfirmPath, other, new Dictionary<string, string> { ["code"] = "123456" }, cancellationToken));

        // The session the password was set with stays usable for enrolment.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Post, StartPath, kept, null, cancellationToken));
    }

    [Fact]
    public async Task An_Operator_who_set_a_password_and_stopped_before_enrolling_gets_an_enrol_only_session_again()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var first = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);
        await SetPasswordAsync(client, first, oneTimePassword, cancellationToken);

        // Long after the one-time password would have ended, and after the first session.
        clock.Advance(OneTimePassword.Validity + TimeSpan.FromHours(1));
        using var again = await SignInAsync(client, name, NewPassword, cancellationToken: cancellationToken);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        using (var body = JsonDocument.Parse(await again.Content.ReadAsStringAsync(cancellationToken)))
        {
            Assert.True(body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        }

        var enrolOnly = await TokenOfAsync(again, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Post, StartPath, enrolOnly, null, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await ProfileStatusAsync(client, enrolOnly, cancellationToken));
    }

    [Fact]
    public async Task A_one_time_password_older_than_24_hours_and_a_removed_Operator_get_the_same_401_as_an_unknown_name()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (expired, expiredPassword) = await CreateOperatorAsync(clock, cancellationToken);
        var (removed, removedPassword) = await CreateOperatorAsync(clock, cancellationToken);
        await RunAdminAsync(["remove-operator", removed], clock, cancellationToken);

        // Just before the end it still works; at the end it does not.
        clock.Advance(OneTimePassword.Validity - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(client, expired, expiredPassword, cancellationToken));
        clock.Advance(TimeSpan.FromSeconds(1));

        var answers = new List<string>();
        foreach (var (username, password) in new[]
        {
            ("op_" + Guid.NewGuid().ToString("N")[..12], expiredPassword),
            (expired, expiredPassword),
            (removed, removedPassword),
        })
        {
            using var response = await SignInAsync(client, username, password, cancellationToken: cancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            answers.Add(await WithoutCorrelationIdAsync(response, cancellationToken));
        }

        Assert.Single(answers.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Before_enrolment_is_finished_the_session_is_refused_everywhere_but_the_three_endpoints()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, await ProfileStatusAsync(client, enrolOnly, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Post, "/v1/authenticator", enrolOnly, null, cancellationToken));
        Assert.Equal(
            HttpStatusCode.Forbidden,
            await StatusAsync(client, HttpMethod.Post, "/v1/authenticator/confirm", enrolOnly, new Dictionary<string, string> { ["code"] = "123456" }, cancellationToken));

        await SetPasswordAsync(client, enrolOnly, oneTimePassword, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Post, StartPath, enrolOnly, null, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await ProfileStatusAsync(client, enrolOnly, cancellationToken));
    }

    [Fact]
    public async Task A_Holder_session_gets_403_from_the_three_endpoints_and_an_Operator_session_gets_403_from_the_profile()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holderEnrolOnly = await HolderEnrolOnlyTokenAsync(client, cancellationToken);
        var holderFull = await HolderFullTokenAsync(client, clock, cancellationToken);
        var operatorFull = await EnrolledOperatorFullTokenAsync(client, clock, cancellationToken);

        foreach (var holder in new[] { holderEnrolOnly, holderFull })
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                await StatusAsync(client, HttpMethod.Put, PasswordPath, holder, PasswordBody(HolderPassword, NewPassword), cancellationToken));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Post, StartPath, holder, null, cancellationToken));
            Assert.Equal(
                HttpStatusCode.Forbidden,
                await StatusAsync(client, HttpMethod.Post, ConfirmPath, holder, new Dictionary<string, string> { ["code"] = "123456" }, cancellationToken));
        }

        Assert.Equal(HttpStatusCode.OK, await ProfileStatusAsync(client, holderFull, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await ProfileStatusAsync(client, operatorFull, cancellationToken));
    }

    [Fact]
    public async Task A_full_Operator_session_ends_after_15_minutes_without_use()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var token = await EnrolledOperatorFullTokenAsync(client, clock, cancellationToken);

        // Each use moves the time without use on.
        clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Forbidden, await OperatorAreaStatusAsync(client, token, cancellationToken));
        clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Forbidden, await OperatorAreaStatusAsync(client, token, cancellationToken));

        clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(HttpStatusCode.Unauthorized, await OperatorAreaStatusAsync(client, token, cancellationToken));
    }

    [Fact]
    public async Task A_full_Operator_session_ends_after_8_hours_in_total_however_often_it_is_used()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var token = await EnrolledOperatorFullTokenAsync(client, clock, cancellationToken);

        for (var i = 0; i < (8 * 6) - 1; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.Forbidden, await OperatorAreaStatusAsync(client, token, cancellationToken));
        }

        // 7 hours 50 minutes so far.
        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Forbidden, await OperatorAreaStatusAsync(client, token, cancellationToken));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await OperatorAreaStatusAsync(client, token, cancellationToken));
    }

    [Fact]
    public async Task After_remove_operator_the_next_request_answers_401_and_so_does_sign_in()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (name, secret, full) = await EnrolledOperatorAsync(client, clock, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, await OperatorAreaStatusAsync(client, full, cancellationToken));

        await RunAdminAsync(["remove-operator", name], clock, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, await OperatorAreaStatusAsync(client, full, cancellationToken));
        clock.Advance(AuthenticatorCode.Step);
        using var again = await SignInAsync(client, name, NewPassword, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }

    // Through the command, as a person creates an Operator. The one-time password is the
    // last line it prints.
    private async Task<(string Name, string Password)> CreateOperatorAsync(TimeProvider clock, CancellationToken cancellationToken)
    {
        var name = "op_" + Guid.NewGuid().ToString("N")[..12];
        var output = await RunAdminAsync(["create-operator", name], clock, cancellationToken);
        return (name, output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1]);
    }

    private async Task<string> RunAdminAsync(string[] args, TimeProvider clock, CancellationToken cancellationToken)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await AdminCommands.RunAsync(args, database.Setting, clock, output, error, cancellationToken);
        Assert.True(exitCode == 0, $"{args[0]} exited with {exitCode}: {error}");
        return output.ToString();
    }

    private sealed record EnrolledOperator(string Name, string Secret, string FullToken);

    // Creates an Operator with the command, then signs in, sets the password, enrols and
    // signs in again with a code through the API.
    private async Task<EnrolledOperator> EnrolledOperatorAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, cancellationToken);
        await SetPasswordAsync(client, enrolOnly, oneTimePassword, cancellationToken);
        var secret = await StartEnrolmentAsync(client, enrolOnly, cancellationToken);
        await ConfirmEnrolmentAsync(client, enrolOnly, secret, clock, cancellationToken);

        clock.Advance(AuthenticatorCode.Step);
        using var signIn = await SignInAsync(client, name, NewPassword, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        return new EnrolledOperator(name, secret, await TokenOfAsync(signIn, cancellationToken));
    }

    private async Task<string> EnrolledOperatorFullTokenAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken) =>
        (await EnrolledOperatorAsync(client, clock, cancellationToken)).FullToken;

    private static async Task SetPasswordAsync(HttpClient client, string token, string oneTimePassword, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, HttpMethod.Put, PasswordPath, token, PasswordBody(oneTimePassword, NewPassword), cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> StartEnrolmentAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var started = await SendAsync(client, HttpMethod.Post, StartPath, token, null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        using var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("secret").GetString()!;
    }

    private static async Task ConfirmEnrolmentAsync(HttpClient client, string token, string secret, TimeProvider clock, CancellationToken cancellationToken)
    {
        using var confirmed = await SendAsync(
            client, HttpMethod.Post, ConfirmPath, token, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
    }

    private static async Task<string> HolderEnrolOnlyTokenAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        return await SignInForTokenAsync(client, name, HolderPassword, cancellationToken);
    }

    private static async Task<string> HolderFullTokenAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, cancellationToken);
        using var started = await SendAsync(client, HttpMethod.Post, "/v1/authenticator", enrolOnly, null, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        string secret;
        using (var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken)))
        {
            secret = body.RootElement.GetProperty("secret").GetString()!;
        }

        using (var confirmed = await SendAsync(
            client, HttpMethod.Post, "/v1/authenticator/confirm", enrolOnly, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        }

        clock.Advance(AuthenticatorCode.Step);
        using var signIn = await SignInAsync(client, name, HolderPassword, CodeFor(secret, clock), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        return await TokenOfAsync(signIn, cancellationToken);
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

    private static Dictionary<string, string> PasswordBody(string currentPassword, string newPassword) =>
        new() { ["currentPassword"] = currentPassword, ["newPassword"] = newPassword };

    private static string CodeFor(string secret, TimeProvider clock) =>
        AuthenticatorCode.Compute(new SensitiveValue(secret), AuthenticatorCode.StepAt(clock.GetUtcNow()));

    // Only the fields given are sent, so a missing code is missing from the request.
    private static Task<HttpResponseMessage> SignInAsync(
        HttpClient client, string username, string password, string? code = null, CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, string> { ["username"] = username, ["password"] = password };
        if (code is not null)
        {
            body["code"] = code;
        }

        return client.PostAsJsonAsync("/v1/sign-in", body, cancellationToken);
    }

    private static async Task<HttpStatusCode> SignInStatusAsync(
        HttpClient client, string username, string password, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, cancellationToken: cancellationToken);
        return response.StatusCode;
    }

    private static async Task<string> SignInForTokenAsync(HttpClient client, string username, string password, CancellationToken cancellationToken)
    {
        using var response = await SignInAsync(client, username, password, cancellationToken: cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TokenOfAsync(response, cancellationToken);
    }

    private static async Task<string> TokenOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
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

    private static async Task<HttpStatusCode> StatusAsync(
        HttpClient client, HttpMethod method, string path, string token, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, method, path, token, body, cancellationToken);
        return response.StatusCode;
    }

    private static Task<HttpStatusCode> ProfileStatusAsync(HttpClient client, string token, CancellationToken cancellationToken) =>
        StatusAsync(client, HttpMethod.Get, "/v1/profile", token, null, cancellationToken);

    // A request in the Operator area that changes nothing: an enrolled Operator's full session
    // gets 403 from starting enrolment again, and a session that has ended gets 401.
    private static Task<HttpStatusCode> OperatorAreaStatusAsync(HttpClient client, string token, CancellationToken cancellationToken) =>
        StatusAsync(client, HttpMethod.Post, StartPath, token, null, cancellationToken);

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string code, CancellationToken cancellationToken)
    {
        Assert.Equal(Rejection.Status, (int)response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(code, body.RootElement.GetProperty(Rejection.CodeField).GetString());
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

    /// <summary>For a sign-in that never reaches a code.</summary>
    private sealed class UnusedProtector : IAuthenticatorSecretProtector
    {
        public string Protect(SensitiveValue secret) => throw new InvalidOperationException("Not used.");

        public SensitiveValue Unprotect(string protectedSecret) => throw new InvalidOperationException("Not used.");
    }
}
