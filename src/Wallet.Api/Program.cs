// The HTTP host (ADR 0016): on the port named by WALLET_PORT, as the restricted role named by
// WALLET_DB_APP_CONNECTION_STRING, with every path under /v1.
var app = Wallet.Api.WalletApi.Build(Wallet.Api.WalletApi.CreateBuilder(args));
app.Run();
