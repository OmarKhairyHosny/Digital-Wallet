using System.Net;
using FundingSource.Simulator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Wallet.UnitTests.Simulator;

/// <summary>
/// The Funding Source simulator is its own process on its own port, with its own health
/// check, and a test can host the same app in memory (ADR 0009, ADR 0015).
/// </summary>
public sealed class SimulatorHostTests
{
    private const string PortSetting = "FUNDING_SOURCE_SIMULATOR_PORT";

    [Fact]
    public async Task The_simulator_hosted_in_memory_answers_its_health_check()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = SimulatorHost.CreateBuilder([$"--{PortSetting}=5099"]);
        // Inside the test process, on a free loopback port, so no fixed port can clash.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = SimulatorHost.Build(builder);
        await app.StartAsync(cancellationToken);

        using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
        using var response = await client.GetAsync("/health", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(cancellationToken));
    }

    [Fact]
    public void The_simulator_listens_on_the_port_its_setting_names()
    {
        var builder = SimulatorHost.CreateBuilder([$"--{PortSetting}=5099"]);

        Assert.Equal("http://localhost:5099", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [Fact]
    public void The_port_setting_is_the_documented_environment_variable()
    {
        Assert.Equal(PortSetting, SimulatorHost.PortSetting);
    }

    [Fact]
    public void The_simulator_does_not_start_without_its_port_setting()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SimulatorHost.CreateBuilder([]));

        Assert.Contains(PortSetting, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not-a-port")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    public void The_simulator_does_not_start_on_a_value_that_is_not_a_port(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SimulatorHost.CreateBuilder([$"--{PortSetting}={value}"]));

        Assert.Contains(PortSetting, error.Message, StringComparison.Ordinal);
    }
}
