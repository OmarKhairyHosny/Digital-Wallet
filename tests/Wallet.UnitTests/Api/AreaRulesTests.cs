using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// Every endpoint the real app maps has exactly one of: the Holder rule, the Operator rule,
/// the "outside the areas" mark (ADR 0011). A new endpoint cannot be added in no area, or
/// in two, without this failing.
/// </summary>
public sealed class AreaRulesTests
{
    // The ADR 0011 exceptions that exist today. Sign-up, sign-in and the Funding Source
    // callback join this list when their tickets add them.
    private static readonly string[] ExpectedOutsideTheAreas = ["GET /v1/health"];

    [Fact]
    public async Task Every_endpoint_has_exactly_one_area_rule_or_the_outside_mark()
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());

        var endpoints = EndpointsOf(app);

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => Assert.True(
            Rules(endpoint).Count == 1,
            $"{Name(endpoint)} has [{string.Join(", ", Rules(endpoint))}]; it needs exactly one of " +
            $"{Areas.HolderRule}, {Areas.OperatorRule}, {nameof(OutsideTheAreas)}."));
    }

    [Fact]
    public async Task Only_the_health_endpoint_is_outside_the_areas()
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());

        var outside = EndpointsOf(app)
            .Where(endpoint => endpoint.Metadata.GetMetadata<OutsideTheAreas>() is not null)
            .Select(Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(ExpectedOutsideTheAreas, outside);
    }

    private static List<RouteEndpoint> EndpointsOf(IEndpointRouteBuilder app) =>
        [.. app.DataSources.SelectMany(source => source.Endpoints).Cast<RouteEndpoint>()];

    private static List<string> Rules(RouteEndpoint endpoint)
    {
        var rules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(rule => rule.Policy ?? "(authorize without a named rule)")
            .ToList();
        rules.AddRange(endpoint.Metadata.GetOrderedMetadata<IAllowAnonymous>()
            .Select(mark => mark is OutsideTheAreas ? nameof(OutsideTheAreas) : mark.GetType().Name));
        return rules;
    }

    private static string Name(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["(any)"];
        return $"{string.Join(",", methods)} {endpoint.RoutePattern.RawText}";
    }
}
