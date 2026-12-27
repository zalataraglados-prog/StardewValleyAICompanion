using System;
using StardewAI.Contracts.State;
using StardewAI.Contracts.Strategy;

namespace StardewAI.Core.Strategy;

// Request-local only: SourceStateHash records the last ledger change, not
// the snapshot against which the repository just reconciled its contents.
public sealed class StrategyCommitmentRead
{
    private readonly string stateHash;
    private readonly int revision;
    public StrategyCommitmentLedger Ledger { get; }

    public StrategyCommitmentRead(SnapshotEnvelope snapshot, Func<SnapshotEnvelope, StrategyCommitmentLedger> get)
    {
        stateHash = snapshot.StateHash;
        Ledger = get(snapshot);
        revision = Ledger.Revision;
    }

    internal bool Matches(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger) =>
        ReferenceEquals(Ledger, ledger) && revision == ledger.Revision && stateHash == snapshot.StateHash;

    // An unaccompanied ledger still needs same-frame evidence. A repository read
    // binds the exact ledger and revision without altering its historical origin.
    internal static bool IsCurrent(SnapshotEnvelope snapshot, StrategyCommitmentLedger ledger, StrategyCommitmentRead? read) =>
        !string.IsNullOrWhiteSpace(ledger.SourceStateHash) && !string.IsNullOrWhiteSpace(snapshot.StateHash) &&
        (read?.Matches(snapshot, ledger) ?? (ledger.SourceStateHash == snapshot.StateHash));
}
