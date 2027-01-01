using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 句读短章  ·  Caesura
public sealed record Settings(
    double Gap,
    double Length,
    double Angle,
    double EnterMs,
    double ExitMs) : PreparedEffect;

public sealed class SumiCaesura : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new Settings(
            p.GetNumber("gap"),
            p.GetNumber("length"),
            p.GetNumber("angle"),
            p.GetNumber("enterMs"),
            p.GetNumber("exitMs"));
    }

    private static double Sat(double u) => Math.Clamp(u, 0.0, 1.0);
    private static double S(double u)
    {
        u = Sat(u);
        return u * u * (3.0 - 2.0 * u);
    }

    public void Evaluate(in TextFrame frame, Settings d, TextOutput output)
    {
        foreach (var load in frame.LineLoads)
        {
            bool closing = load.Phase == TextLinePhase.ExitReplica;
            long start = load.RevealTimeUs;
            long now = frame.TimeUs;
            double u;

            if (closing)
            {
                // 已结束的副本必须持续隐藏，即使有其他效果延长了寿命。
                long age = load.HideTimeUs is { } end ? now - end : (long)(load.ExitProgress * load.ExitDurationUs);
                u = d.ExitMs <= 0 ? 0 : 1.0 - Sat(age / (d.ExitMs * 1000.0));
                // 同槽换句要让位；上下双行共享容器时再比较两行的世界坐标。
                if (u > 0 && frame.Text.Get(load.Target) is { } prior)
                {
                    var a = prior.MapPoint(prior.AdvanceBounds.Center);
                    foreach (var next in frame.LineLoads)
                    {
                        if (next.Phase == TextLinePhase.ExitReplica || next.Line.ParentId != load.Line.ParentId) continue;
                        if (frame.Text.Get(next.Target) is not { } fresh) continue;
                        var b = fresh.MapPoint(fresh.AdvanceBounds.Center);
                        var baseY = prior.MapPoint(new Point2(prior.AdvanceBounds.Center.X, prior.AdvanceBounds.Bottom));
                        if (Math.Abs(a.Y - b.Y) <= 1.6 * Math.Abs(baseY.Y - a.Y) + 1.0)
                            u *= 1.0 - S((now - next.RevealTimeUs) / 95000.0);
                    }
                }
                if (u <= 0.0001)
                {
                    output.MultiplyOpacity(load.Target, 0.0);
                    continue;
                }
            }
            else
            {
                long elapsed = now - start;
                if (elapsed >= d.EnterMs * 1000.0) continue;
                long? hide = load.HideTimeUs ?? frame.Indexes.Presentations.Get(load.Line.BindingId)?.HideTimeUs;
                double span = d.EnterMs * 1000.0;
                if (hide is { } until) span = Math.Min(span, Math.Max(1.0, 0.56 * (until - start)));
                u = Sat(elapsed / span);
                if (u >= 1.0) continue;
            }

            var letters = frame.Text.GetFamilies(load.Target);
            if (letters.Length == 0) continue;
            // 遇到跨词连字时，整句一并淡入淡出，避免留下孤立笔画。
            bool joined = false;
            for (int k = 0; k < letters.Length; ++k)
                if (!letters[k].BaseGeometry.CanTransformIndependently && letters[k].BaseGeometry.InkBounds != null) joined = true;
            if (joined)
            {
                output.MultiplyOpacity(load.Target, closing ? S(u) : S(.42 + .82 * u));
                continue;
            }
            var run = frame.Presentations.TokensInBinding;
            int begin = 0;
            while (begin < run.Length && run[begin].BindingId != load.Line.BindingId) begin++;
            int sections = 1;
            for (int i = 1; i < letters.Length; ++i)
                if (Break(letters, run, begin, i, d)) sections++;
            int section = 0;
            for (int i = 0; i < letters.Length; ++i)
            {
                if (i > 0 && Break(letters, run, begin, i, d)) section++;
                var f = letters[i];
                if (!f.BaseGeometry.CanTransformIndependently) continue;
                var box = f.BaseGeometry.AdvanceBounds;
                double delay = .32 * (closing ? sections - section - 1 : section) / Math.Max(1, sections - 1);
                double v = Sat((u - delay) / .68);
                if (!closing && begin+i < run.Length && run[begin+i].WithRuby == f.WithRuby && run[begin+i].Performance.TimeRange is { } r)
                    v += .74 * (1.0 - v) * (1.0 - S((r.StartUs - start) / (d.EnterMs * 1000.0)));
                double skew = d.Angle * (section % 2 == 0 ? -1 : 1) * (1.0 - S(v));
                // 中线支点可减少两侧伸出字框的部分。
                output.MultiplyOpacity(f.WithRuby, S(v * 1.42) * (closing ? S(u * 1.06) : 1.0));
                output.AppendTransform(f.WithRuby, new Affine2(1, 0, skew, 1, -box.Center.Y * skew, 0));
            }
        }
    }
    private static bool Break(ImmutableArray<TokenGeometrySample> letters, ImmutableArray<FrameToken> run,
                              int begin, int i, Settings d)
    {
        if (begin + i < run.Length && run[begin+i].WithRuby == letters[i].WithRuby)
        {
            var prev = run[begin+i-1];
            var next = run[begin+i];
            if (prev.Performance.TimeRange is { } a && next.Performance.TimeRange is { } b
                && b.StartUs - a.EndUs >= d.Gap * 1000.0) return true;
            string word = prev.SourceText;
            if (word.Length > 0 && " ，。、」・！：？；!?,.　".Contains(word[word.Length - 1])) return true;
        }
        if (i >= letters.Length - 1) return false;
        var box = letters[i].BaseGeometry.AdvanceBounds;
        double x = box.Left - letters[0].BaseGeometry.AdvanceBounds.Left;
        double size = Math.Max(1, letters[0].BaseGeometry.AdvanceBounds.Height * d.Length);
        var last = letters[i-1].BaseGeometry.AdvanceBounds;
        return Math.Floor(x / size) > Math.Floor((last.Left - letters[0].BaseGeometry.AdvanceBounds.Left) / size);
    }
}
