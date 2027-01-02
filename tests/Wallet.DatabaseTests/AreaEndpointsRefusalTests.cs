using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Accounts;
using Wallet.Admin;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Every endpoint in the Holder and Operator areas refuses the wrong kind of person
/// (stories 39 to 41, ADR 0011), through the real API on a real database (ADR 0014). The
/// endpoints are read from the running app, so an endpoint added later is covered with no
/// change here. The sessions are real: made through sign-up, <c>create-operator</c>,
/// enrolment and sign-in. The refusal comes before the body is read, so no request has one.
/// </summary>
public sealed partial class AreaEndpointsRefusalTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    private const string HolderPassword = "correct horse battery";
    private const string OperatorPassword = "operator horse battery";

    private static readonly DateTimeOffset Start = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Every_area_endpoint_refuses_no_session_the_wrong_kind_and_an_enrol_only_session_and_the_sessions_still_work()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var clock = new MovableClock(Start);
        await using var app = await StartAsync(clock, cancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };

        var endpoints = AreaEndpoint.AllIn(app);
        var holderEndpoints = endpoints.Where(e => e.Area == Areas.HolderRule).ToList();
        var operatorEndpoints = endpoints.Where(e => e.Area == Areas.OperatorRule).ToList();
        Assert.NotEmpty(holderEndpoints);
        Assert.NotEmpty(operatorEndpoints);

        var holder = await FullHolderAsync(client, clock, cancellationToken);
        var anOperator = await FullOperatorAsync(client, clock, cancellationToken);
        var enrolOnlyHolder = await SignInForTokenAsync(client, await SignUpAsync(client, cancellationToken), HolderPassword, null, cancellationToken);
        var (operatorName, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnlyOperator = await SignInForTokenAsync(client, operatorName, oneTimePassword, null, cancellationToken);
        // Past the first password, so the marked Operator endpoints do not answer 403 of their
        // own for a one-time password not yet replaced, which the last check could not tell
        // apart from a refusal by the area.
        await SetFirstPasswordAsync(client, enrolOnlyOperator, oneTimePassword, cancellationToken);

        var wrong = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var isHolderArea = endpoint.Area == Areas.HolderRule;
            var tries = new List<(string Who, string? Token, HttpStatusCode Expected)>
            {
                ("no session", null, HttpStatusCode.Unauthorized),
                isHolderArea
                    ? ("an Operator's session", anOperator, HttpStatusCode.Forbidden)
                    : ("a Holder's session", holder, HttpStatusCode.Forbidden),
                isHolderArea
                    ? ("an Operator's enrol-only session", enrolOnlyOperator, HttpStatusCode.Forbidden)
                    : ("a Holder's enrol-only session", enrolOnlyHolder, HttpStatusCode.Forbidden),
            };
            if (!endpoint.OpenToEnrolment)
            {
                tries.Add(isHolderArea
                    ? ("a Holder's enrol-only session", enrolOnlyHolder, HttpStatusCode.Forbidden)
                    : ("an Operator's enrol-only session", enrolOnlyOperator, HttpStatusCode.Forbidden));
            }

            foreach (var (who, token, expected) in tries)
            {
                var actual = await StatusAsync(client, endpoint.Method, endpoint.Path, token, cancellationToken);
                if (actual != expected)
                {
                    wrong.Add($"{endpoint.Method} {endpoint.Path} with {who}: {(int)actual}, expected {(int)expected}");
                }
            }
        }

        Assert.True(wrong.Count == 0, "Endpoints that answered the wrong kind of person:\n" + string.Join("\n", wrong));

        // The refused requests changed nothing: each full session is still there, the only
        // one of its person, and still works.
        foreach (var (token, path) in new[] { (holder, "/v1/sessions"), (anOperator, "/v1/operator/sessions") })
        {
            using var response = await SendAsync(client, HttpMethod.Get, path, token, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            Assert.True(Assert.Single(body.RootElement.EnumerateArray()).GetProperty("current").GetBoolean());
        }

        // And each enrol-only session still gets past the area on the endpoints with the
        // enrolment mark: whatever the endpoint answers, it is not a refusal for the session.
        // The Operator has set a first password and not enrolled, so no marked endpoint has a
        // 403 of its own for it.
        foreach (var endpoint in endpoints.Where(e => e.OpenToEnrolment))
        {
            var token = endpoint.Area == Areas.HolderRule ? enrolOnlyHolder : enrolOnlyOperator;
            var status = await StatusAsync(client, endpoint.Method, endpoint.Path, token, cancellationToken);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    /// <summary>
    /// One method and path of an endpoint in the Holder or Operator area, as the running app
    /// maps it. A route parameter is filled with <c>1</c>.
    /// </summary>
    private sealed record AreaEndpoint(string Area, HttpMethod Method, string Path, bool OpenToEnrolment)
    {
        public static List<AreaEndpoint> AllIn(WebApplication app) =>
            ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>()
                .SelectMany(endpoint =>
                {
                    var area = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                        .Select(data => data.Policy)
                        .LastOrDefault(policy => policy is Areas.HolderRule or Areas.OperatorRule);
                    if (area is null)
                    {
                        return [];
                    }

                    var path = RouteParameter().Replace(endpoint.RoutePattern.RawText!, "1");
                    var open = endpoint.Metadata.GetMetadata<OpenToEnrolment>() is not null;
                    return endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                        .Select(method => new AreaEndpoint(area, new HttpMethod(method), path, open));
                })
                .ToList();
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex RouteParameter();

    // Signs up, enrols an authenticator app and signs in with a code.
    private static async Task<string> FullHolderAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var name = await SignUpAsync(client, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, HolderPassword, null, cancellationToken);
        var secret = await EnrolAsync(client, "/v1/authenticator", enrolOnly, clock, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        return await SignInForTokenAsync(client, name, HolderPassword, CodeFor(secret, clock), cancellationToken);
    }

    // Creates an Operator with the command, signs in with the one-time password, sets a
    // password, enrols and signs in with a code.
    private async Task<string> FullOperatorAsync(HttpClient client, MovableClock clock, CancellationToken cancellationToken)
    {
        var (name, oneTimePassword) = await CreateOperatorAsync(clock, cancellationToken);
        var enrolOnly = await SignInForTokenAsync(client, name, oneTimePassword, null, cancellationToken);
        await SetFirstPasswordAsync(client, enrolOnly, oneTimePassword, cancellationToken);
        var secret = await EnrolAsync(client, "/v1/operator/authenticator", enrolOnly, clock, cancellationToken);
        clock.Advance(AuthenticatorCode.Step);
        return await SignInForTokenAsync(client, name, OperatorPassword, CodeFor(secret, clock), cancellationToken);
    }

    // Replaces an Operator's one-time password with OperatorPassword, with the enrol-only session.
    private static async Task SetFirstPasswordAsync(
        HttpClient client, string enrolOnly, string oneTimePassword, CancellationToken cancellationToken)
    {
        using var set = await SendAsync(
            client,
            HttpMethod.Put,
            "/v1/operator/password",
            enrolOnly,
            cancellationToken,
            new Dictionary<string, string> { ["currentPassword"] = oneTimePassword, ["newPassword"] = OperatorPassword });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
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

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string? token, CancellationToken cancellationToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpStatusCode> StatusAsync(
        HttpClient client, HttpMethod method, string path, string? token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(client, method, path, token, cancellationToken);
        return response.StatusCode;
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

    /// <summary>A clock that stands still until the test moves it (ADR 0014).</summary>
    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
