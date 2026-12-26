namespace Edamichi.Views;

/// <summary>取り込みのプレビューの動き: フレームの間の補間 (画面に依存しない部分)。</summary>
public static class PreviewMotion
{
    public static double Ease(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>2 枚のフレームを補間する。片方にしかない行・バッジ・線はフェードイン / アウト。</summary>
    public static PFrame Mix(PFrame a, PFrame b, double t)
    {
        var f = new PFrame { Head = t < .5 ? a.Head : b.Head, Danger = Lerp(a.Danger, b.Danger, t), Caption = b.Caption };
        foreach (var id in a.Nodes.Select(n => n.Id).Concat(b.Nodes.Select(n => n.Id)).Distinct())
        {
            var p = a.Find(id);
            var q = b.Find(id);
            if (p != null && q == null) { var n = p.Clone(); n.O = Lerp(p.O, 0, t); f.Nodes.Add(n); continue; }
            if (q != null && p == null) { var n = q.Clone(); n.O = Lerp(0, q.O, t); f.Nodes.Add(n); continue; }
            var m = q!.Clone();
            m.R = Lerp(p!.R, q.R, t);
            m.L = Lerp(p.L, q.L, t);
            m.Lift = Lerp(p.Lift, q.Lift, t);
            m.Glow = Lerp(p.Glow, q.Glow, t);
            m.O = Lerp(p.O, q.O, t);
            m.Sha = t < .5 ? p.Sha : q.Sha;
            m.ShaHi = t < .5 ? p.ShaHi : q.ShaHi;
            m.Color = t < .5 ? p.Color : q.Color;
            m.Badges = new List<PBadge>();
            foreach (var text in p.Badges.Select(x => x.Text).Concat(q.Badges.Select(x => x.Text)).Distinct())
            {
                var x = p.Badges.FirstOrDefault(z => z.Text == text);
                var y = q.Badges.FirstOrDefault(z => z.Text == text);
                if (x != null && y == null) { var c = x.Clone(); c.O = Lerp(x.O, 0, t); m.Badges.Add(c); }
                else if (y != null && x == null) { var c = y.Clone(); c.O = Lerp(0, y.O, t); m.Badges.Add(c); }
                else { var c = y!.Clone(); c.O = Lerp(x!.O, y.O, t); m.Badges.Add(c); }
            }
            f.Nodes.Add(m);
        }
        foreach (var key in a.Edges.Select(e => (e.From, e.To)).Concat(b.Edges.Select(e => (e.From, e.To))).Distinct())
        {
            var ea = a.Edges.FirstOrDefault(e => e.From == key.From && e.To == key.To);
            var eb = b.Edges.FirstOrDefault(e => e.From == key.From && e.To == key.To);
            double oa = ea.From != null ? ea.O : 0, ob = eb.From != null ? eb.O : 0;
            f.Edges.Add((key.From, key.To, Lerp(oa, ob, t)));
        }
        return f;
    }

    /// <summary>最初から ms ミリ秒の時点の状態と、説明を出すフレームの番号。最後まで進んだら Done。</summary>
    public static (PFrame Frame, int Caption, bool Done) At(IReadOnlyList<PFrame> frames, double ms)
    {
        double t0 = 0;
        for (int i = 0; i + 1 < frames.Count; i++)
        {
            var (a, b) = (frames[i], frames[i + 1]);
            if (ms < t0 + a.Hold) return (a, i, false);
            if (ms < t0 + a.Hold + b.Dur) return (Mix(a, b, Ease((ms - t0 - a.Hold) / Math.Max(1, b.Dur))), i + 1, false);
            t0 += a.Hold + b.Dur;
        }
        return (frames[^1], frames.Count - 1, true);
    }
}
