using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Wallet.Accounts;
using Wallet.Api;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// The health endpoint, called through the real API (ADR 0014): "ok" and nothing else when
/// the database is reachable, and a Failure with no detail when it is not (ADR 0011, ADR 0012).
/// </summary>
public sealed class HealthEndpointTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    // Nothing listens on port 1 of the loopback address, so a connection there is refused at once.
    private const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Username=wallet_app;Password=unused;Database=wallet;Timeout=2";

    [Fact]
    public async Task The_health_endpoint_answers_ok_and_nothing_else_when_the_database_is_reachable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);

        using var response = await client.GetAsync("/v1/health", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(cancellationToken));
    }

    [Fact]
    public async Task The_health_endpoint_answers_a_Failure_with_no_detail_when_the_database_is_unreachable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);

        // The wallet started against a reachable database; now it loses it.
        app.Configuration[AccountsDatabase.AppConnectionSetting] = UnreachableDatabase;
        using var response = await client.GetAsync("/v1/health", cancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.DoesNotContain("\"detail\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.Ordinal);
        Assert.DoesNotContain("wallet_app", body, StringComparison.Ordinal);
        Assert.DoesNotContain("exception", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Nothing_is_served_outside_v1()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = await StartAsync(cancellationToken);
        using var client = ClientFor(app);

        using var response = await client.GetAsync("/health", cancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<WebApplication> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AccountsDatabase.AppConnectionSetting] = database.AppConnectionString,
        });
        var app = WalletApi.Build(builder);
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static HttpClient ClientFor(WebApplication app) =>
        new() { BaseAddress = new Uri(Assert.Single(app.Urls)) };
}
