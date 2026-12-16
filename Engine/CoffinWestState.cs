namespace OccludeSolver.Engine;

// A board under Coffin West, plus the target each suit has locked so far: the rank of
// its first card to enter Purgatory, or -1. The board cannot show this, because a
// locked card can leave Purgatory and later cards of its suit can enter it.
internal sealed class CoffinWestState(State board, int[] targets) : State(board)
{
    // Never changed after construction: a new lock makes a new array.
    internal readonly int[] Targets = targets;

    public override bool Equals(State? other) =>
        other is CoffinWestState coffin && base.Equals(coffin) && coffin.Targets.AsSpan().SequenceEqual(Targets);

    public override int GetHashCode() =>
        HashCode.Combine(base.GetHashCode(), Targets[0], Targets[1], Targets[2], Targets[3]);
}
