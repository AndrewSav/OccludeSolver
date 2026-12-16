namespace OccludeSolver.Engine;

// A board under Magician West, plus the suit whose turn it is. The board alone cannot
// tell whose turn it is, and the same cards with a different suit to move are a
// different position.
internal sealed class MagicianWestState(State board, int nextSuit) : State(board)
{
    internal readonly int NextSuit = nextSuit;

    public override bool Equals(State? other) =>
        other is MagicianWestState magician && base.Equals(magician) && magician.NextSuit == NextSuit;

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), NextSuit);
}
