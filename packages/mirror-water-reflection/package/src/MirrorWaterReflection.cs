using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record MirrorWaterReflectionData(
    double ReflectionOpacity,
    double WaterlineGapPx,
    double VerticalCompression,
    double PerspectiveFlare,
    double RippleAmpPx,
    double RippleFreq,
    double RippleSpeed,
    double FadeRate,
    ColorRgba WaterTint) : PreparedEffect;

public sealed class MirrorWaterReflection : IPureKaraokeEffect<MirrorWaterReflectionData>, IPureVisualEffect<MirrorWaterReflectionData>
{
    private const int MeshCols = 36;
    private const int MeshRows = 18;
    private const int MaxLineSlots = 4;

    private static readonly ImmutableArray<OutputId> ReflectOutputs =
    [
        new OutputId("reflect-0"),
        new OutputId("reflect-1"),
        new OutputId("reflect-2"),
        new OutputId("reflect-3"),
    ];

    private static readonly OutputId GlintsOutput = new("glints");

    public MirrorWaterReflectionData Declare(DeclareContext source)
    {
        double reflectionOpacity = Math.Clamp(source.Parameters.GetNumber("reflectionOpacity"), 0.1, 1.0);
        double waterlineGapPx = Math.Clamp(source.Parameters.GetNumber("waterlineGapPx"), 0.0, 40.0);
        double verticalCompression = Math.Clamp(source.Parameters.GetNumber("verticalCompression"), 0.35, 1.2);
        double perspectiveFlare = Math.Clamp(source.Parameters.GetNumber("perspectiveFlare"), 0.0, 0.35);
        double rippleAmpPx = Math.Clamp(source.Parameters.GetNumber("rippleAmpPx"), 0.0, 28.0);
        double rippleFreq = Math.Clamp(source.Parameters.GetNumber("rippleFreq"), 0.8, 8.0);
        double rippleSpeed = Math.Clamp(source.Parameters.GetNumber("rippleSpeed"), 0.0, 10.0);
        double fadeRate = Math.Clamp(source.Parameters.GetNumber("fadeRate"), 0.5, 5.0);
        ColorRgba waterTint = source.Parameters.GetColor("waterTint");

        return new MirrorWaterReflectionData(
            reflectionOpacity,
            waterlineGapPx,
            verticalCompression,
            perspectiveFlare,
            rippleAmpPx,
            rippleFreq,
            rippleSpeed,
            fadeRate,
            waterTint)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(ReflectOutputs[0], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 4096),
                new VisualOutputDeclaration(ReflectOutputs[1], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 4096),
                new VisualOutputDeclaration(ReflectOutputs[2], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 4096),
                new VisualOutputDeclaration(ReflectOutputs[3], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 4096),
                new VisualOutputDeclaration(GlintsOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, MirrorWaterReflectionData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, MirrorWaterReflectionData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var glints = ImmutableArray.CreateBuilder<Segment>();
        double timeSec = frame.TimeUs / 1_000_000.0;

        int slot = 0;
        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            if (line.BaseGeometry.IsClipped)
                continue;

            TextSurface surface = frame.TextSurfaces.Get(line.Target, TextSurfaceParts.All);
            Rect2 sb = surface.Bounds;
            if (sb.Width <= 2.0 || sb.Height <= 2.0)
                continue;

            double baselineY = line.BaseGeometry.MapPoint(line.BaseGeometry.Baseline).Y;
            double lineAlpha = ComputeLineVisualAlpha(in frame, line.Target.BindingId);
            if (lineAlpha <= 0.01)
                continue;

            double waterlineY = Math.Max(baselineY + data.WaterlineGapPx, sb.Bottom + data.WaterlineGapPx * 0.5);
            double reflectHeight = Math.Max(4.0, sb.Height * data.VerticalCompression);
            double centerX = (sb.Left + sb.Right) * 0.5;
            double halfWidth = sb.Width * 0.5;
            double stepY = reflectHeight / MeshRows;

            int vertexCount = (MeshRows + 1) * (MeshCols + 1);
            int indexCount = MeshRows * MeshCols * 6;
            var verts = ImmutableArray.CreateBuilder<Vertex2>(vertexCount);
            var indices = ImmutableArray.CreateBuilder<int>(indexCount);

            double phaseOffset = l * 1.37;
            for (int r = 0; r <= MeshRows; r++)
            {
                double ty = r / (double)MeshRows;
                double flare = 1.0 + data.PerspectiveFlare * ty;
                double rippleEnvelope = Math.Pow(ty, 0.85);
                double tailFade = 1.0 - SmoothStep(0.72, 1.0, ty);
                double rowAlpha = Math.Clamp(data.ReflectionOpacity * Math.Exp(-data.FadeRate * ty) * tailFade, 0.0, 1.0);
                ColorRgba rowTint = ColorRgba.Lerp(ColorRgba.White, data.WaterTint, 0.28 + 0.52 * ty);
                ColorRgba vertexColor = new(rowTint.Red, rowTint.Green, rowTint.Blue, rowAlpha);

                double uvY = 1.0 - ty;

                for (int c = 0; c <= MeshCols; c++)
                {
                    double tx = c / (double)MeshCols;
                    double baseX = centerX + (tx - 0.5) * sb.Width * flare;
                    double baseY = waterlineY + ty * reflectHeight;

                    double wave1 = Math.Sin(ty * data.RippleFreq * Math.PI * 2.0 - timeSec * data.RippleSpeed + tx * 4.2 + phaseOffset);
                    double wave2 = 0.42 * Math.Sin(ty * data.RippleFreq * 1.85 * Math.PI * 2.0 + timeSec * data.RippleSpeed * 1.4 - tx * 6.5);
                    double dx = data.RippleAmpPx * rippleEnvelope * (wave1 + wave2);

                    double rawDy = data.RippleAmpPx * 0.14 * rippleEnvelope * Math.Cos(ty * data.RippleFreq * Math.PI * 2.0 - timeSec * data.RippleSpeed * 1.1 + tx * 3.8);
                    double dy = Math.Clamp(rawDy, -stepY * 0.28, stepY * 0.28);

                    verts.Add(new Vertex2(
                        new Vector2(baseX + dx, baseY + dy),
                        new Vector2(tx, uvY),
                        vertexColor));
                }
            }

            int stride = MeshCols + 1;
            for (int r = 0; r < MeshRows; r++)
            {
                for (int c = 0; c < MeshCols; c++)
                {
                    int i0 = r * stride + c;
                    int i1 = i0 + 1;
                    int i2 = (r + 1) * stride + c;
                    int i3 = i2 + 1;

                    indices.Add(i0);
                    indices.Add(i1);
                    indices.Add(i3);

                    indices.Add(i0);
                    indices.Add(i3);
                    indices.Add(i2);
                }
            }

            output.DrawMesh2D(ReflectOutputs[slot], new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable()), surface);
            slot++;

            // Subtle shimmering waterline glints directly along the water surface edge
            const int glintCount = 7;
            for (int g = 0; g < glintCount; g++)
            {
                double u0 = (g + 0.15) / glintCount;
                double shimmer = 0.5 + 0.5 * Math.Sin(timeSec * (data.RippleSpeed * 1.2 + 0.9) + g * 1.9 + phaseOffset);
                double alpha = Math.Clamp(0.32 * data.ReflectionOpacity * lineAlpha * (0.35 + 0.65 * shimmer), 0.0, 1.0);
                if (alpha <= 0.02)
                    continue;

                double gxCenter = sb.Left + u0 * sb.Width + Math.Sin(timeSec * 1.6 + g * 2.3) * (halfWidth * 0.04);
                double halfLen = (14.0 + 22.0 * shimmer) * Math.Min(1.0, sb.Width / 240.0);
                double gy = waterlineY + (g % 2 == 0 ? 1.5 : 4.5);

                ColorRgba glintColor = new(
                    Math.Clamp(0.72 + 0.28 * data.WaterTint.Red, 0.0, 1.0),
                    Math.Clamp(0.92 + 0.08 * data.WaterTint.Green, 0.0, 1.0),
                    1.0,
                    alpha);
                glints.Add(new Segment(
                    new Point2(gxCenter - halfLen, gy),
                    new Point2(gxCenter + halfLen, gy),
                    1.4,
                    glintColor));
            }
        }

        output.DrawSegments(GlintsOutput, glints.Count == 0 ? ImmutableArray<Segment>.Empty : glints.ToImmutable(), OverlayLayer.BehindText);
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < 220_000L)
            enterAlpha = Math.Clamp(enterElapsed / 220_000.0, 0.0, 1.0);

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / 280_000.0, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}
