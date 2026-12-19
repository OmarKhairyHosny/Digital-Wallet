using System.Reflection;
using Wallet.Money;
using Wallet.UnitTests.Architecture.Support;

namespace Wallet.UnitTests.Architecture;

/// <summary>
/// An Operator never moves money (G7, ADR 0001), so Operator code has no route to a
/// money-writing operation of <c>Wallet.Money</c> (ADR 0016).
/// </summary>
public sealed class OperatorsTests
{
    [Fact]
    public void Wallet_Operators_uses_only_the_Wallet_Money_types_marked_for_Operators()
    {
        var money = typeof(OperatorsMayUseAttribute).Assembly;

        var unmarked = CompiledAssembly.Named("Wallet.Operators").UsedTypes
            .Where(used => used.Assembly == money.GetName().Name)
            .Where(used => !IsMarkedForOperators(money, used.FullName))
            .Select(used => used.FullName)
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Empty(unmarked);
    }

    // The mark on a type covers the types nested inside it.
    private static bool IsMarkedForOperators(Assembly money, string fullName)
    {
        var outermost = fullName.Split('+')[0];
        var type = money.GetType(outermost, throwOnError: true)!;
        return type.IsDefined(typeof(OperatorsMayUseAttribute), inherit: false);
    }
}
