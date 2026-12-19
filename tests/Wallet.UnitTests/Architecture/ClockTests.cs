using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// All time comes from one clock in the app, the registered <see cref="TimeProvider"/>,
/// so tests can move it (ADR 0014). No code reads the system time directly.
/// </summary>
public sealed class ClockTests
{
    // The one place that may name the system clock: it registers it as the app's clock.
    private const string Host = "Wallet.Api";

    // Each read of the system time, as the compiled code names it.
    private static readonly string[] SystemTimeReads =
    [
        "System.DateTime.get_Now",
        "System.DateTime.get_UtcNow",
        "System.DateTime.get_Today",
        "System.DateTimeOffset.get_Now",
        "System.DateTimeOffset.get_UtcNow",
    ];

    private const string SystemClock = "System.TimeProvider.get_System";

    public static TheoryData<string> Projects => new(SourceProject.All.Keys.Order(StringComparer.Ordinal));

    public static TheoryData<string> ProjectsOtherThanTheHost => new(
        SourceProject.All.Keys
            .Where(name => name != Host)
            .Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Projects))]
    public void A_project_never_reads_the_system_time_directly(string name)
    {
        // Listed, so a failure names every read at once.
        var reads = UsedMembers(name).Intersect(SystemTimeReads).ToArray();

        Assert.Empty(reads);
    }

    [Theory]
    [MemberData(nameof(ProjectsOtherThanTheHost))]
    public void Only_the_host_names_the_system_clock(string name)
    {
        Assert.DoesNotContain(SystemClock, UsedMembers(name));
    }

    private static IEnumerable<string> UsedMembers(string name) =>
        CompiledAssembly.Named(name).UsedMembers
            .Select(member => member.Type.FullName + "." + member.Name)
            .Distinct()
            .Order(StringComparer.Ordinal);
}
