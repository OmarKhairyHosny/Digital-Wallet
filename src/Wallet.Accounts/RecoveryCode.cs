using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wallet.Accounts;

/// <summary>
/// One recovery code of an account, kept as the SHA-256 hash of the code, never the code
/// (ADR 0010). <see cref="AuthenticatorEnrolment"/> writes them; <see cref="AccountSignIn"/> deletes
/// one when it is used, so each works once.
/// </summary>
internal sealed class RecoveryCode
{
    // For EF Core, which sets the properties itself when it reads a row.
    private RecoveryCode()
    {
    }

    public long Id { get; private set; }

    public long AccountId { get; private set; }

    /// <summary>The SHA-256 hash of the code, 32 bytes.</summary>
    public byte[] CodeHash { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }

    public static RecoveryCode For(long accountId, SensitiveValue code, DateTimeOffset now) => new()
    {
        AccountId = accountId,
        CodeHash = RecoveryCodes.Hash(code),
        CreatedAt = now,
    };
}

/// <summary>
/// How <see cref="RecoveryCode"/> maps to the <c>recovery_code</c> table, for both
/// <see cref="AccountsDbContext"/> and the migrations in <c>Wallet.Database</c> (ADR 0013).
/// </summary>
internal sealed class RecoveryCodeMapping : IEntityTypeConfiguration<RecoveryCode>
{
    public const string Table = "recovery_code";

    public void Configure(EntityTypeBuilder<RecoveryCode> code)
    {
        code.ToTable(Table);

        code.HasKey(c => c.Id).HasName("pk_recovery_code");
        code.Property(c => c.Id).HasColumnName("id").UseIdentityAlwaysColumn();

        code.Property(c => c.AccountId).HasColumnName("account_id");
        code.HasOne<Account>()
            .WithMany()
            .HasForeignKey(c => c.AccountId)
            .HasConstraintName("fk_recovery_code_account")
            .OnDelete(DeleteBehavior.Restrict);

        code.Property(c => c.CodeHash).HasColumnName("code_hash").IsRequired();
        code.HasIndex(c => new { c.AccountId, c.CodeHash }).IsUnique().HasDatabaseName("ux_recovery_code_account_id_code_hash");

        code.Property(c => c.CreatedAt).HasColumnName("created_at");
    }
}
