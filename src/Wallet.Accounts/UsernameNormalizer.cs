using Microsoft.AspNetCore.Identity;

namespace Wallet.Accounts;

/// <summary>
/// How Identity looks an account up by name: by the name as stored, in lowercase
/// (<see cref="Username.TryNormalize"/>), so <c>Omar_1</c> finds <c>omar_1</c>. A name that
/// breaks the Username rule is left as it is, and so finds no account.
/// </summary>
/// <remarks>
/// The namespace is Identity's, but the type comes from <c>Microsoft.Extensions.Identity.Core</c>,
/// not from an ASP.NET Core assembly.
/// </remarks>
public sealed class UsernameNormalizer : ILookupNormalizer
{
    public string? NormalizeName(string? name) =>
        Username.TryNormalize(name, out var username) ? username : name;

    // Sign-up collects no email address (BRD 3.1); there is nothing to look up by.
    public string? NormalizeEmail(string? email) => email;
}
