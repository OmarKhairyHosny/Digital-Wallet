namespace Wallet.Accounts;

/// <summary>
/// Encrypts an authenticator secret before it is stored, and decrypts it again (ADR 0010).
/// The HTTP host gives it, with ASP.NET Core Data Protection, so this project needs no
/// ASP.NET Core assembly (ADR 0016).
/// </summary>
public interface IAuthenticatorSecretProtector
{
    /// <summary>The secret in the encrypted form that is stored.</summary>
    string Protect(SensitiveValue secret);

    /// <summary>The secret again, from its stored form.</summary>
    SensitiveValue Unprotect(string protectedSecret);
}
