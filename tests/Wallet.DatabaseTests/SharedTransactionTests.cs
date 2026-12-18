using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Wallet.Database;
using Wallet.DatabaseTests.Support;

namespace Wallet.DatabaseTests;

/// <summary>
/// Compatibility check for ADR 0013: "both styles share a transaction when needed", as when
/// an Operator Action and the Freeze it records commit together (ADR 0011). A write through
/// EF Core and a write through hand-written SQL must commit, or roll back, as one.
/// Re-run when the PostgreSQL pin moves (ADR 0004).
/// </summary>
public sealed class SharedTransactionTests(MigratedDatabase database) : IClassFixture<MigratedDatabase>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_EF_Core_write_and_a_hand_written_SQL_write_commit_or_roll_back_together(bool commit)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var efCoreKey = Guid.NewGuid().ToString();
        var sqlKey = Guid.NewGuid().ToString();

        await using (var context = database.CreateContext())
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            context.CompatibilityProbes.Add(new CompatibilityProbe { UniqueKey = efCoreKey });
            await context.SaveChangesAsync(cancellationToken);

            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            var npgsqlTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();

            // The hand-written SQL sees the EF Core write before it is committed, so they are in one transaction.
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO compatibility_probe (unique_key, signed_value, non_negative_value)
                SELECT @sql_key, 0, 0
                WHERE EXISTS (SELECT 1 FROM compatibility_probe WHERE unique_key = @ef_core_key)
                """,
                connection,
                npgsqlTransaction))
            {
                insert.Parameters.Add(new NpgsqlParameter<string>("sql_key", sqlKey));
                insert.Parameters.Add(new NpgsqlParameter<string>("ef_core_key", efCoreKey));
                Assert.Equal(1, await insert.ExecuteNonQueryAsync(cancellationToken));
            }

            if (commit)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            else
            {
                await transaction.RollbackAsync(cancellationToken);
            }
        }

        var expected = commit ? new[] { efCoreKey, sqlKey } : [];
        Assert.Equal(expected.Order(), await StoredKeysAsync([efCoreKey, sqlKey], cancellationToken));
    }

    /// <summary>Reads from a separate connection, which sees only what was committed.</summary>
    private async Task<List<string>> StoredKeysAsync(string[] keys, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT unique_key FROM compatibility_probe WHERE unique_key = ANY(@keys) ORDER BY unique_key",
            connection);
        command.Parameters.Add(new NpgsqlParameter<string[]>("keys", keys));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var stored = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            stored.Add(reader.GetString(0));
        }

        return stored;
    }
}
