// Console commands run with the owner role (ADR 0016, ADR 0017), on the one clock made here (ADR 0014).
return await Wallet.Admin.AdminCommands.RunAsync(
    args,
    Environment.GetEnvironmentVariable,
    new Wallet.Admin.AdminClock(),
    Console.Out,
    Console.Error,
    CancellationToken.None);
