using Wallet.Admin;
using Wallet.UnitTests.Api;

namespace Wallet.UnitTests.Admin;

/// <summary>
/// A command that is not understood exits 2 and prints the usage text, before it touches
/// any setting or the database.
/// </summary>
public sealed class AdminCommandsTests
{
    private static readonly TestClock Clock = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));

    public static TheoryData<string[]> NotUnderstood => new()
    {
        Array.Empty<string>(),
        new[] { "create-operator" },
        new[] { "create-operator", "operator_one", "extra" },
        new[] { "remove-operator" },
        new[] { "remove-operator", "operator_one", "extra" },
        new[] { "migrate", "extra" },
        new[] { "unknown" },
    };

    [Theory]
    [MemberData(nameof(NotUnderstood))]
    public async Task A_missing_name_or_an_extra_argument_exits_2_and_prints_the_usage_text(string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var settingsRead = new List<string>();

        var exitCode = await AdminCommands.RunAsync(
            args,
            name =>
            {
                settingsRead.Add(name);
                return null;
            },
            Clock,
            output,
            error,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, exitCode);
        Assert.Contains("Usage: Wallet.Admin <command>", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("create-operator <name>", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("remove-operator <name>", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());
        Assert.Empty(settingsRead);
    }

    [Theory]
    [InlineData("create-operator")]
    [InlineData("remove-operator")]
    public async Task Without_the_owner_connection_string_a_command_exits_1(string command)
    {
        var error = new StringWriter();

        var exitCode = await AdminCommands.RunAsync(
            [command, "operator_one"], _ => null, Clock, TextWriter.Null, error, TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.Contains("WALLET_DB_OWNER_CONNECTION_STRING", error.ToString(), StringComparison.Ordinal);
    }
}
