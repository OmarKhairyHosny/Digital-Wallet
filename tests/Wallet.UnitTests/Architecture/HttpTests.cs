using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// Only the HTTP host, <c>Wallet.Api</c>, knows about HTTP; <c>Wallet.Money</c> knows
/// nothing of it at all (ADR 0016).
/// </summary>
public sealed class HttpTests
{
    private const string AspNetCore = "Microsoft.AspNetCore";

    // Where .NET keeps HTTP, both serving it and calling it.
    private static readonly string[] HttpAssemblies =
        [AspNetCore, "System.Net.Http", "System.Net.HttpListener", "Microsoft.Extensions.Http"];

    private static readonly string[] HttpNamespaces = [AspNetCore, "System.Net.Http", "Microsoft.Extensions.Http"];

    public static TheoryData<string> WalletProjectsOtherThanTheApi => new(
        SourceProject.All.Keys
            .Where(name => name.StartsWith("Wallet.", StringComparison.Ordinal) && name != "Wallet.Api")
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

        Assert.DoesNotContain(money.ReferencedAssemblies, name => HttpAssemblies.Any(http => IsWithin(name, http)));
        Assert.Empty(money.UsedTypes
            .Where(used => HttpNamespaces.Any(http => IsWithin(used.Namespace, http)))
            .Select(used => used.FullName));
    }

    private static bool IsAspNetCore(string name) => IsWithin(name, AspNetCore);

    // "Microsoft.AspNetCore" is within itself and holds "Microsoft.AspNetCore.Http",
    // but not "Microsoft.AspNetCoreExtras".
    private static bool IsWithin(string name, string prefix) =>
        name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal);
}
