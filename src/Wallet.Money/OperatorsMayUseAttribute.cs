namespace Wallet.Money;

/// <summary>
/// Marks a type of <c>Wallet.Money</c> that <c>Wallet.Operators</c> may use: the read and
/// Freeze operations and what they take and return (ADR 0016, G7). <c>Wallet.Operators</c>
/// may use no other type of <c>Wallet.Money</c>, so a money-writing operation stays out of
/// its reach. An architecture test fails the build if it uses an unmarked one.
/// The mark covers the types nested inside the marked one.
/// </summary>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum,
    Inherited = false)]
public sealed class OperatorsMayUseAttribute : Attribute;
