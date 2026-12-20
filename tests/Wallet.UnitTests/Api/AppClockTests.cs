using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The app has one clock, the registered <see cref="TimeProvider"/>, and a test can put
/// its own clock in its place and move it forward without waiting (ADR 0014).
/// </summary>
public sealed class AppClockTests
{
    [Fact]
    public async Task The_app_takes_the_time_from_one_registered_time_provider_the_system_clock()
    {
        await using var app = WalletApi.CreateBuilder(["--WALLET_PORT=5098"]).Build();

        var clocks = app.Services.GetServices<TimeProvider>();

        Assert.Same(TimeProvider.System, Assert.Single(clocks));
    }

    [Fact]
    public async Task Moving_the_test_clock_forward_moves_the_time_the_app_sees()
    {
        // One minute before midnight in Riyadh (UTC+3).
        var start = new DateTimeOffset(2026, 12, 19, 20, 59, 0, TimeSpan.Zero);
        var clock = new TestClock(start);
        var builder = WalletApi.CreateBuilder(["--WALLET_PORT=5098"]);
        builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
        await using var app = builder.Build();

        var appClock = Assert.Single(app.Services.GetServices<TimeProvider>());
        Assert.Equal(start, appClock.GetUtcNow());

        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(start.AddHours(1), appClock.GetUtcNow());
    }
}
