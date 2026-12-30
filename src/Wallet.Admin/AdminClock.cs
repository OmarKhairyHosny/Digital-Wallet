namespace Wallet.Admin;

/// <summary>
/// The clock the commands run on outside tests: the system clock, read through
/// <see cref="TimeProvider"/>'s own <see cref="TimeProvider.GetUtcNow"/>. <c>Program</c>
/// creates the one instance and passes it to <see cref="AdminCommands"/>, which takes every
/// time from the clock it is given, so a test passes its own (ADR 0014).
/// </summary>
internal sealed class AdminClock : TimeProvider;
