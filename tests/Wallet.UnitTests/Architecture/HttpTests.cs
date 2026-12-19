using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// Only the HTTP host, <c>Wallet.Api</c>, knows about HTTP; <c>Wallet.Money</c> knows
/// nothing of it at all (ADR 0016).
/// </summary>
public sealed class HttpTests
{
    private const string AspNetCore = "Microsoft.AspNetCore";

    // Where .NET keeps HTTP, as both assembly and namespace names. All of System.Net is
    // in, not only System.Net.Http: HTTP types such as HttpStatusCode, HttpVersion and
    // WebHeaderCollection sit in System.Net itself, and Wallet.Money has no use for the
    // network at all, so no HTTP type there can slip past a list of names.
    private static readonly string[] HttpPlaces = [AspNetCore, "System.Net", "Microsoft.Extensions.Http"];

    public static TheoryData<string> WalletProjectsOtherThanTheApi => new(
        SourceProject.All.Keys
            .Where(name => SourceProject.IsWallet(name) && name != "Wallet.Api")
            .Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(WalletProjectsOtherThanTheApi))]
    public void A_Wallet_project_other_than_the_Api_does_not_build_on_ASP_NET_Core(string name)
    {
        var project = SourceProject.Named(name);

        Assert.DoesNotContain("Web", project.Sdk, StringComparison.Ordinal);
        Assert.DoesNotContain(project.FrameworkReferences, IsAspNetCore);
        Assert.DoesNotContain(project.PackageReferences, IsAspNetCore);
        Assert.DoesNotContain(CompiledAssembly.Named(name).ReferencedAssemblies, IsAspNetCore);
    }

    [Fact]
    public void Wallet_Money_uses_nothing_that_serves_or_calls_HTTP()
    {
        var money = CompiledAssembly.Named("Wallet.Money");

        Assert.Empty(money.UsedTypes
            .Where(used => IsHttp(used.Namespace))
            .Select(used => used.FullName));
        Assert.DoesNotContain(money.ReferencedAssemblies, IsHttp);
    }

    private static bool IsAspNetCore(string name) => IsWithin(name, AspNetCore);

    private static bool IsHttp(string name) => HttpPlaces.Any(place => IsWithin(name, place));

    // "Microsoft.AspNetCore" is within itself and holds "Microsoft.AspNetCore.Http",
    // but not "Microsoft.AspNetCoreExtras".
    private static bool IsWithin(string name, string prefix) =>
        name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal);
}
