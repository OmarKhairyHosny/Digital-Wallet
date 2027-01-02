using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// No Holder endpoint takes a Wallet ID or a Holder ID (ADR 0011): the Holder is always the
/// one the session names. The endpoints are read from the real app, so an endpoint added
/// later is checked with no change here. The one route parameter a Holder endpoint may have
/// is <c>sessionId</c>, naming one of the Holder's own sessions.
/// </summary>
public sealed class HolderRouteParameterTests
{
    private static readonly string[] Allowed = ["sessionId"];

    [Fact]
    public void No_Holder_endpoint_has_a_route_parameter_other_than_sessionId()
    {
        var app = WalletApi.Build(TestWallet.CreateBuilder());
        var holderEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(data => data.Policy == Areas.HolderRule))
            .ToList();
        Assert.NotEmpty(holderEndpoints);

        var wrong = holderEndpoints
            .SelectMany(endpoint => endpoint.RoutePattern.Parameters
                .Where(parameter => !Allowed.Contains(parameter.Name, StringComparer.Ordinal))
                .Select(parameter => $"{endpoint.RoutePattern.RawText}: {{{parameter.Name}}}"))
            .ToList();

        Assert.True(wrong.Count == 0, "Holder endpoints with a route parameter other than sessionId:\n" + string.Join("\n", wrong));
    }
}
