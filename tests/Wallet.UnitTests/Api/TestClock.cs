namespace Wallet.UnitTests.Api;

/// <summary>
/// A clock that stands still until a test moves it forward (ADR 0014). It stands in for
/// the system clock as the app's one <see cref="TimeProvider"/>.
/// </summary>
internal sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(by, TimeSpan.Zero);
        _now += by;
    }
}
