using System.Xml.Linq;
using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// The solution holds exactly the projects in the ADR 0016 table, so the build covers all of them.
/// </summary>
public sealed class SolutionTests
{
    [Fact]
    public void The_solution_holds_every_project_named_in_ADR_0016_and_no_other()
    {
        string[] expected =
        [
            "src/FundingSource.Simulator/FundingSource.Simulator.csproj",
            "src/Wallet.Accounts/Wallet.Accounts.csproj",
            "src/Wallet.Admin/Wallet.Admin.csproj",
            "src/Wallet.Api/Wallet.Api.csproj",
            "src/Wallet.Database/Wallet.Database.csproj",
            "src/Wallet.FundingSource/Wallet.FundingSource.csproj",
            "src/Wallet.Money/Wallet.Money.csproj",
            "src/Wallet.Operators/Wallet.Operators.csproj",
            "tests/Wallet.DatabaseTests/Wallet.DatabaseTests.csproj",
            "tests/Wallet.UnitTests/Wallet.UnitTests.csproj",
        ];

        var listed = XDocument.Load(Repository.PathOf(Repository.SolutionFileName))
            .Descendants("Project")
            .Select(project => (string)project.Attribute("Path")!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, listed);
        Assert.All(listed, path => Assert.True(File.Exists(Repository.PathOf(path)), $"{path} does not exist."));
    }
}
