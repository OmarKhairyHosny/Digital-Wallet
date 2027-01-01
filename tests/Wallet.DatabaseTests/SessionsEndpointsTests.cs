using System.Globalization;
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
/// A person's own sessions (story 29, ADR 0010), through the real API on a real database
/// (ADR 0014): a Holder under <c>/v1/sessions</c> and an Operator under
/// <c>/v1/operator/sessions</c> list their live sessions, end one, or end them all.
/// Each test runs once for a Holder and once for an Operator.
/// </summary>
public sealed class SessionsEndpointsTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string Holder = "Holder";
    private const string Operator = "Operator";
    private const string HolderPassword = "correct horse battery";
    private const string OperatorPassword = "operator horse battery";
    private const string CorrelationIdHeader = "X-Correlation-Id";

    private static readonly DateTimeOffset Start = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Kinds => new(Holder, Operator);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task With_two_sessions_the_list_shows_both_and_marks_the_one_the_request_came_with(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);

        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var firstStartedAt = clock.GetUtcNow();
        var second = await SignInAgainAsync(client, clock, person, cancellationToken);
        var secondStartedAt = clock.GetUtcNow();
        clock.Advance(TimeSpan.FromMinutes(1));

        var fromFirst = await ListAsync(client, person.SessionsPath, person.Token, cancellationToken);
        clock.Advance(TimeSpan.FromMinutes(1));
        var fromSecond = await ListAsync(client, person.SessionsPath, second, cancellationToken);

        Assert.Equal(2, fromFirst.Count);
        Assert.Equal(fromFirst.Select(s => s.Id), fromSecond.Select(s => s.Id));
        Assert.Equal([true, false], fromFirst.Select(s => s.Current));
        Assert.Equal([false, true], fromSecond.Select(s => s.Current));

        Assert.Equal([firstStartedAt, secondStartedAt], fromSecond.Select(s => s.StartedAt));
        // Each request counts as use of its own session, at the app's clock (ADR 0014).
        Assert.Equal(Start + AuthenticatorCode.Step * 2 + TimeSpan.FromMinutes(1), fromSecond[0].LastUsedAt);
        Assert.Equal(secondStartedAt + TimeSpan.FromMinutes(2), fromSecond[1].LastUsedAt);
        Assert.All(fromFirst.Concat(fromSecond), s =>
        {
            Assert.Equal(TimeSpan.Zero, s.StartedAt.Offset);
            Assert.Equal(TimeSpan.Zero, s.LastUsedAt.Offset);
        });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_listed_session_has_only_its_id_times_and_current_mark_and_no_token_or_hash(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        using var response = await SendAsync(client, HttpMethod.Get, person.SessionsPath, person.Token, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        using var body = JsonDocument.Parse(text);

        var session = Assert.Single(body.RootElement.EnumerateArray());
        Assert.Equal(
            ["current", "id", "lastUsedAt", "startedAt"],
            session.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(person.Token, text, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Convert.ToBase64String(SessionToken.Hash(new SensitiveValue(person.Token))), text, StringComparison.Ordinal);
        Assert.EndsWith("+00:00", session.GetProperty("startedAt").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("+00:00", session.GetProperty("lastUsedAt").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task An_ended_session_answers_401_on_its_next_request_and_the_other_one_still_works(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, cancellationToken);
        var otherId = (await ListAsync(client, person.SessionsPath, other, cancellationToken)).Single(s => s.Current).Id;

        Assert.Equal(
            HttpStatusCode.NoContent,
            await StatusAsync(client, HttpMethod.Delete, OnePath(person, otherId), person.Token, cancellationToken));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, other, cancellationToken));
        var left = await ListAsync(client, person.SessionsPath, person.Token, cancellationToken);
        Assert.True(Assert.Single(left).Current);
        Assert.NotEqual(otherId, left[0].Id);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_session_can_end_itself_and_then_answers_401(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var other = await SignInAgainAsync(client, clock, person, cancellationToken);
        var ownId = (await ListAsync(client, person.SessionsPath, person.Token, cancellationToken)).Single(s => s.Current).Id;

        Assert.Equal(
            HttpStatusCode.NoContent,
            await StatusAsync(client, HttpMethod.Delete, OnePath(person, ownId), person.Token, cancellationToken));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, other, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task After_ending_all_every_token_of_that_person_answers_401_and_other_peoples_tokens_still_work(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var second = await SignInAgainAsync(client, clock, person, cancellationToken);
        var third = await SignInAgainAsync(client, clock, person, cancellationToken);
        var sameKind = await FullPersonAsync(kind, client, clock, cancellationToken);
        var otherKind = await FullPersonAsync(kind == Holder ? Operator : Holder, client, clock, cancellationToken);

        Assert.Equal(
            HttpStatusCode.NoContent,
            await StatusAsync(client, HttpMethod.Delete, person.SessionsPath, second, cancellationToken));

        foreach (var token in new[] { person.Token, second, third })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, token, cancellationToken));
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, sameKind.SessionsPath, sameKind.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, otherKind.SessionsPath, otherKind.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Another_persons_session_ID_answers_404_as_an_unknown_one_does_and_that_session_still_works(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);
        var someoneElse = await FullPersonAsync(kind, client, clock, cancellationToken);
        var theirId = (await ListAsync(client, someoneElse.SessionsPath, someoneElse.Token, cancellationToken)).Single().Id;

        using var theirs = await SendAsync(client, HttpMethod.Delete, OnePath(person, theirId), person.Token, cancellationToken);
        using var unknown = await SendAsync(client, HttpMethod.Delete, OnePath(person, long.MaxValue), person.Token, cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(await WithoutCorrelationIdAsync(unknown, cancellationToken), await WithoutCorrelationIdAsync(theirs, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, someoneElse.SessionsPath, someoneElse.Token, cancellationToken));
        Assert.Single(await ListAsync(client, someoneElse.SessionsPath, someoneElse.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, person.Token, cancellationToken));
    }

    [Fact]
    public async Task A_session_of_the_other_area_answers_404_from_a_Holders_and_an_Operators_end_one()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var holder = await FullPersonAsync(Holder, client, clock, cancellationToken);
        var anOperator = await FullPersonAsync(Operator, client, clock, cancellationToken);
        var holderId = (await ListAsync(client, holder.SessionsPath, holder.Token, cancellationToken)).Single().Id;
        var operatorId = (await ListAsync(client, anOperator.SessionsPath, anOperator.Token, cancellationToken)).Single().Id;

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, HttpMethod.Delete, OnePath(holder, operatorId), holder.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, HttpMethod.Delete, OnePath(anOperator, holderId), anOperator.Token, cancellationToken));

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, holder.SessionsPath, holder.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, anOperator.SessionsPath, anOperator.Token, cancellationToken));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task An_enrol_only_session_gets_403_from_all_three_and_ends_nothing(string kind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var (enrolOnly, path) = await EnrolOnlyAsync(kind, client, clock, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Get, path, enrolOnly, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Delete, path + "/1", enrolOnly, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Delete, path, enrolOnly, cancellationToken));

        // The session was not ended: it still reaches an endpoint open to enrolment.
        var startPath = kind == Holder ? "/v1/authenticator" : "/v1/operator/password";
        Assert.NotEqual(HttpStatusCode.Unauthorized, await StatusAsync(client, kind == Holder ? HttpMethod.Post : HttpMethod.Put, startPath, enrolOnly, cancellationToken));
    }

    [Theory]
    [InlineData(Holder, "/v1/operator/sessions")]
    [InlineData(Operator, "/v1/sessions")]
    public async Task A_session_of_the_wrong_kind_gets_403_from_the_other_areas_sessions(string kind, string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = ClientFor(app);
        var person = await FullPersonAsync(kind, client, clock, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Get, path, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, HttpMethod.Delete, path, person.Token, cancellationToken));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, person.SessionsPath, person.Token, cancellationToken));
    }

    /// <summary>A person with a full session, and what they need to sign in again.</summary>
    private sealed record Person(string Username, string Password, string Secret, string Token, string SessionsPath);

    private sealed record ListedSession(long Id, DateTimeOffset StartedAt, DateTimeOffset LastUsedAt, bool Current);

    private static string OnePath(Person person, long sessionId) =>
        person.SessionsPath + "/" + sessionId.ToString(CultureInfo.InvariantCulture);

    private async Task<Person> FullPersonAsync(string kind, HttpClient client, MovableClock clock, CancellationToken cancellationToken) =>
        kind == Holder
            ? await FullHolderAsync(client, clock, cancellationToken)
            : await FullOperatorAsync(client, clock, cancellationToken);

    // Signs up, enrols an authenticator app and signs in with a code.
    private static async Task<Person> FullHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, null, cancellationToken);
        var secret = await EnrolAsync(client, "/v1/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, HolderPassword, secret, string.Empty, "/v1/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, cancellationToken) };
    }

    // Creates an Operator with the command, signs in with the one-time password, sets a
    // password, enrols and signs in with a code.
    private async Task<Person> FullOperatorAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, null, cancellationToken);
        using (var set = await SendAsync(
            client,
            HttpMethod.Put,
            "/v1/operator/password",
            enrolOnly,
            cancellationToken,
            new Dictionary<string, string> { ["currentPassword"] = oneTimePassword, ["newPassword"] = OperatorPassword }))
        {
            Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        }

        var secret = await EnrolAsync(client, "/v1/operator/authenticator", enrolOnly, clock, cancellationToken);
        var person = new Person(name, OperatorPassword, secret, string.Empty, "/v1/operator/sessions");
        return person with { Token = await SignInAgainAsync(client, clock, person, cancellationToken) };
    }

    private async Task<(string Token, string SessionsPath)> EnrolOnlyAsync(
        string kind, HttpClient client, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (kind == Holder)
        {
            var name = await SignUpAsync(client, cancellationToken);
            return (await SignInForTokenAsync(client, name, HolderPassword, null, cancellationToken), "/v1/sessions");
        }

        var (operatorName, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        return (await SignInForTokenAsync(client, operatorName, oneTimePassword, null, cancellationToken), "/v1/operator/sessions");
    }

    // A new session for the person, signed in with the next authenticator code.
    private static Task<string> SignInAgainAsync(HttpClient client, MovableClock clock, Person person, CancellationToken cancellationToken)
    {
        clock.Advance(AuthenticatorCode.Step);
        return SignInForTokenAsync(client, person.Username, person.Password, CodeFor(person.Secret, clock), cancellationToken);
    }

    private static async Task<string> EnrolAsync(HttpClient client, string startPath, string enrolOnly, TimeProvider clock, CancellationToken cancellationToken)
    {
        string secret;
        using (var started = await SendAsync(client, HttpMethod.Post, startPath, enrolOnly, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            using var body = JsonDocument.Parse(await started.Content.ReadAsStringAsync(cancellationToken));
            secret = body.RootElement.GetProperty("secret").GetString()!;
        }

        using var confirmed = await SendAsync(
            client, HttpMethod.Post, startPath + "/confirm", enrolOnly, cancellationToken, new Dictionary<string, string> { ["code"] = CodeFor(secret, clock) });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        return secret;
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
        var request = new Dictionary<string, string> { ["username"] = username, ["password"] = password };
        if (code is not null)
        {
            request["code"] = code;
        }

        using var response = await client.PostAsJsonAsync("/v1/sign-in", request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return body.RootElement.GetProperty("token").GetString()!;
    }

    private static string CodeFor(string secret, TimeProvider clock) =>
        AuthenticatorCode.Compute(new SensitiveValue(secret), AuthenticatorCode.StepAt(clock.GetUtcNow()));

    private static async Task<List<ListedSession>> ListAsync(HttpClient client, string path, string token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, HttpMethod.Get, path, token, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var listed = await response.Content.ReadFromJsonAsync<List<ListedSession>>(JsonSerializerOptions.Web, cancellationToken);
        return listed!;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string token, CancellationToken cancellationToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpStatusCode> StatusAsync(
        HttpClient client, HttpMethod method, string path, string token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, method, path, token, cancellationToken);
        return response.StatusCode;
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
}
