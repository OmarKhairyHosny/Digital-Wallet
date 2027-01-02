using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wallet.Accounts;

/// <summary>
/// How <see cref="Account"/> maps to the <c>account</c> table. <see cref="AccountsDbContext"/>
/// reads and writes with it, and the model in <c>Wallet.Database</c> builds its migrations
/// from it, so the two cannot drift apart. The checks, the fixed kind and the permissions
/// are explicit SQL in the migration (ADR 0013).
/// </summary>
public sealed class AccountMapping : IEntityTypeConfiguration<Account>
{
    public const string Table = "account";

    public void Configure(EntityTypeBuilder<Account> account)
    {
        account.ToTable(Table);

        account.HasKey(a => a.Id).HasName("pk_account");
        account.Property(a => a.Id).HasColumnName("id").UseIdentityAlwaysColumn();

        account.Property(a => a.Kind)
            .HasColumnName("kind")
            .HasConversion(kind => ToColumn(kind), value => FromColumn(value))
            .IsRequired();

        // Stored in lowercase, which a check constraint holds, so a unique index on the
        // column is unique in any mix of capitals, across Holders and Operators (ADR 0011).
        account.Property(a => a.UserName).HasColumnName("user_name").IsRequired();
        account.HasIndex(a => a.UserName).IsUnique().HasDatabaseName("ux_account_user_name");

        account.Property(a => a.DisplayName).HasColumnName("display_name");
        account.Property(a => a.CreatedAt).HasColumnName("created_at");

        // Only a hash made by Identity's password hasher, never the password (ADR 0010). An
        // Operator's first one is a one-time password, which ends and must be changed.
        account.Property(a => a.PasswordHash).HasColumnName("password_hash");
        account.Property(a => a.PasswordExpiresAt).HasColumnName("password_expires_at");
        account.Property(a => a.MustChangePassword).HasColumnName("must_change_password");
        account.Property(a => a.RemovedAt).HasColumnName("removed_at");
        account.Ignore(a => a.IsRemoved);
        account.Ignore(a => a.IsOperatorBeforeFirstSignIn);

        // Wrong passwords in a row, and the end of the sign-in lock they cause, by the app's
        // clock (ADR 0014). AccountSignIn reads and writes them; Identity's own lockout, which
        // reads the system time, stays off.
        account.Property(a => a.AccessFailedCount).HasColumnName("access_failed_count");
        account.Property(a => a.LockoutEnd).HasColumnName("lockout_end");

        // The authenticator app (ADR 0010): its secret, encrypted with Data Protection; whether
        // enrolment is finished; and the step of the last code accepted, so none is used twice.
        account.Property(a => a.AuthenticatorSecret).HasColumnName("authenticator_secret");
        account.Property(a => a.TwoFactorEnabled).HasColumnName("two_factor_enabled");
        account.Property(a => a.AuthenticatorLastStep).HasColumnName("authenticator_last_step");

        // A new app's secret, encrypted the same way, while a change of app waits to be
        // confirmed (story 30).
        account.Property(a => a.PendingAuthenticatorSecret).HasColumnName("pending_authenticator_secret");

        // Sign-up collects no email address and no phone number, so there are no columns
        // for them (BRD 3.1). The rest of Identity's columns arrive with the tickets that
        // use them.
        account.Ignore(a => a.NormalizedUserName);
        account.Ignore(a => a.Email);
        account.Ignore(a => a.NormalizedEmail);
        account.Ignore(a => a.EmailConfirmed);
        account.Ignore(a => a.PhoneNumber);
        account.Ignore(a => a.PhoneNumberConfirmed);
        account.Ignore(a => a.SecurityStamp);
        account.Ignore(a => a.ConcurrencyStamp);
        account.Ignore(a => a.LockoutEnabled);
    }

    private static string ToColumn(AccountKind kind) => kind switch
    {
        AccountKind.Holder => "holder",
        AccountKind.Operator => "operator",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An account is a Holder or an Operator."),
    };

    private static AccountKind FromColumn(string value) => value switch
    {
        "holder" => AccountKind.Holder,
        "operator" => AccountKind.Operator,
        _ => throw new InvalidOperationException($"The database holds an account kind it should refuse: {value}."),
    };
}
