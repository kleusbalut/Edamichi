using Edamichi.Git;

namespace Edamichi.Graph;

/// <summary>1本の線分。上半分 (行の上端→中央) または下半分 (中央→下端)。</summary>
public readonly record struct GraphLine(int FromLane, int ToLane, bool TopHalf, int Color);

public sealed class GraphRow
{
    public int NodeLane { get; init; }
    public int NodeColor { get; init; }
    public bool IsMerge { get; init; }
    public bool IsHead { get; init; }
    public GraphLine[] Lines { get; init; } = Array.Empty<GraphLine>();
    public int LaneCount { get; init; }
}

/// <summary>コミット列 (新しい順) からレーンを割り当てる。</summary>
public static class GraphBuilder
{
    public const int PaletteSize = 8;

    public static int Build(IReadOnlyList<CommitInfo> commits)
    {
        var lanes = new List<string?>();
        var colors = new List<int>();
        int nextColor = 0;
        int maxLanes = 1;
        var lines = new List<GraphLine>(16);

        foreach (var c in commits)
        {
            lines.Clear();

            int node = lanes.IndexOf(c.Sha);
            bool hasIncoming = node >= 0;
            if (node < 0)
            {
                node = Allocate(lanes, colors, -1);
                lanes[node] = c.Sha;
                colors[node] = nextColor++ % PaletteSize;
            }
            int widthBefore = lanes.Count;

            // 上半分: このコミットを待っていたレーンはノードへ合流
            for (int i = 0; i < lanes.Count; i++)
            {
                var l = lanes[i];
                if (l == null) continue;
                if (l == c.Sha)
                {
                    if (i == node && !hasIncoming) continue;
                    lines.Add(new GraphLine(i, node, true, colors[i]));
                    if (i != node) lanes[i] = null;
                }
                else
                {
                    lines.Add(new GraphLine(i, i, true, colors[i]));
                }
            }

            int nodeColor = colors[node];
            var newLanes = new HashSet<int>();

            // 親の割り当て
            if (c.Parents.Length == 0)
            {
                lanes[node] = null;
            }
            else
            {
                lanes[node] = c.Parents[0];
                for (int p = 1; p < c.Parents.Length; p++)
                {
                    var parent = c.Parents[p];
                    int idx = lanes.IndexOf(parent);
                    if (idx < 0)
                    {
                        idx = Allocate(lanes, colors, node);
                        lanes[idx] = parent;
                        colors[idx] = nextColor++ % PaletteSize;
                        newLanes.Add(idx);
                    }
                    lines.Add(new GraphLine(node, idx, false, colors[idx]));
                }
            }

            // 下半分: 継続するレーン
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i] == null || newLanes.Contains(i)) continue;
                lines.Add(new GraphLine(i, i, false, colors[i]));
            }

            int width = Math.Max(widthBefore, lanes.Count);
            while (lanes.Count > 0 && lanes[^1] == null)
            {
                lanes.RemoveAt(lanes.Count - 1);
                colors.RemoveAt(colors.Count - 1);
            }

            c.Graph = new GraphRow
            {
                NodeLane = node,
                NodeColor = nodeColor,
                IsMerge = c.Parents.Length > 1,
                IsHead = c.IsHead,
                Lines = lines.ToArray(),
                LaneCount = width,
            };
            maxLanes = Math.Max(maxLanes, width);
        }
        return maxLanes;
    }

    private static int Allocate(List<string?> lanes, List<int> colors, int exclude)
    {
        for (int i = 0; i < lanes.Count; i++)
            if (lanes[i] == null && i != exclude) return i;
        lanes.Add(null);
        colors.Add(0);
        return lanes.Count - 1;
    }
}
