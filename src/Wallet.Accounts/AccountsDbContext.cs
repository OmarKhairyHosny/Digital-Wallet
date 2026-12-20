using Microsoft.EntityFrameworkCore;

namespace Wallet.Accounts;

/// <summary>
/// The EF Core side of the split in ADR 0013, connected as the restricted role. It maps
/// tables the migrations in <c>Wallet.Database</c> create; it never creates or migrates any.
/// It maps none yet: the account tables arrive with sign-up.
/// </summary>
public sealed class AccountsDbContext(DbContextOptions<AccountsDbContext> options) : DbContext(options);
