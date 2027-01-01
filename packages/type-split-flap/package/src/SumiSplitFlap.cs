using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 候车翻牌  ·  Split Flap
public sealed record Settings(
    double Lag,
    double Offset,
    double Pad,
    double EnterMs,
    double ExitMs) : PreparedEffect;

public sealed class SumiSplitFlap : IPureKaraokeEffect<Settings>, IPureVisualEffect<Settings>
{
    public Settings Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new Settings(
            p.GetNumber("lag"),
            p.GetNumber("offset"),
            p.GetNumber("pad"),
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
            if (frame.Text.Get(load.Target) is not { DrawUnits.IsEmpty: false }) continue;
            // 仅请求过渡中的可绘制字行；无来源索引的临时字幕降级为原位显隐。
            if (frame.Indexes.Presentations.Get(load.Line.BindingId) is null)
            {
                output.MultiplyOpacity(load.Target, closing ? S(u) : S(.44 + .74 * u));
                continue;
            }
            if (closing) output.MultiplyOpacity(load.Target, S(u * 1.15));
            output.RequestReplacement(load.Target);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, Settings d, VisualOutput output)
    {
        foreach (var target in frame.Replacements.GrantedTargets)
        {
            var surface = frame.TextSurfaces.Get(target, TextSurfaceParts.All);
            var r = surface.Bounds;
            if (r.Width <= .02 || r.Height <= .02)
            {
                output.ReplaceWithMesh(target, Mesh.Grid(new Rect2(0, 0, 1, 1), 1, 1), surface);
                continue;
            }
            double border = d.Pad;
            var padded = new Rect2(r.Left - border, r.Top - border, r.Right + border, r.Bottom + border);
            if (target is not TextTarget.Line grant || frame.Indexes.Presentations.Get(grant.Value.BindingId) is not { } app)
            {
                // 部分授权时仅提交获权的原样单元，避免整行被双重变形。
                output.ReplaceWithMesh(target, Mesh.FragmentsPadded(r, padded, 1, 1, [Affine2.Identity]), surface);
                continue;
            }

            long end = app.HideTimeUs ?? long.MaxValue;
            bool closing = frame.TimeUs >= end;
            double span = closing ? d.ExitMs * 1000.0 : Math.Min(d.EnterMs * 1000.0, .56 * (end - app.RevealTimeUs));
            double v = closing ? 1.0 - Sat((frame.TimeUs - end) / Math.Max(1.0, span))
                               : Sat((frame.TimeUs - app.RevealTimeUs) / Math.Max(1.0, span));
            if (!closing)
            {
                double initial = 0;
                var run = frame.FinalGeometry.Presentations.TokensInBinding;
                for (int j = 0; j < run.Length; ++j)
                    if (run[j].BindingId == grant.Value.BindingId && run[j].Performance.TimeRange is { } period)
                        initial = Math.Max(initial, .47 * (1.0 - S((period.StartUs - app.RevealTimeUs) / Math.Max(1.0, span))));
                v += initial * (1.0 - v);
            }
            var moves = ImmutableArray.CreateBuilder<Affine2>(2);
            var opacities = ImmutableArray.CreateBuilder<double>(2);
            for (int j = 0; j < 2; ++j)
            {
                double delay = (closing ? 1 - j : j) * d.Lag;
                double q = Sat((v - delay) / (1.0 - d.Lag));
                // 保留另一半的暗面，避免早期只有注音和细碎横画。
                double sy = .18 + .82 * Math.Sin((.48 * q + .52 * S(q)) * Math.PI * .5);
                double slope = d.Offset * (1.0 - sy) * (j == 0 ? -1.0 : 1.0);
                moves.Add(new Affine2(1, 0, slope, sy, -slope * r.Center.Y, (1.0 - sy) * r.Center.Y));
                opacities.Add(S(v * 1.87) * (.35 + .65 * S(q * 2.1)));
            }
            var mesh = Mesh.FragmentsPadded(r, padded, 1, 2, moves.MoveToImmutable(), opacities.MoveToImmutable());
            output.ReplaceWithMesh(target, mesh, surface);
        }
    }
}
