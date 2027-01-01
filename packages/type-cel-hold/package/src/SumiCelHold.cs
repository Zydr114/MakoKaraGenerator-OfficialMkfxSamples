using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 二拍原画  ·  Held Cels
public sealed record Settings(
    double Poses,
    double Slant,
    double Drop,
    double EnterMs,
    double ExitMs) : PreparedEffect;

public sealed class SumiCelHold : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new Settings(
            p.GetNumber("poses"),
            p.GetNumber("slant"),
            p.GetNumber("drop"),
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
            int row = 0;
            while (row < run.Length && run[row].BindingId != load.Line.BindingId) ++row;
            for (int i = 0; i < letters.Length; i++)
            {
                var f = letters[i];
                if (!f.BaseGeometry.CanTransformIndependently) continue;
                var box = f.BaseGeometry.AdvanceBounds;
                double h = Math.Max(1.0, box.Height);
                var c = box.Center;
                // 首音没有预备时间时，提前给出可读的字面。
                double head = 0.0;

                int guess = row + i;
                bool aligned = guess < run.Length && run[guess].WithRuby == f.WithRuby;
                for (int j = aligned ? guess : 0; j < run.Length; ++j)
                {
                    if (run[j].WithRuby != f.WithRuby) continue;
                    if (!closing && run[j].Performance.TimeRange is { } r)
                        head = 0.68 * (1.0 - S((r.StartUs - start) / (d.EnterMs * 1000.0)));
                    break;
                }
                double group = i / 3;
                double delay = .19 * group / Math.Max(1.0, (letters.Length - 1) / 3);
                double v = Sat((u - delay) / (1.0 - delay));
                v += head * (1.0 - v);
                double n = Math.Round(d.Poses);
                double tick = Math.Min(n - 1.0, Math.Floor(v * n + .12));
                double q = 1.0 - tick / (n - 1.0);
                double sign = i % 3 == 1 ? -.58 : (i % 3 == 2 ? .33 : 1.0);
                double tilt = (closing ? -1 : 1) * d.Slant * Math.PI / 180.0 * q * q * sign;
                double ca = Math.Cos(tilt), sa = Math.Sin(tilt);
                double dy = h * d.Drop * q * q * (.68 + .16 * (i % 3)) * (closing ? 1 : -1);
                output.AppendTransform(f.WithRuby, new Affine2(ca, sa, -sa, ca,
                    c.X - ca * c.X + sa * c.Y, c.Y - sa * c.X - ca * c.Y + dy));
                output.MultiplyOpacity(f.WithRuby, S(v * 1.82) * (closing ? S(u) : 1.0));
            }
        }
    }
}
