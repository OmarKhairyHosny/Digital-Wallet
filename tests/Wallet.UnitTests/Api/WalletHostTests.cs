using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The wallet reads all its configuration from the environment and refuses to start,
/// naming the setting, when one it needs is missing (ADR 0015).
/// </summary>
public sealed class WalletHostTests
{
    private const string PortSetting = "WALLET_PORT";
    private const string AppConnectionSetting = "WALLET_DB_APP_CONNECTION_STRING";

    [Fact]
    public void The_port_setting_is_the_documented_environment_variable()
    {
        Assert.Equal(PortSetting, WalletApi.PortSetting);
    }

    [Fact]
    public void The_wallet_listens_on_the_port_its_setting_names()
    {
        var builder = WalletApi.CreateBuilder([$"--{PortSetting}=5098"]);

        Assert.Equal("http://localhost:5098", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [Fact]
    public void The_wallet_does_not_start_without_its_port_setting()
    {
        var error = Assert.Throws<InvalidOperationException>(() => WalletApi.CreateBuilder([]));

        Assert.Contains(PortSetting, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not-a-port")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    public void The_wallet_does_not_start_on_a_value_that_is_not_a_port(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => WalletApi.CreateBuilder([$"--{PortSetting}={value}"]));

        Assert.Contains(PortSetting, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_wallet_does_not_start_without_its_database_setting()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = WalletApi.CreateBuilder([$"--{PortSetting}=5098"]);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        TestKeysFolder.GiveTo(builder);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AppConnectionSetting] = "",
        });
        await using var app = WalletApi.Build(builder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(cancellationToken));

        Assert.Contains(AppConnectionSetting, error.Message, StringComparison.Ordinal);
    }
}
