using System.Globalization;

namespace Wallet.Api;

/// <summary>
/// Puts the HTTP host together (ADR 0016). <c>Program</c> builds and runs it; a test can
/// build the same app and replace a service first, such as the clock (ADR 0014).
/// </summary>
public static class WalletApi
{
    /// <summary>
    /// The environment variable that names the wallet's own port (ADR 0015). The wallet
    /// does not start without it; <c>.env.example</c> lists it with its value.
    /// </summary>
    public const string PortSetting = "WALLET_PORT";

    /// <summary>Every path starts with this (ADR 0012).</summary>
    public const string PathBase = "/v1";

    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        var port = ReadPort(builder.Configuration);
        builder.WebHost.UseUrls(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}"));

        // The app's one clock: all code takes the time from here, never from the system
        // or the database (ADR 0014).
        builder.Services.AddSingleton(TimeProvider.System);

        // Data Protection keys kept in the folder its setting names (ADR 0010). Registered
        // first, so a missing keys setting is named before the database is reached.
        DataProtectionKeys.AddDataProtectionKeys(builder.Services);

        // Starting against a database that has not been migrated fails (ADR 0013).
        builder.Services.AddHostedService<DatabaseMigratedCheck>();

        // Accounts, through ASP.NET Core Identity and its EF Core storage (ADRs 0010, 0013).
        AccountsIdentity.AddAccountsIdentity(builder.Services);

        // Every error answer in one shape, carrying the correlation ID (Problems).
        Problems.AddProblems(builder.Services);

        // The Holder and Operator areas, and deny by default (ADR 0011).
        Areas.AddAreas(builder.Services);

        // One JSON object per entry on the console, each carrying the request's trace ID,
        // which is its correlation ID (ADR 0017). The framework's own per-request entries
        // are left out: RequestLogging writes the one entry a request gets.
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
        builder.Logging.Configure(options =>
            options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        return builder;
    }

    /// <summary>Builds the app and maps its endpoints, all under <see cref="PathBase"/>.</summary>
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var app = builder.Build();

        app.UseMiddleware<RequestLogging>();
        Problems.UseProblems(app);
        app.UseAuthentication();
        app.UseAuthorization();

        var v1 = app.MapGroup(PathBase);

        // Outside the Holder and Operator areas, explicitly marked: they need no session (ADR 0011).
        v1.MapGet(HealthEndpoint.Path, HealthEndpoint.AnswerAsync).MarkOutsideTheAreas();
        v1.MapPost(SignUpEndpoint.Path, SignUpEndpoint.AnswerAsync).MarkOutsideTheAreas();
        v1.MapPost(SignInEndpoint.Path, SignInEndpoint.AnswerAsync).MarkOutsideTheAreas();

        // Every other endpoint goes in v1.MapHolderArea() or v1.MapOperatorArea() (Areas).
        var holderArea = v1.MapHolderArea();
        holderArea.MapGet(ProfileEndpoint.Path, ProfileEndpoint.AnswerAsync);
        holderArea.MapPut(DisplayNameEndpoint.Path, DisplayNameEndpoint.AnswerAsync);
        holderArea.MapPut(PasswordEndpoint.Path, PasswordEndpoint.AnswerAsync);
        holderArea.MapPost(AuthenticatorEndpoints.StartPath, AuthenticatorEndpoints.StartAsync).MarkOpenToEnrolment();
        holderArea.MapPost(AuthenticatorEndpoints.ConfirmPath, AuthenticatorEndpoints.ConfirmAsync).MarkOpenToEnrolment();
        holderArea.MapGet(SessionsEndpoints.Path, SessionsEndpoints.ListAsync);
        holderArea.MapDelete(SessionsEndpoints.OnePath, SessionsEndpoints.EndAsync);
        holderArea.MapDelete(SessionsEndpoints.Path, SessionsEndpoints.EndAllAsync);

        // An Operator's first sign-in: the password first, then the same enrolment as a Holder's.
        // With a full session, the same password endpoint changes the password.
        var operatorArea = v1.MapOperatorArea();
        operatorArea.MapPut(OperatorPasswordEndpoint.Path, OperatorPasswordEndpoint.AnswerAsync).MarkOpenToEnrolment();
        operatorArea.MapPost(AuthenticatorEndpoints.OperatorStartPath, AuthenticatorEndpoints.StartAsync).MarkOpenToEnrolment();
        operatorArea.MapPost(AuthenticatorEndpoints.OperatorConfirmPath, AuthenticatorEndpoints.ConfirmAsync).MarkOpenToEnrolment();
        operatorArea.MapGet(SessionsEndpoints.OperatorPath, SessionsEndpoints.ListAsync);
        operatorArea.MapDelete(SessionsEndpoints.OperatorOnePath, SessionsEndpoints.EndAsync);
        operatorArea.MapDelete(SessionsEndpoints.OperatorPath, SessionsEndpoints.EndAllAsync);

        return app;
    }

    private static int ReadPort(IConfiguration configuration)
    {
        var value = configuration[PortSetting];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Set {PortSetting} to the wallet's port; .env.example shows the value.");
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
