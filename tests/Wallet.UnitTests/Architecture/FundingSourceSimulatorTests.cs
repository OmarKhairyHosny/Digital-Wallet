using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// The simulator stands for the outside world, so it knows nothing of the wallet (ADR 0009, ADR 0016).
/// </summary>
public sealed class FundingSourceSimulatorTests
{
    private const string Simulator = "FundingSource.Simulator";

    [Fact]
    public void The_simulator_project_references_no_Wallet_project_directly_or_through_another()
    {
        Assert.DoesNotContain(SourceProject.Named(Simulator).ReachableProjects(), SourceProject.IsWallet);
    }

    [Fact]
    public void The_compiled_simulator_uses_no_Wallet_assembly()
    {
        Assert.DoesNotContain(CompiledAssembly.Named(Simulator).ReferencedAssemblies, SourceProject.IsWallet);
    }
}
