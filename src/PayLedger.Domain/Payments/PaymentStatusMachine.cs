namespace PayLedger.Domain.Payments;

/// <summary>What should happen when an event asks a payment to move to a new status.</summary>
public enum TransitionDecision
{
    /// <summary>The target is ahead of the current status. Apply it.</summary>
    Advance,

    /// <summary>The payment is already in the target status (a repeated event). Do nothing.</summary>
    AlreadyApplied,

    /// <summary>The target is behind the current status: a late, out-of-order event. Do nothing.</summary>
    Stale,

    /// <summary>
    /// The target sits on another branch, for example "succeeded" after "failed".
    /// Do nothing, but it is worth a warning: the provider contradicted itself.
    /// </summary>
    Conflict,
}

/// <summary>
/// The monotonic payment state machine.
/// </summary>
/// <remarks>
/// The allowed moves form a directed acyclic graph:
/// <code>
/// Pending ──► Processing ──► Succeeded ──► Refunded
///    │             │
///    └─────────────┴──────► Failed
/// </code>
/// A move is allowed when the target can be reached from the current status, so a payment may
/// skip steps (Pending → Succeeded) when an intermediate event is late or never arrives. Because
/// the graph has no cycles, "reachable" is a strict order: a payment can never move backwards,
/// which is what makes out-of-order webhooks safe to ignore.
/// </remarks>
public static class PaymentStatusMachine
{
    private static readonly Dictionary<PaymentStatus, PaymentStatus[]> Edges = new()
    {
        [PaymentStatus.Pending] = [PaymentStatus.Processing, PaymentStatus.Failed],
        [PaymentStatus.Processing] = [PaymentStatus.Succeeded, PaymentStatus.Failed],
        [PaymentStatus.Succeeded] = [PaymentStatus.Refunded],
        [PaymentStatus.Failed] = [],
        [PaymentStatus.Refunded] = [],
    };

    private static readonly Dictionary<PaymentStatus, HashSet<PaymentStatus>> Reachable =
        Edges.Keys.ToDictionary(status => status, ReachableFrom);

    /// <summary>True when no further move is possible from <paramref name="status"/>.</summary>
    public static bool IsTerminal(PaymentStatus status) => Edges[Known(status)].Length == 0;

    /// <summary>True when <paramref name="to"/> can be reached from <paramref name="from"/> in one or more moves.</summary>
    public static bool CanAdvance(PaymentStatus from, PaymentStatus to) => Reachable[Known(from)].Contains(Known(to));

    /// <summary>Classifies a requested move from <paramref name="current"/> to <paramref name="target"/>.</summary>
    public static TransitionDecision Decide(PaymentStatus current, PaymentStatus target)
    {
        if (Known(current) == Known(target))
        {
            return TransitionDecision.AlreadyApplied;
        }

        if (CanAdvance(current, target))
        {
            return TransitionDecision.Advance;
        }

        return CanAdvance(target, current) ? TransitionDecision.Stale : TransitionDecision.Conflict;
    }

    private static HashSet<PaymentStatus> ReachableFrom(PaymentStatus start)
    {
        var seen = new HashSet<PaymentStatus>();
        var queue = new Queue<PaymentStatus>(Edges[start]);
        while (queue.TryDequeue(out var next))
        {
            if (seen.Add(next))
            {
                foreach (var after in Edges[next])
                {
                    queue.Enqueue(after);
                }
            }
        }

        return seen;
    }

    private static PaymentStatus Known(PaymentStatus status) =>
        Edges.ContainsKey(status)
            ? status
            : throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown payment status.");
}
