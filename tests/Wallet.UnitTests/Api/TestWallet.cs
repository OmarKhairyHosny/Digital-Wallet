using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The real wallet, built for a test: on a free loopback port, without the start-up check
/// that needs a migrated database. Only a test uses it.
/// </summary>
internal static class TestWallet
{
    public static WebApplicationBuilder CreateBuilder()
    {
        var builder = WalletApi.CreateBuilder(["--WALLET_PORT=5098"]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        var migratedCheck = builder.Services.Single(service =>
            service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType?.Name == "DatabaseMigratedCheck");
        builder.Services.Remove(migratedCheck);
        return builder;
    }

    public static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };
}

/// <summary>
/// A test-only way to sign in: the request names its session's account kind in a header,
/// and this scheme turns it into the framework's authenticated user. The real app has no
/// such thing.
/// </summary>
internal sealed class TestSignIn(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestSignIn";
    public const string Header = "X-Test-Account-Kind";

    public static void AddTo(IServiceCollection services) =>
        services.AddAuthentication(SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestSignIn>(SchemeName, configureOptions: null);

    public static HttpRequestMessage Get(string path, string? accountKind)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accountKind is not null)
        {
            request.Headers.Add(Header, accountKind);
        }

        return request;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var kind))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim(AccountKindClaim.Type, kind.ToString())], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
