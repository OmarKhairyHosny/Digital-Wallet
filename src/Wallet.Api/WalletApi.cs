namespace Wallet.Api;

/// <summary>
/// Puts the HTTP host together (ADR 0016). <c>Program</c> builds and runs it; a test can
/// build the same app and replace a service first, such as the clock (ADR 0014).
/// </summary>
public static class WalletApi
{
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // The app's one clock: all code takes the time from here, never from the system
        // or the database (ADR 0014).
        builder.Services.AddSingleton(TimeProvider.System);

        // Starting against a database that has not been migrated fails (ADR 0013).
        builder.Services.AddHostedService<DatabaseMigratedCheck>();
        return builder;
    }
}
