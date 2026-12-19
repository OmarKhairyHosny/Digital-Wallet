using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// The reader behind the architecture tests must walk a whole method body. If it loses
/// its place, the calls after that point are missed and a rule passes that should fail.
/// </summary>
public sealed class CompiledAssemblyTests
{
    // The switch opcode, which takes a count and then that many 4-byte jump targets.
    private const byte Switch = 0x45;

    [Fact]
    public void A_call_after_a_switch_is_still_found()
    {
        // A reader that skips the switch's table 4 bytes short reads the table's last
        // target as an instruction. Case 3 is padded to start 0x45 past the switch, so that
        // misread is itself a switch with a huge count, and the reader misses Math.Max.
        // Check the compiled layout first, so this test cannot quietly stop testing that.
        var il = typeof(SwitchThenCall).GetMethod(nameof(SwitchThenCall.Run))!.GetMethodBody()!.GetILAsByteArray()!;
        var at = Array.IndexOf(il, Switch);
        var count = BitConverter.ToInt32(il, at + 1);
        Assert.Equal(4, count);
        Assert.Equal(Switch, BitConverter.ToInt32(il, at + 1 + (4 * count)));

        var calls = CompiledAssembly.Named("Wallet.UnitTests").Calls
            .Where(call => call.Caller == typeof(SwitchThenCall).FullName + "." + nameof(SwitchThenCall.Run))
            .Select(call => call.Member.Type.FullName + "." + call.Member.Name)
            .ToArray();

        Assert.Contains("System.Math.Max", calls);
    }

    // Four dense cases compile to one IL switch instruction with a table of four targets,
    // and the call to Math.Max comes after it.
    private static class SwitchThenCall
    {
        public static int Run(int choice, int other)
        {
            int result;
            switch (choice)
            {
                case 0:
                    result = 10;
                    break;
                case 1:
                    result = 20;
                    break;
                case 2:
                    // Padding, so case 3 starts at 0x45 past the switch: see the test.
                    result = (other * 1000000) + (other * 1000000) + (other * 1000000) + (other * 1000000)
                        + (other * 1000000) + (other * 1000000) + (other * 100) + other;
                    break;
                case 3:
                    result = 40;
                    break;
                default:
                    result = 0;
                    break;
            }

            return Math.Max(result, other);
        }
    }
}
