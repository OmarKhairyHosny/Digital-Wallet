namespace Wallet.Accounts;

/// <summary>
/// Who an account belongs to: a Holder or an Operator, and nothing else. It is set when
/// the account is created and the database refuses to change it (ADR 0011).
/// </summary>
public enum AccountKind
{
    Holder,
    Operator,
}
