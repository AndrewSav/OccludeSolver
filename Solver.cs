
using System.Diagnostics;

namespace OccludeSolver;

internal static class Solver
{

    public static List<State> Solve(State s, bool story, int[]? target = null, TimeSpan? timeout = null)
    {
        bool IsGoal(State x) => x.IsFinalState(target);
        IEnumerable<State> GetNeighbors(State x) => x.GetNextStates(story, target);
        double Cost(State state, State state1) => 1;
        double Heuristic(State x) => x.CardsLeft * 2;
        FindPath(s, IsGoal, GetNeighbors, Cost, Heuristic, timeout, out List<State> path, out State? _);
        return path;
    }
    
    /// <summary>
    /// A* where the goal is defined by a predicate instead of a single node.
    /// Courtesy of ChatGPT
    /// </summary>
    /// <typeparam name="T">Node type (usable as a dictionary key; override Equals/GetHashCode if custom).</typeparam>
    /// <param name="start">Start node.</param>
    /// <param name="isGoal">Predicate that returns true when a node is a goal.</param>
    /// <param name="getNeighbors">Function returning neighbors of a node.</param>
    /// <param name="cost">Cost of moving from a node to a neighbor.</param>
    /// <param name="heuristic">Estimated cost from node to *some* goal (admissible/consistent if optimality matters). If unsure, use 0 to get Dijkstra.</param>
    /// <param name="timeout">Stop searching after given timeout elapsed.</param>
    /// <param name="path">Output path from start to the found goal (inclusive). Empty if no path.</param>
    /// <param name="goalFound">The concrete goal node that satisfied <paramref name="isGoal"/> (default if none found).</param>
    /// <param name="comparer">Optional equality comparer for T.</param>
    /// <returns>Total cost of the found path, or +infinity if no path.</returns>
    public static double FindPath<T>(
        T start,
        Func<T, bool> isGoal,
        Func<T, IEnumerable<T>> getNeighbors,
        Func<T, T, double> cost,
        Func<T, double> heuristic,
        TimeSpan? timeout,
        out List<T> path,
        out T? goalFound,
        IEqualityComparer<T>? comparer = null) where T : notnull
    {
        Stopwatch sw = Stopwatch.StartNew();
        comparer ??= EqualityComparer<T>.Default;

        var open = new PriorityQueue<T, double>();
        var cameFrom = new Dictionary<T, T>(comparer);
        var gScore = new Dictionary<T, double>(comparer) { [start] = 0.0 };
        var fScore = new Dictionary<T, double>(comparer) { [start] = heuristic(start) };
        var inOpen = new HashSet<T>(comparer);

        open.Enqueue(start, fScore[start]);
        inOpen.Add(start);

        while (open.Count > 0)
        {
            if (timeout != null && sw.Elapsed > timeout)
            {
                path = [];
                goalFound = default;
                return double.PositiveInfinity;
            }
            var current = open.Dequeue();
            inOpen.Remove(current);

            if (isGoal(current))
            {
                goalFound = current;
                path = ReconstructPath(cameFrom, current);
                return gScore[current];
            }

            foreach (var neighbor in getNeighbors(current))
            {
                var tentative = gScore[current] + cost(current, neighbor);

                if (!gScore.TryGetValue(neighbor, out var best) || tentative < best)
                {
                    cameFrom[neighbor] = current;
                    gScore[neighbor] = tentative;
                    var f = tentative + heuristic(neighbor);
                    fScore[neighbor] = f;

                    // PriorityQueue has no decrease-key; re-enqueue works.
                    if (!inOpen.Contains(neighbor))
                    {
                        open.Enqueue(neighbor, f);
                        inOpen.Add(neighbor);
                    }
                    else
                    {
                        open.Enqueue(neighbor, f);
                    }
                }
            }
        }

        path = [];
        goalFound = default!;
        return double.PositiveInfinity;
    }

    private static List<T> ReconstructPath<T>(Dictionary<T, T> cameFrom, T current) where T : notnull
    {
        var path = new List<T> { current };
        while (cameFrom.TryGetValue(current, out var prev))
        {
            current = prev;
            path.Add(current);
        }
        path.Reverse();
        return path;
    }
}
