// Console commands run with the owner role (ADR 0016, ADR 0017).
return await Wallet.Admin.AdminCommands.RunAsync(
    args,
    Environment.GetEnvironmentVariable,
    Console.Out,
    Console.Error,
    CancellationToken.None);
