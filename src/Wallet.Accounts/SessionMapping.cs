using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wallet.Accounts;

/// <summary>
/// How <see cref="Session"/> maps to the <c>session</c> table. <see cref="AccountsDbContext"/>
/// reads and writes with it, and the model in <c>Wallet.Database</c> builds its migrations
/// from it, so the two cannot drift apart. The checks and the permissions are explicit SQL
/// in the migration (ADR 0013).
/// </summary>
internal sealed class SessionMapping : IEntityTypeConfiguration<Session>
{
    public const string Table = "session";

    public void Configure(EntityTypeBuilder<Session> session)
    {
        session.ToTable(Table);

        session.HasKey(s => s.Id).HasName("pk_session");
        session.Property(s => s.Id).HasColumnName("id").UseIdentityAlwaysColumn();

        session.Property(s => s.AccountId).HasColumnName("account_id");
        session.HasOne<Account>()
            .WithMany()
            .HasForeignKey(s => s.AccountId)
            .HasConstraintName("fk_session_account")
            .OnDelete(DeleteBehavior.Restrict);
        session.HasIndex(s => s.AccountId).HasDatabaseName("ix_session_account_id");

        session.Property(s => s.TokenHash).HasColumnName("token_hash").IsRequired();
        session.HasIndex(s => s.TokenHash).IsUnique().HasDatabaseName("ux_session_token_hash");

        session.Property(s => s.EnrolOnly).HasColumnName("enrol_only");
        session.Property(s => s.StartedAt).HasColumnName("started_at");
        session.Property(s => s.LastUsedAt).HasColumnName("last_used_at");
        session.Property(s => s.IdleEndsAt).HasColumnName("idle_ends_at");
        session.Property(s => s.EndsAt).HasColumnName("ends_at");
    }
}
