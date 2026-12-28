using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Wallet.Api;

/// <summary>
/// The claim on the framework's authenticated user that carries the account's kind
/// (ADR 0011). Sign-in puts it on the user; the area rules read it.
/// </summary>
public static class AccountKindClaim
{
    /// <summary>The claim's name.</summary>
    public const string Type = "account_kind";

    /// <summary>The value for a Holder's session.</summary>
    public const string Holder = "Holder";

    /// <summary>The value for an Operator's session.</summary>
    public const string Operator = "Operator";
}

/// <summary>
/// The marker an endpoint carries when it is one of the ADR 0011 exceptions outside both
/// areas: sign-up, sign-in, the signed Funding Source callback, and the health endpoint.
/// It lets in a request with or without a session.
/// </summary>
public sealed class OutsideTheAreas : IAllowAnonymous
{
    internal static readonly OutsideTheAreas Mark = new();

    private OutsideTheAreas()
    {
    }
}

/// <summary>
/// The Holder area and the Operator area (ADR 0011). Each is a route group with one access
/// rule for the whole area; it adds no path segment. An endpoint in neither area, and not
/// marked <see cref="OutsideTheAreas"/>, is refused whoever calls it. A request with no
/// session gets 401; a session of the wrong kind gets 403.
/// </summary>
public static class Areas
{
    /// <summary>The access rule of the Holder area: a Holder's session.</summary>
    public const string HolderRule = "Holder area";

    /// <summary>The access rule of the Operator area: an Operator's session.</summary>
    public const string OperatorRule = "Operator area";

    /// <summary>The authentication scheme until sign-in exists: every request has no session.</summary>
    public const string NoSessionScheme = "NoSessionYet";

    /// <summary>The Holder area, a route group under <paramref name="v1"/> with no path of its own.</summary>
    public static RouteGroupBuilder MapHolderArea(this IEndpointRouteBuilder v1) =>
        v1.MapGroup(string.Empty).RequireAuthorization(HolderRule);

    /// <summary>The Operator area, a route group under <paramref name="v1"/> with no path of its own.</summary>
    public static RouteGroupBuilder MapOperatorArea(this IEndpointRouteBuilder v1) =>
        v1.MapGroup(string.Empty).RequireAuthorization(OperatorRule);

    /// <summary>Marks an endpoint as one of the ADR 0011 exceptions outside both areas.</summary>
    public static TBuilder MarkOutsideTheAreas<TBuilder>(this TBuilder endpoint)
        where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(OutsideTheAreas.Mark);

    internal static void AddAreas(IServiceCollection services)
    {
        // Sessions do not exist yet: this scheme finds none, so the areas refuse every
        // real request. The sign-in ticket replaces it.
        services.AddAuthentication(NoSessionScheme)
            .AddScheme<AuthenticationSchemeOptions, NoSessionYet>(NoSessionScheme, configureOptions: null);

        services.AddAuthorizationBuilder()
            .AddPolicy(HolderRule, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(AccountKindClaim.Type, AccountKindClaim.Holder))
            .AddPolicy(OperatorRule, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim(AccountKindClaim.Type, AccountKindClaim.Operator))
            // Denied by default. A request that matched no endpoint passes, so a path that
            // does not exist still answers 404.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAssertion(context => context.Resource is HttpContext http && http.GetEndpoint() is null)
                .Build());
    }

    private sealed class NoSessionYet(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }
}
