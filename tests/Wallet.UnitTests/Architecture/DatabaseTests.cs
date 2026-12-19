using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// The migrations and the owner-role SQL in <c>Wallet.Database</c> are never on a running
/// code path (ADR 0013, ADR 0016). Only <c>Wallet.Admin</c>, the console that migrates with
/// the owner role, may reach them.
/// </summary>
public sealed class DatabaseTests
{
    private const string Database = "Wallet.Database";

    public static TheoryData<string> RunningProjects => new(
        SourceProject.All.Keys
            .Where(name => name is not Database and not "Wallet.Admin")
            .Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(RunningProjects))]
    public void A_running_project_does_not_reference_Wallet_Database_directly_or_through_another(string name)
    {
        Assert.DoesNotContain(Database, SourceProject.Named(name).ReachableProjects());
        Assert.DoesNotContain(Database, CompiledAssembly.Named(name).ReferencedAssemblies);
    }
}
