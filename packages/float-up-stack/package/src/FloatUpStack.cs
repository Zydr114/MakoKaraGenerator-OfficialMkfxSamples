using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record FloatUpStackData(
    double EnterFloatPx,
    double ExitPushPx,
    long EnterDurationUs,
    long ExitDurationUs) : PreparedEffect;

/// <summary>
/// 双行交替上浮（SDK 2.10）：
/// 新句自下方柔和上浮显影，旧句进入 ExitReplica 时顺势上推淡出让位，
/// 专为双行交错与滚动歌词打造的基础零撞车转场。
/// </summary>
public sealed class FloatUpStack : IPureKaraokeEffect<FloatUpStackData>
{
    public FloatUpStackData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new FloatUpStackData(
            Math.Clamp(p.GetNumber("enterFloatPx"), 0.0, 120.0),
            Math.Clamp(p.GetNumber("exitPushPx"), 0.0, 140.0),
            Math.Max(80_000L, (long)Math.Round(p.GetNumber("enterDurationMs") * 1000.0)),
            Math.Max(80_000L, (long)Math.Round(p.GetNumber("exitDurationMs") * 1000.0)));
    }

    public void Evaluate(in TextFrame frame, FloatUpStackData data, TextOutput output)
    {
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.TimeUs;
                long effExitUs = Math.Min(data.ExitDurationUs, Math.Max(1L, load.ExitDurationUs));
                double exitU = Animation.Progress(frame.TimeUs, hideUs, hideUs + effExitUs);
                if (exitU >= 1.0)
                {
                    output.MultiplyOpacity(load.Target, 0.0);
                    continue;
                }
                if (exitU > 0.0)
                {
                    double eased = Ease.OutCubic(exitU);
                    output.MultiplyOpacity(load.Target, Math.Clamp(1.0 - eased, 0.0, 1.0));
                    output.AppendTransform(load.Target, Affine2.Translation(0.0, -data.ExitPushPx * eased));
                }
                continue;
            }

            long effEnterUs = data.EnterDurationUs;
            var presLoad = frame.Indexes.Presentations.Get(load.Line.BindingId);
            long? hideTime = load.HideTimeUs ?? presLoad?.HideTimeUs;
            if (hideTime is { } hUs && hUs > load.RevealTimeUs)
                effEnterUs = Math.Min(effEnterUs, Math.Max(80_000L, (long)((hUs - load.RevealTimeUs) * 0.5)));

            double enterU = Animation.Progress(frame.TimeUs, load.RevealTimeUs, load.RevealTimeUs + effEnterUs);
            if (enterU <= 0.0)
            {
                output.MultiplyOpacity(load.Target, 0.0);
                continue;
            }
            if (enterU < 1.0)
            {
                double eased = Ease.OutCubic(enterU);
                output.MultiplyOpacity(load.Target, Math.Clamp(eased, 0.0, 1.0));
                output.AppendTransform(load.Target, Affine2.Translation(0.0, data.EnterFloatPx * (1.0 - eased)));
            }
        }
    }
}
