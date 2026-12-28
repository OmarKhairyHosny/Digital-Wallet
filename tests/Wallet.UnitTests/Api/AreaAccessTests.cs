using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The Holder area lets in only a Holder's session and the Operator area only an
/// Operator's; no session gets 401 and the wrong kind 403. An endpoint in neither area and
/// without the mark is refused, whoever calls it (ADR 0011). The endpoints and the sign-in
/// used here exist only in this test.
/// </summary>
public sealed class AreaAccessTests
{
    private const string HolderPath = "/v1/test-only/holder";
    private const string OperatorPath = "/v1/test-only/operator";
    private const string UnmarkedPath = "/v1/test-only/in-no-area";

    [Theory]
    [InlineData(HolderPath, AccountKindClaim.Holder, HttpStatusCode.OK)]
    [InlineData(HolderPath, AccountKindClaim.Operator, HttpStatusCode.Forbidden)]
    [InlineData(HolderPath, null, HttpStatusCode.Unauthorized)]
    [InlineData(OperatorPath, AccountKindClaim.Operator, HttpStatusCode.OK)]
    [InlineData(OperatorPath, AccountKindClaim.Holder, HttpStatusCode.Forbidden)]
    [InlineData(OperatorPath, null, HttpStatusCode.Unauthorized)]
    public async Task An_area_lets_in_only_its_own_kind_of_session(string path, string? accountKind, HttpStatusCode expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(signIn: true, cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.SendAsync(TestSignIn.Get(path, accountKind), cancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(AccountKindClaim.Holder)]
    [InlineData(AccountKindClaim.Operator)]
    [InlineData(null)]
    public async Task An_endpoint_in_no_area_and_without_the_mark_is_refused_whoever_calls_it(string? accountKind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(signIn: true, cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.SendAsync(TestSignIn.Get(UnmarkedPath, accountKind), cancellationToken);

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Theory]
    [InlineData(HolderPath)]
    [InlineData(OperatorPath)]
    [InlineData(UnmarkedPath)]
    public async Task Without_sign_in_the_real_app_refuses_every_request_with_401(string path)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartWithTestEndpointsAsync(signIn: false, cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.GetAsync(path, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_health_endpoint_answers_without_a_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        await app.StartAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        // "ok" with a database, a Failure without one: never a refusal for want of a session.
        using var response = await client.GetAsync("/v1/health", cancellationToken);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_path_that_does_not_exist_answers_404()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        await app.StartAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.GetAsync("/v1/no-such-path", cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<WebApplication> StartWithTestEndpointsAsync(bool signIn, CancellationToken cancellationToken)
    {
        var builder = TestWallet.CreateBuilder();
        if (signIn)
        {
            TestSignIn.AddTo(builder.Services);
        }

        var app = WalletApi.Build(builder);
        var v1 = app.MapGroup(WalletApi.PathBase);
        v1.MapHolderArea().MapGet("/test-only/holder", () => Results.Text("holder"));
        v1.MapOperatorArea().MapGet("/test-only/operator", () => Results.Text("operator"));
        v1.MapGet("/test-only/in-no-area", () => Results.Text("nobody should see this"));
        await app.StartAsync(cancellationToken);
        return app;
    }
}
