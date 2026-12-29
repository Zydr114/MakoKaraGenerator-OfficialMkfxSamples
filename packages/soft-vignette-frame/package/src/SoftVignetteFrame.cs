using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SoftVignetteFrameData(
    ColorRgba VignetteColor,
    double CenterOpacity,
    double HorizontalScale,
    double FeatherRatio) : PreparedEffect;

public sealed class SoftVignetteFrame
    : IPureKaraokeEffect<SoftVignetteFrameData>,
      IPureVisualEffect<SoftVignetteFrameData>
{
    private const int MaxLineSlots = 4;
    private const int AngularSlices = 32;
    private const int RadialRings = 8;
    private const long EnterFadeUs = 240_000L;
    private const long ExitFadeUs = 280_000L;

    private static readonly ImmutableArray<OutputId> VignetteOutputs =
    [
        new OutputId("vignette-0"),
        new OutputId("vignette-1"),
        new OutputId("vignette-2"),
        new OutputId("vignette-3"),
    ];

    public SoftVignetteFrameData Declare(DeclareContext source)
    {
        ColorRgba vignetteColor = source.Parameters.GetColor("vignetteColor");
        double centerOpacity = Math.Clamp(source.Parameters.GetNumber("centerOpacity"), 0.10, 0.90);
        double horizontalScale = Math.Clamp(source.Parameters.GetNumber("horizontalScale"), 1.0, 2.0);
        double featherRatio = Math.Clamp(source.Parameters.GetNumber("featherRatio"), 0.15, 0.85);

        return new SoftVignetteFrameData(vignetteColor, centerOpacity, horizontalScale, featherRatio)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(VignetteOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 1024),
                new VisualOutputDeclaration(VignetteOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 1024),
                new VisualOutputDeclaration(VignetteOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 1024),
                new VisualOutputDeclaration(VignetteOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 1024),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SoftVignetteFrameData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, SoftVignetteFrameData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        int slot = 0;

        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
            if (localBounds.Width <= 1.0 || localBounds.Height <= 1.0)
                continue;

            Rect2 worldRect = line.BaseGeometry.ProjectBounds(localBounds);
            if (!double.IsFinite(worldRect.Left) || !double.IsFinite(worldRect.Right) ||
                !double.IsFinite(worldRect.Top) || !double.IsFinite(worldRect.Bottom))
                continue;
            if (worldRect.Width <= 1.0 || worldRect.Height <= 1.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(in frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            double peakAlpha = Math.Clamp(data.VignetteColor.Alpha * data.CenterOpacity * lineAlpha, 0.0, 1.0);
            if (peakAlpha <= 0.005)
                continue;

            double cx = (worldRect.Left + worldRect.Right) * 0.5;
            double cy = (worldRect.Top + worldRect.Bottom) * 0.5;
            double rx = Math.Max(48.0, worldRect.Width * 0.5 * data.HorizontalScale + 54.0);
            double ry = Math.Max(30.0, worldRect.Height * 0.5 * 1.70 + 32.0);
            double innerPlateau = Math.Clamp(1.0 - data.FeatherRatio, 0.05, 0.85);

            var verts = ImmutableArray.CreateBuilder<Vertex2>(1 + RadialRings * AngularSlices);
            var indices = ImmutableArray.CreateBuilder<int>(AngularSlices * 3 + (RadialRings - 1) * AngularSlices * 6);

            ColorRgba centerCol = new(data.VignetteColor.Red, data.VignetteColor.Green, data.VignetteColor.Blue, peakAlpha);
            verts.Add(new Vertex2(new Vector2(cx, cy), new Vector2(0.5, 0.5), centerCol));

            for (int r = 1; r <= RadialRings; r++)
            {
                double radFrac = r / (double)RadialRings;
                double falloff;
                if (radFrac <= innerPlateau)
                {
                    falloff = 1.0;
                }
                else
                {
                    double u = Math.Clamp((radFrac - innerPlateau) / Math.Max(1e-4, 1.0 - innerPlateau), 0.0, 1.0);
                    falloff = 0.5 * (1.0 + Math.Cos(Math.PI * u));
                }

                double ringAlpha = Math.Clamp(peakAlpha * falloff, 0.0, 1.0);
                ColorRgba ringCol = new(data.VignetteColor.Red, data.VignetteColor.Green, data.VignetteColor.Blue, ringAlpha);

                for (int s = 0; s < AngularSlices; s++)
                {
                    double ang = s * (Math.PI * 2.0 / AngularSlices);
                    double cos = Math.Cos(ang);
                    double sin = Math.Sin(ang);
                    double vx = cx + cos * rx * radFrac;
                    double vy = cy + sin * ry * radFrac;
                    verts.Add(new Vertex2(
                        new Vector2(vx, vy),
                        new Vector2(0.5 + 0.5 * cos * radFrac, 0.5 + 0.5 * sin * radFrac),
                        ringCol));
                }
            }

            // Inner fan around center vertex 0
            for (int s = 0; s < AngularSlices; s++)
            {
                int cur = 1 + s;
                int next = 1 + ((s + 1) % AngularSlices);
                indices.Add(0);
                indices.Add(cur);
                indices.Add(next);
            }

            // Outer concentric quad rings
            for (int r = 1; r < RadialRings; r++)
            {
                int innerBase = 1 + (r - 1) * AngularSlices;
                int outerBase = 1 + r * AngularSlices;
                for (int s = 0; s < AngularSlices; s++)
                {
                    int sNext = (s + 1) % AngularSlices;
                    int i0 = innerBase + s;
                    int i1 = innerBase + sNext;
                    int o0 = outerBase + s;
                    int o1 = outerBase + sNext;

                    indices.Add(i0);
                    indices.Add(o0);
                    indices.Add(o1);

                    indices.Add(i0);
                    indices.Add(o1);
                    indices.Add(i1);
                }
            }

            output.DrawMesh2D(VignetteOutputs[slot], new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable()), line.Target);
            slot++;
        }
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0);

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }
}
