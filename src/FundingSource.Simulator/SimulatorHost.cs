using System.Globalization;

namespace FundingSource.Simulator;

/// <summary>
/// Puts the Funding Source simulator's own host together (ADR 0009). <c>Program</c> builds
/// and runs it as its own process; a test builds the same app and hosts it in memory.
/// </summary>
public static class SimulatorHost
{
    /// <summary>
    /// The environment variable that names the simulator's own port (ADR 0015). The
    /// simulator does not start without it; <c>.env.example</c> lists it with its value.
    /// </summary>
    public const string PortSetting = "FUNDING_SOURCE_SIMULATOR_PORT";

    /// <summary>The path of the simulator's own health check.</summary>
    public const string HealthPath = "/health";

    /// <summary>
    /// The path that takes one Funding Source request and answers it (ADR 0009). It is not
    /// under <c>/v1</c>: that prefix belongs to the wallet's API (ADR 0012).
    /// </summary>
    public const string RequestsPath = "/requests";

    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        var port = ReadPort(builder.Configuration);
        builder.WebHost.UseUrls(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}"));

        builder.Services.AddHealthChecks();
        builder.Services.AddProblemDetails();

        // One simulator for the whole app, so every request sees the same references.
        builder.Services.AddSingleton<FundingSourceSimulator>();
        return builder;
    }

    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        app.MapHealthChecks(HealthPath);
        app.MapPost(RequestsPath, RequestsEndpoint.AnswerAsync);
        return app;
    }

    private static int ReadPort(IConfiguration configuration)
    {
        var value = configuration[PortSetting];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Set {PortSetting} to the simulator's port; .env.example shows the value.");
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            throw new InvalidOperationException(
                $"{PortSetting} must be a port number from 1 to 65535, not '{value}'.");
        }

        return port;
    }
}
