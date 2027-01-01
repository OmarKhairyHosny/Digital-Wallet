using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// A Holder changes their Display Name through the real API on a real database (BRD 3.1,
/// story 31): <c>PUT /v1/profile/display-name</c> with a full session. The rule is the one
/// sign-up uses; a name that breaks it is Rejected and changes nothing, and no other
/// Holder's name changes.
/// </summary>
public sealed class DisplayNameChangeTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string GoodPassword = "correct horse battery";
    private const string FirstName = "Omar";
    private const string ChangePath = "/v1/profile/display-name";

    private static readonly DateTimeOffset Start = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> AcceptedNames => new()
    {
        "a",
        new string('a', 50),
        "ع",
        new string('ع', 50),
        "عمر خيري",
    };

    public static TheoryData<string> RejectedNames => new()
    {
        string.Empty,
        new string('a', 51),
        new string('ع', 51),
        "Omar\nKhairy",
        "Omar\u0007",
    };

    [Fact]
    public async Task The_change_answers_200_with_the_Username_and_the_new_name_and_the_profile_answers_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullHolderAsync(client, clock, cancellationToken);

        using var change = await ChangeAsync(client, holder.Token, new Dictionary<string, string> { ["displayName"] = "Omar Khairy" }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        using var body = JsonDocument.Parse(await change.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
        Assert.Equal(holder.Name, body.RootElement.GetProperty("username").GetString());
        Assert.Equal("Omar Khairy", body.RootElement.GetProperty("displayName").GetString());
        Assert.Equal((holder.Name, "Omar Khairy"), await ProfileAsync(client, holder.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(AcceptedNames))]
    public async Task A_name_of_1_to_50_characters_in_any_alphabet_is_accepted(string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullHolderAsync(client, clock, cancellationToken);

        using var change = await ChangeAsync(client, holder.Token, new Dictionary<string, string> { ["displayName"] = name }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal((holder.Name, name), await ProfileAsync(client, holder.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(RejectedNames))]
    public async Task A_name_that_breaks_the_rule_is_Rejected_and_changes_nothing(string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullHolderAsync(client, clock, cancellationToken);

        using var change = await ChangeAsync(client, holder.Token, new Dictionary<string, string> { ["displayName"] = name }, cancellationToken);

        await AssertRejectedAsync(change, cancellationToken);
        Assert.Equal((holder.Name, FirstName), await ProfileAsync(client, holder.Token, cancellationToken));
    }

    [Fact]
    public async Task A_missing_name_is_Rejected_and_changes_nothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullHolderAsync(client, clock, cancellationToken);

        using var change = await ChangeAsync(client, holder.Token, new Dictionary<string, string>(), cancellationToken);

        await AssertRejectedAsync(change, cancellationToken);
        Assert.Equal((holder.Name, FirstName), await ProfileAsync(client, holder.Token, cancellationToken));
    }

    [Fact]
    public async Task Another_Holders_Display_Name_does_not_change()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullHolderAsync(client, clock, cancellationToken);
        var other = await FullHolderAsync(client, clock, cancellationToken);

        using var change = await ChangeAsync(client, holder.Token, new Dictionary<string, string> { ["displayName"] = "Someone else" }, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal((holder.Name, "Someone else"), await ProfileAsync(client, holder.Token, cancellationToken));
        Assert.Equal((other.Name, FirstName), await ProfileAsync(client, other.Token, cancellationToken));
    }

    [Fact]
    public async Task Without_a_session_the_change_answers_401_and_with_an_enrol_only_session_403()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInTokenAsync(client, name, code: null, cancellationToken);
        var body = new Dictionary<string, string> { ["displayName"] = "Changed" };

        using (var noSession = await client.PutAsJsonAsync(ChangePath, body, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, noSession.StatusCode);
        }

        using (var enrolOnlySession = await ChangeAsync(client, enrolOnly, body, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, enrolOnlySession.StatusCode);
        }
    }

    private sealed record FullHolder(string Name, string Token);

    private static async Task AssertRejectedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(RejectionCode.DisplayNameInvalid, body.RootElement.GetProperty("code").GetString());
    }

    // Signs up with the name Omar, enrols an authenticator app through the API, and signs in
    // with the password and a code for a full session.
    private static async Task<FullHolder> FullHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInTokenAsync(client, name, code: null, cancellationToken);

        string secret;
        using (var started = await PostAsync(client, "/v1/authenticator", enrolOnly, null, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            using var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
            secret = body.RootElement.GetProperty("secret").GetString()!;
        }

        using (var confirmed = await PostAsync(
            client, "/v1/authenticator/confirm", enrolOnly, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) }, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        }

        // One step on, so the code that confirmed is not the one used to sign in.
        clock.Advance(AuthenticatorCode.Step);
        return new FullHolder(name, await SignInTokenAsync(client, name, CodeFor(secret, clock), cancellationToken));
    }

    private static string CodeFor(string secret, TimeProvider clock) =>
        AuthenticatorCode.Compute(new SensitiveValue(secret), AuthenticatorCode.StepAt(clock.GetUtcNow()));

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

    private static async Task<string> SignUpAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var name = ("n" + Guid.NewGuid().ToString("N"))[..16];
        using var response = await client.PostAsJsonAsync(
            "/v1/sign-up",
            new Dictionary<string, string?> { ["username"] = name, ["displayName"] = FirstName, ["password"] = GoodPassword },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return name;
    }

    private static async Task<string> SignInTokenAsync(HttpClient client, string username, string? code, CancellationToken cancellationToken)
    {
        var request = new Dictionary<string, string> { ["username"] = username, ["password"] = GoodPassword };
        if (code is not null)
        {
            request["code"] = code;
        }

        using var response = await client.PostAsJsonAsync("/v1/sign-in", request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(code is null, body.RootElement.GetProperty("enrolmentRequired").GetBoolean());
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<(string Username, string DisplayName)> ProfileAsync(HttpClient client, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profile");
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        using var response = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return (body.RootElement.GetProperty("username").GetString()!, body.RootElement.GetProperty("displayName").GetString()!);
    }

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string token, object body, CancellationToken cancellationToken) =>
        SendAsync(client, HttpMethod.Put, ChangePath, token, body, cancellationToken);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string token, object? body, CancellationToken cancellationToken) =>
        SendAsync(client, HttpMethod.Post, path, token, body, cancellationToken);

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

    /// <summary>A clock that stands still until the test moves it (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
