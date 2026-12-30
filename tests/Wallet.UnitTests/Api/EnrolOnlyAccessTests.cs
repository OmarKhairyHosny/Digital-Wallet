using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// An enrol-only session is refused with 403 everywhere in the areas, except on an endpoint
/// that carries the enrolment mark; a full session is let in either way (ADR 0010). The
/// endpoints and the sign-in used here exist only in this test.
/// </summary>
public sealed class EnrolOnlyAccessTests
{
    private const string PlainPath = "/v1/test-only/plain";
    private const string EnrolmentPath = "/v1/test-only/enrolment";

    [Theory]
    [InlineData(PlainPath, true, HttpStatusCode.Forbidden)]
    [InlineData(PlainPath, false, HttpStatusCode.OK)]
    [InlineData(EnrolmentPath, true, HttpStatusCode.OK)]
    [InlineData(EnrolmentPath, false, HttpStatusCode.OK)]
    public async Task An_enrol_only_session_is_let_in_only_where_the_enrolment_mark_is(
        string path, bool enrolOnly, HttpStatusCode expected)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = TestWallet.CreateBuilder();
        builder.Services.AddAuthentication(EnrolOnlyTestSignIn.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, EnrolOnlyTestSignIn>(EnrolOnlyTestSignIn.SchemeName, configureOptions: null);
        await using var app = WalletApi.Build(builder);
        var holderArea = app.MapGroup(WalletApi.PathBase).MapHolderArea();
        holderArea.MapGet("/test-only/plain", () => Results.Text("plain"));
        holderArea.MapGet("/test-only/enrolment", () => Results.Text("enrolment")).MarkOpenToEnrolment();
        await app.StartAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(EnrolOnlyTestSignIn.Header, enrolOnly ? "yes" : "no");
        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Only_the_enrolment_endpoints_of_the_real_app_carry_the_enrolment_mark()
    {
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());

        var marked = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<OpenToEnrolment>() is not null)
            .Select(endpoint => endpoint.DisplayName)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "HTTP: POST /v1/authenticator => StartAsync",
                "HTTP: POST /v1/authenticator/confirm => ConfirmAsync",
                "HTTP: POST /v1/operator/authenticator => StartAsync",
                "HTTP: POST /v1/operator/authenticator/confirm => ConfirmAsync",
                "HTTP: PUT /v1/operator/password => AnswerAsync",
            ],
            marked);
    }

    [Theory]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("Token abc")]
    public async Task An_Authorization_header_without_a_bearer_token_answers_401_on_the_profile(string header)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        await app.StartAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profile");
        request.Headers.TryAddWithoutValidation("Authorization", header);
        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_profile_without_a_token_answers_401()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = WalletApi.Build(TestWallet.CreateBuilder());
        await app.StartAsync(cancellationToken);
        using var client = TestWallet.ClientFor(app);

        using var response = await client.GetAsync("/v1/profile", cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(new MediaTypeHeaderValue("application/problem+json").MediaType, response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>A test-only sign-in: a Holder's session, enrol-only when the header says "yes".</summary>
    private sealed class EnrolOnlyTestSignIn(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "EnrolOnlyTestSignIn";
        public const string Header = "X-Test-Enrol-Only";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var enrolOnly))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            List<Claim> claims = [new(AccountKindClaim.Type, AccountKindClaim.Holder)];
            if (enrolOnly == "yes")
            {
                claims.Add(new Claim(EnrolOnlyClaim.Type, EnrolOnlyClaim.Yes));
            }

            var user = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, SchemeName)));
        }
    }
}
