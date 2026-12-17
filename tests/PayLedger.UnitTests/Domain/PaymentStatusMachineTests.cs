using PayLedger.Domain.Payments;
using static PayLedger.Domain.Payments.PaymentStatus;
using static PayLedger.Domain.Payments.TransitionDecision;

namespace PayLedger.UnitTests.Domain;

public sealed class PaymentStatusMachineTests
{
    [Theory]
    // Forward moves, including skips over a missed intermediate event.
    [InlineData(Pending, Processing, Advance)]
    [InlineData(Pending, Succeeded, Advance)]
    [InlineData(Pending, Failed, Advance)]
    [InlineData(Pending, Refunded, Advance)]
    [InlineData(Processing, Succeeded, Advance)]
    [InlineData(Processing, Failed, Advance)]
    [InlineData(Processing, Refunded, Advance)]
    [InlineData(Succeeded, Refunded, Advance)]
    // Repeats.
    [InlineData(Pending, Pending, AlreadyApplied)]
    [InlineData(Processing, Processing, AlreadyApplied)]
    [InlineData(Succeeded, Succeeded, AlreadyApplied)]
    [InlineData(Failed, Failed, AlreadyApplied)]
    [InlineData(Refunded, Refunded, AlreadyApplied)]
    // Late events: never backwards.
    [InlineData(Processing, Pending, Stale)]
    [InlineData(Succeeded, Processing, Stale)]
    [InlineData(Succeeded, Pending, Stale)]
    [InlineData(Refunded, Succeeded, Stale)]
    [InlineData(Refunded, Processing, Stale)]
    [InlineData(Refunded, Pending, Stale)]
    [InlineData(Failed, Processing, Stale)]
    [InlineData(Failed, Pending, Stale)]
    // Different branches.
    [InlineData(Failed, Succeeded, Conflict)]
    [InlineData(Failed, Refunded, Conflict)]
    [InlineData(Succeeded, Failed, Conflict)]
    [InlineData(Refunded, Failed, Conflict)]
    public void Decide_classifies_every_move(PaymentStatus current, PaymentStatus target, TransitionDecision expected) =>
        Assert.Equal(expected, PaymentStatusMachine.Decide(current, target));

    [Fact]
    public void The_table_above_covers_all_25_pairs()
    {
        var covered = typeof(PaymentStatusMachineTests)
            .GetMethod(nameof(Decide_classifies_every_move))!
            .GetCustomAttributes(typeof(InlineDataAttribute), inherit: false)
            .Cast<InlineDataAttribute>()
            .Select(a => a.GetData(null!).Single())
            .Select(row => ((PaymentStatus)row[0], (PaymentStatus)row[1]))
            .ToHashSet();

        var all = Enum.GetValues<PaymentStatus>();
        Assert.Equal(all.Length * all.Length, covered.Count);
    }

    [Fact]
    public void No_status_can_reach_itself_so_the_order_is_strict()
    {
        foreach (var status in Enum.GetValues<PaymentStatus>())
        {
            Assert.False(PaymentStatusMachine.CanAdvance(status, status));
        }
    }

    [Fact]
    public void For_any_two_statuses_at_most_one_direction_is_forward()
    {
        var all = Enum.GetValues<PaymentStatus>();
        foreach (var a in all)
        {
            foreach (var b in all)
            {
                Assert.False(PaymentStatusMachine.CanAdvance(a, b) && PaymentStatusMachine.CanAdvance(b, a), $"{a} <-> {b}");
            }
        }
    }

    [Theory]
    [InlineData(Failed, true)]
    [InlineData(Refunded, true)]
    [InlineData(Succeeded, false)]
    [InlineData(Pending, false)]
    public void Terminal_statuses_have_no_way_out(PaymentStatus status, bool terminal) =>
        Assert.Equal(terminal, PaymentStatusMachine.IsTerminal(status));

    [Fact]
    public void An_undefined_status_is_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PaymentStatusMachine.Decide(Pending, (PaymentStatus)42));
}
