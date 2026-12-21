using Wallet.Accounts;

namespace Wallet.Api;

/// <summary>
/// The health endpoint (ADR 0011). It answers "ok" and nothing else when the wallet is up
/// and can reach its database as the restricted role. Otherwise it answers a Failure
/// (ADR 0012) that reveals nothing about why.
/// </summary>
internal static class HealthEndpoint
{
    public const string Path = "/health";

    public static async Task<IResult> AnswerAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (await CanReachTheDatabaseAsync(configuration, cancellationToken))
        {
            return Results.Text("ok");
        }

        // No detail: the reason stays on the server, never in the answer.
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<bool> CanReachTheDatabaseAsync(IConfiguration configuration, CancellationToken cancellationToken)
    {
        var connectionString = configuration[AccountsDatabase.AppConnectionSetting];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            return await AccountsDatabase.HasBeenMigratedAsync(connectionString, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Any way of not reaching the database is the same answer to the client.
            return false;
        }
    }
}
