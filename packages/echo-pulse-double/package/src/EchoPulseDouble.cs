using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record EchoPulseDoubleData(
    double EchoScale,
    int EchoLayers,
    long PulseDurationUs,
    double Tilt3DRad,
    double EchoOpacity) : PreparedEffect;

/// <summary>
/// 字心缩放虚影脉冲（SDK 2.10 重构）：
/// 在 Evaluate 中对正在演唱的词元施加 2.5D 深度微仰与轻弹（AppendTransform3D），
/// 在 EvaluateVisuals 通过预声明多槽位 echo-0..7 在 BehindText 层绘制 1~3 层
/// 沿字心径向放大渐隐的真实文字表面虚影脉冲，完整保留字孔、渐变、描边与阴影。
/// </summary>
public sealed class EchoPulseDouble : IPureKaraokeEffect<EchoPulseDoubleData>, IPureVisualEffect<EchoPulseDoubleData>
{
    private static readonly ImmutableArray<OutputId> EchoSlots =
    [
        new OutputId("echo-0"),
        new OutputId("echo-1"),
        new OutputId("echo-2"),
        new OutputId("echo-3"),
        new OutputId("echo-4"),
        new OutputId("echo-5"),
        new OutputId("echo-6"),
        new OutputId("echo-7"),
    ];

    public EchoPulseDoubleData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double echoScale = Math.Clamp(p.GetNumber("echoScale"), 1.05, 2.20);
        int echoLayers = Math.Clamp((int)Math.Round(p.GetNumber("echoLayers")), 1, 3);
        long pulseDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("pulseDurationMs"), 120.0, 1200.0) * 1000.0);
        double tilt3DRad = Math.Clamp(p.GetNumber("tilt3dDeg"), 0.0, 28.0) * (Math.PI / 180.0);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.05, 0.95);

        return new EchoPulseDoubleData(
            echoScale,
            echoLayers,
            pulseDurationUs,
            tilt3DRad,
            echoOpacity)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(EchoSlots[0], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[1], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[2], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[3], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[4], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[5], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[6], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
                new VisualOutputDeclaration(EchoSlots[7], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 256),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, EchoPulseDoubleData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        if (tokens.Length == 0 || geometries.Length == 0)
            return;

        for (int t = 0; t < tokens.Length; t++)
        {
            var token = tokens[t];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;

            if (token.Performance.TimeRange is not { IsValid: true } tr)
                continue;

            if (frame.TimeUs <= tr.StartUs || frame.TimeUs >= tr.StartUs + data.PulseDurationUs)
                continue;

            var geom = FindGeometry(geometries, token.WithRuby);
            if (geom is null
                || !geom.BaseGeometry.CanTransformIndependently
                || geom.BaseGeometry.InkBounds is null)
            {
                continue;
            }

            double u = Math.Clamp((frame.TimeUs - tr.StartUs) / (double)data.PulseDurationUs, 0.0, 1.0);
            double bell = Math.Sin(Math.PI * Ease.OutCubic(Math.Min(1.0, u * 1.35))) * (1.0 - 0.45 * u);
            if (bell <= 1e-4)
                continue;

            double tiltSign = (t & 1) == 0 ? 1.0 : -1.0;
            double rx = -data.Tilt3DRad * 0.85 * bell;
            double ry = tiltSign * data.Tilt3DRad * 0.45 * bell;
            double scale = 1.0 + 0.08 * bell;

            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;
            Transform3D xf = Transform3D.Around(
                pivot,
                Transform3D.RotateX(rx)
                    .Compose(Transform3D.RotateY(ry))
                    .Compose(Transform3D.Scale(scale, scale, 1.0)));

            output.AppendTransform3D(token.WithRuby, xf);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, EchoPulseDoubleData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        if (tokens.Length == 0 || geoms.Length == 0)
            return;

        int slotIndex = 0;

        for (int t = 0; t < tokens.Length && slotIndex < EchoSlots.Length; t++)
        {
            var token = tokens[t];
            var pres = frame.Indexes.Presentations.Get(token.BindingId);
            if (pres is null || frame.TimeUs < pres.RevealTimeUs)
                continue;
            if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
                continue;

            if (token.Performance.TimeRange is not { IsValid: true } tr)
                continue;

            if (frame.TimeUs <= tr.StartUs || frame.TimeUs >= tr.StartUs + data.PulseDurationUs)
                continue;

            var geom = FindGeometry(geoms, token.WithRuby);
            if (geom is null
                || !geom.BaseGeometry.CanTransformIndependently
                || geom.BaseGeometry.InkBounds is null)
            {
                continue;
            }

            double u = Math.Clamp((frame.TimeUs - tr.StartUs) / (double)data.PulseDurationUs, 0.0, 1.0);
            TextSurface surface = frame.TextSurfaces.Get(token.WithRuby, TextSurfaceParts.All);
            Rect2 bounds = surface.Bounds;
            if (bounds.Width <= 0.0 || bounds.Height <= 0.0)
                continue;

            Point2 center = bounds.Center;

            // Draw outer layers first so inner echo overlays cleanly above outer echo
            for (int k = data.EchoLayers - 1; k >= 0; k--)
            {
                if (slotIndex >= EchoSlots.Length)
                    break;

                double layerDelay = k * 0.12;
                double layerSpan = Math.Max(0.25, 1.0 - layerDelay);
                double layerU = Math.Clamp((u - layerDelay) / layerSpan, 0.0, 1.0);
                if (layerU <= 0.002 || layerU >= 0.998)
                    continue;

                double spreadProgress = Ease.OutCubic(layerU);
                double layerScale = Math.Max(
                    0.05,
                    1.0 + (data.EchoScale - 1.0) * spreadProgress * (1.0 + 0.22 * k));

                double alpha = Math.Clamp(
                    data.EchoOpacity * Math.Pow(1.0 - layerU, 1.35) * (1.0 - 0.22 * k),
                    0.0,
                    1.0);

                if (alpha <= 0.005)
                    continue;

                output.DrawTextSurface(
                    EchoSlots[slotIndex++],
                    surface,
                    Affine2.ScaleAt(layerScale, center),
                    alpha);
            }
        }
    }

    private static TokenGeometrySample? FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }
}
