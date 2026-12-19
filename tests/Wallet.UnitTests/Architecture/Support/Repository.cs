namespace Wallet.UnitTests.Architecture.Support;

/// <summary>
/// The repository the tests were built from, found by walking up from the test output
/// folder to the folder that holds the solution file.
/// </summary>
internal static class Repository
{
    public const string SolutionFileName = "DigitalWallet.slnx";

    public static string Root { get; } = FindRoot();

    public static string PathOf(string relativePath) => Path.Combine(Root, relativePath);

    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, SolutionFileName)))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException(
            $"No {SolutionFileName} above {AppContext.BaseDirectory}: the tests must run from inside the repository.");
    }
}
