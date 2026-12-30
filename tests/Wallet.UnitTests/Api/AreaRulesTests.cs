using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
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
    // The ADR 0011 exceptions that exist today. The Funding Source callback joins this
    // list when its ticket adds it.
    private static readonly string[] ExpectedOutsideTheAreas = ["GET /v1/health", "POST /v1/sign-in", "POST /v1/sign-up"];

    [Fact]
    public async Task Every_endpoint_has_exactly_one_area_rule_or_the_outside_mark()
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());

        var endpoints = EndpointsOf(app);

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint => Assert.True(
            HasExactlyOneAreaRule(endpoint),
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

    public static TheoryData<string> EndpointsWithTheWrongRule =>
    [
        "framework allow anonymous",
        "authorize without a named rule",
        "another named rule",
        "a policy object",
        "holder rule and outside mark",
        "holder rule twice",
    ];

    [Theory]
    [MemberData(nameof(EndpointsWithTheWrongRule))]
    public async Task The_check_refuses_an_endpoint_without_exactly_one_area_rule(string kind)
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        const string path = "/test-only/wrong-rule";
        var endpoint = app.MapGet(path, () => "x");
        _ = kind switch
        {
            "framework allow anonymous" => endpoint.AllowAnonymous(),
            "authorize without a named rule" => endpoint.RequireAuthorization(),
            "another named rule" => endpoint.RequireAuthorization("Some other rule"),
            "a policy object" => endpoint.RequireAuthorization(
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()),
            "holder rule and outside mark" => endpoint.RequireAuthorization(Areas.HolderRule).MarkOutsideTheAreas(),
            "holder rule twice" => endpoint.RequireAuthorization(Areas.HolderRule).RequireAuthorization(Areas.HolderRule),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var mapped = EndpointsOf(app).Single(e => e.RoutePattern.RawText == path);

        Assert.False(HasExactlyOneAreaRule(mapped), $"{kind}: [{string.Join(", ", Rules(mapped))}]");
    }

    [Theory]
    [InlineData(Areas.HolderRule)]
    [InlineData(Areas.OperatorRule)]
    [InlineData(nameof(OutsideTheAreas))]
    public async Task The_check_accepts_an_endpoint_with_exactly_one_area_rule(string rule)
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        const string path = "/test-only/right-rule";
        var endpoint = app.MapGet(path, () => "x");
        _ = rule == nameof(OutsideTheAreas) ? endpoint.MarkOutsideTheAreas() : endpoint.RequireAuthorization(rule);

        var mapped = EndpointsOf(app).Single(e => e.RoutePattern.RawText == path);

        Assert.True(HasExactlyOneAreaRule(mapped), $"{rule}: [{string.Join(", ", Rules(mapped))}]");
    }

    private static readonly string[] AreaRules = [Areas.HolderRule, Areas.OperatorRule, nameof(OutsideTheAreas)];

    // Exactly one rule, and that rule is one of the three: a bare RequireAuthorization(),
    // another named rule, a policy object, or the framework's AllowAnonymous() all fail.
    private static bool HasExactlyOneAreaRule(RouteEndpoint endpoint) =>
        Rules(endpoint) is [var rule] && AreaRules.Contains(rule, StringComparer.Ordinal);

    private static List<RouteEndpoint> EndpointsOf(IEndpointRouteBuilder app) =>
        [.. app.DataSources.SelectMany(source => source.Endpoints).Cast<RouteEndpoint>()];

    private static List<string> Rules(RouteEndpoint endpoint)
    {
        var rules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(rule => rule.Policy ?? "(authorize without a named rule)")
            .ToList();
        rules.AddRange(endpoint.Metadata.GetOrderedMetadata<IAllowAnonymous>()
            .Select(mark => mark is OutsideTheAreas ? nameof(OutsideTheAreas) : mark.GetType().Name));
        rules.AddRange(endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>()
            .Select(_ => "(a policy object)"));
        return rules;
    }

    private static string Name(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["(any)"];
        return $"{string.Join(",", methods)} {endpoint.RoutePattern.RawText}";
    }
}
