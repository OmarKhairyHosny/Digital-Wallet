using System.Xml.Linq;

namespace Wallet.UnitTests.Architecture.Support;

/// <summary>
/// One project under <c>src/</c>, read from its project file. Reading the file sees a
/// reference even when no code uses it yet, which the compiled assembly would not show.
/// </summary>
internal sealed record SourceProject(
    string Name,
    string Sdk,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> FrameworkReferences,
    IReadOnlyList<string> PackageReferences)
{
    public static IReadOnlyDictionary<string, SourceProject> All { get; } = LoadAll();

    /// <summary>Whether a project or assembly name is one of the wallet's own, <c>Wallet.*</c>.</summary>
    public static bool IsWallet(string name) => name.StartsWith("Wallet.", StringComparison.Ordinal);

    public static SourceProject Named(string name) =>
        All.TryGetValue(name, out var project)
            ? project
            : throw new InvalidOperationException($"There is no project src/{name}/{name}.csproj.");

    /// <summary>The projects this one references, directly or through others.</summary>
    public IReadOnlySet<string> ReachableProjects()
    {
        var reached = new SortedSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>(ProjectReferences);
        while (waiting.TryPop(out var name))
        {
            if (reached.Add(name) && All.TryGetValue(name, out var project))
            {
                foreach (var next in project.ProjectReferences)
                {
                    waiting.Push(next);
                }
            }
        }

        return reached;
    }

    private static Dictionary<string, SourceProject> LoadAll() =>
        Directory.EnumerateFiles(Repository.PathOf("src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Load)
            .ToDictionary(project => project.Name, StringComparer.Ordinal);

    private static SourceProject Load(string path)
    {
        var root = XDocument.Load(path).Root!;

        string[] Includes(string item) =>
            root.Descendants(item).Select(element => (string)element.Attribute("Include")!).ToArray();

        return new SourceProject(
            Path.GetFileNameWithoutExtension(path),
            (string?)root.Attribute("Sdk") ?? "",
            Includes("ProjectReference")
                .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))
                .ToArray(),
            Includes("FrameworkReference"),
            Includes("PackageReference"));
    }
}
