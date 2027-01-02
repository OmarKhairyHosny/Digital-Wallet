using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// An endpoint's path matches its area (ADR 0011): every endpoint in the Operator area is
/// under <c>/v1/operator/</c>, and no endpoint in the Holder area is. The endpoints are read
/// from the real app, so an endpoint added later is checked with no change here. An
/// endpoint's area is the last area rule on it, as in the refusal tests.
/// </summary>
public sealed class AreaPathTests
{
    private const string OperatorPathStart = WalletApi.PathBase + "/operator/";

    [Fact]
    public void Every_Operator_endpoint_is_under_the_operator_path_and_no_Holder_endpoint_is()
    {
        var app = WalletApi.Build(TestWallet.CreateBuilder());
        var endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => (
                Area: endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .Select(data => data.Policy)
                    .LastOrDefault(policy => policy is Areas.HolderRule or Areas.OperatorRule),
                Path: endpoint.RoutePattern.RawText ?? string.Empty,
                Name: endpoint.DisplayName ?? endpoint.RoutePattern.RawText ?? "(no name)"))
            .Where(endpoint => endpoint.Area is not null)
            .ToList();
        Assert.Contains(endpoints, endpoint => endpoint.Area == Areas.HolderRule);
        Assert.Contains(endpoints, endpoint => endpoint.Area == Areas.OperatorRule);

        var wrong = endpoints
            .Where(endpoint => endpoint.Path.StartsWith(OperatorPathStart, StringComparison.Ordinal)
                != (endpoint.Area == Areas.OperatorRule))
            .Select(endpoint => $"{endpoint.Name} is in the {endpoint.Area}")
            .ToList();

        Assert.True(
            wrong.Count == 0,
            $"Endpoints whose path does not match their area (the Operator area is exactly the paths under {OperatorPathStart}):\n"
                + string.Join("\n", wrong));
    }
}
