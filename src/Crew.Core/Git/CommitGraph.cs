namespace Crew.Core.Git;

/// <summary>Where a line runs in one row of the graph: from a lane at one height to a lane at another.</summary>
public enum GraphY { Top, Middle, Bottom }

public sealed record GraphLine(int FromLane, GraphY FromY, int ToLane, GraphY ToY, int Color);

/// <summary>One commit's row: its dot's lane, the lines through the row, how many lanes the row uses.</summary>
public sealed record GraphRow(LogCommit Commit, int Lane, IReadOnlyList<GraphLine> Lines, int Lanes, int Color);

/// <summary>
/// Lays a commit list (newest first, topological order) out as a graph, row by row, the way git clients draw it:
/// each lane waits for a commit; a commit takes the lane that waits for it (the leftmost when several do: they
/// join it), its first parent carries on in that lane, and each other parent of a merge opens a lane (or joins
/// the one already waiting for it). A lane keeps its colour from top to bottom.
/// </summary>
public static class CommitGraph
{
    public static IReadOnlyList<GraphRow> Lay(IReadOnlyList<LogCommit> commits)
    {
        var lanes = new List<string?>(); // the commit each lane waits for
        var colors = new List<int>();
        var next = 0;
        var rows = new List<GraphRow>();
        foreach (var c in commits)
        {
            var lines = new List<GraphLine>();
            var before = lanes.ToList();
            var lane = before.IndexOf(c.Hash);
            if (lane < 0)
            {
                lane = lanes.IndexOf(null);
                if (lane < 0) { lane = lanes.Count; lanes.Add(null); colors.Add(0); }
                colors[lane] = next++;
            }
            var color = colors[lane];
            // The top half: lanes waiting for this commit join its dot; the others pass by.
            for (var i = 0; i < before.Count; i++)
            {
                if (before[i] is null) continue;
                lines.Add(before[i] == c.Hash ? new(i, GraphY.Top, lane, GraphY.Middle, colors[i]) : new(i, GraphY.Top, i, GraphY.Middle, colors[i]));
            }
            for (var i = 0; i < lanes.Count; i++)
                if (i != lane && lanes[i] == c.Hash) lanes[i] = null;
            lanes[lane] = c.Parents.Count > 0 ? c.Parents[0] : null;
            var opened = new HashSet<int>();
            foreach (var parent in c.Parents.Skip(1))
            {
                var at = lanes.IndexOf(parent);
                if (at < 0)
                {
                    at = lanes.IndexOf(null);
                    if (at < 0) { at = lanes.Count; lanes.Add(null); colors.Add(0); }
                    lanes[at] = parent;
                    colors[at] = next++;
                    opened.Add(at); // a new lane starts at this dot (a lane already there still passes by)
                }
                lines.Add(new(lane, GraphY.Middle, at, GraphY.Bottom, colors[at]));
            }
            // The bottom half: the commit's own lane to its first parent; the lanes passing by carry on.
            for (var i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] is null || opened.Contains(i)) continue;
                if (i == lane) lines.Add(new(lane, GraphY.Middle, lane, GraphY.Bottom, colors[lane]));
                else if (i < before.Count && before[i] is not null && before[i] != c.Hash) lines.Add(new(i, GraphY.Middle, i, GraphY.Bottom, colors[i]));
            }
            while (lanes.Count > 0 && lanes[^1] is null) { lanes.RemoveAt(lanes.Count - 1); colors.RemoveAt(colors.Count - 1); }
            var used = Math.Max(lane + 1, lines.Count == 0 ? 1 : lines.Max(l => Math.Max(l.FromLane, l.ToLane)) + 1);
            rows.Add(new GraphRow(c, lane, lines, used, color));
        }
        return rows;
    }
}
