using Wallet.Accounts;

namespace Wallet.UnitTests.Accounts;

/// <summary>The session limits decided in ADR 0010 and "Decisions for M2" on #1.</summary>
public sealed class SessionLimitsTests
{
    [Fact]
    public void A_Holder_session_ends_after_30_minutes_without_use_or_12_hours_in_total()
    {
        var limits = SessionLimits.For(AccountKind.Holder, enrolOnly: false);

        Assert.Equal(TimeSpan.FromMinutes(30), limits.WithoutUse);
        Assert.Equal(TimeSpan.FromHours(12), limits.Total);
    }

    [Fact]
    public void An_Operator_session_ends_after_15_minutes_without_use_or_8_hours_in_total()
    {
        var limits = SessionLimits.For(AccountKind.Operator, enrolOnly: false);

        Assert.Equal(TimeSpan.FromMinutes(15), limits.WithoutUse);
        Assert.Equal(TimeSpan.FromHours(8), limits.Total);
    }

    [Theory]
    [InlineData(AccountKind.Holder)]
    [InlineData(AccountKind.Operator)]
    public void An_enrol_only_session_ends_15_minutes_after_it_started_used_or_not(AccountKind kind)
    {
        var limits = SessionLimits.For(kind, enrolOnly: true);

        Assert.Equal(TimeSpan.FromMinutes(15), limits.Total);
        Assert.True(limits.WithoutUse >= limits.Total);
    }
}
