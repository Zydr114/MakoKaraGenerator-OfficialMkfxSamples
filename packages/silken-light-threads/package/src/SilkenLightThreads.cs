using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SilkenLightThreadsData(
    int StrandCount,
    double WaveAmpPx,
    double FlowSpeed,
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor) : PreparedEffect;

public sealed class SilkenLightThreads
    : IPureKaraokeEffect<SilkenLightThreadsData>,
      IPureVisualEffect<SilkenLightThreadsData>
{
    private const int MaxLineSlots = 4;
    private const int SamplesPerStrand = 44;
    private const long EnterFadeUs = 260_000L;
    private const long ExitFadeUs = 320_000L;
    private const double Tau = Math.PI * 2.0;

    private static readonly ImmutableArray<OutputId> RibbonOutputs =
    [
        new OutputId("ribbon-0"),
        new OutputId("ribbon-1"),
        new OutputId("ribbon-2"),
        new OutputId("ribbon-3"),
    ];

    private static readonly ImmutableArray<OutputId> WeaveOutputs =
    [
        new OutputId("weave-0"),
        new OutputId("weave-1"),
        new OutputId("weave-2"),
        new OutputId("weave-3"),
    ];

    public SilkenLightThreadsData Declare(DeclareContext source)
    {
        int strandCount = (int)Math.Clamp(source.Parameters.GetInteger("strandCount"), 1L, 7L);
        double waveAmpPx = Math.Clamp(source.Parameters.GetNumber("waveAmpPx"), 2.0, 40.0);
        double flowSpeed = Math.Clamp(source.Parameters.GetNumber("flowSpeed"), 0.1, 3.0);
        ColorRgba primaryColor = source.Parameters.GetColor("primaryColor");
        ColorRgba secondaryColor = source.Parameters.GetColor("secondaryColor");

        return new SilkenLightThreadsData(strandCount, waveAmpPx, flowSpeed, primaryColor, secondaryColor)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RibbonOutputs[0], VisualPrimitiveKind.Ribbon, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RibbonOutputs[1], VisualPrimitiveKind.Ribbon, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RibbonOutputs[2], VisualPrimitiveKind.Ribbon, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(RibbonOutputs[3], VisualPrimitiveKind.Ribbon, VisualLayer.BehindLine, 256),
                new VisualOutputDeclaration(WeaveOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(WeaveOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(WeaveOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(WeaveOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SilkenLightThreadsData data, TextOutput output)
    {
        // Pure BehindLine silk decoration: text opacity & transforms remain untouched for clean stacking.
    }

    public void EvaluateVisuals(in VisualFrame frame, SilkenLightThreadsData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        double tSec = frame.TimeUs / 1_000_000.0;
        int slot = 0;

        for (int i = 0; i < lines.Length && slot < MaxLineSlots; i++)
        {
            var line = lines[i];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
            if (localBounds.Width <= 2.0 || localBounds.Height <= 2.0)
                continue;

            Rect2 worldRect = line.BaseGeometry.ProjectBounds(localBounds);
            if (!double.IsFinite(worldRect.Left) || !double.IsFinite(worldRect.Right) ||
                !double.IsFinite(worldRect.Top) || !double.IsFinite(worldRect.Bottom))
                continue;
            if (worldRect.Width <= 4.0 || worldRect.Height <= 4.0)
                continue;

            double lineAlpha = ComputeLineEnvelope(frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            double singProgress = ComputeLineSingProgress(line.Target.BindingId, tokens);
            double spanPad = Math.Clamp(worldRect.Height * 0.72, 24.0, 84.0);
            double xStart = worldRect.Left - spanPad;
            double xEnd = worldRect.Right + spanPad;
            double centerY = (worldRect.Top + worldRect.Bottom) * 0.5;
            double flowPhase = tSec * data.FlowSpeed * 2.15 + i * 1.17;

            // Hero DrawRibbon strand along the center filament
            var heroPts = ImmutableArray.CreateBuilder<Point2>(SamplesPerStrand + 1);
            for (int k = 0; k <= SamplesPerStrand; k++)
            {
                double u = k / (double)SamplesPerStrand;
                double taper = Math.Sin(u * Math.PI);
                double singWave = Math.Exp(-Math.Pow((u - singProgress) * 4.5, 2.0)) * 0.38;
                double yOff = Math.Sin(u * Tau * 1.35 - flowPhase) * data.WaveAmpPx * 0.58 * taper * (1.0 + singWave);
                heroPts.Add(new Point2(xStart + (xEnd - xStart) * u, centerY + yOff));
            }

            ColorRgba heroCol = ColorRgba.Lerp(data.PrimaryColor, data.SecondaryColor, 0.25)
                .WithAlpha(Math.Clamp(data.PrimaryColor.Alpha * lineAlpha * 0.56, 0.0, 1.0));
            output.DrawRibbon(RibbonOutputs[slot], heroPts.ToImmutable(), 2.2, heroCol, line.Target);

            // Multi-strand soft-feathered silken threads + outer aura via Mesh2D on BehindLine
            var verts = ImmutableArray.CreateBuilder<Vertex2>(data.StrandCount * (SamplesPerStrand + 1) * 6);
            var indices = ImmutableArray.CreateBuilder<int>(data.StrandCount * SamplesPerStrand * 24);
            var strandPts = ImmutableArray.CreateBuilder<Point2>(SamplesPerStrand + 1);
            var strandWidths = ImmutableArray.CreateBuilder<double>(SamplesPerStrand + 1);
            var strandColors = ImmutableArray.CreateBuilder<ColorRgba>(SamplesPerStrand + 1);

            for (int s = 0; s < data.StrandCount; s++)
            {
                strandPts.Clear();
                strandWidths.Clear();
                strandColors.Clear();

                double strandFrac = data.StrandCount > 1 ? s / (double)(data.StrandCount - 1) : 0.5;
                double freq = 1.15 + 0.35 * (s % 3);
                double phaseOffset = s * (Tau / Math.Max(2, data.StrandCount)) + i * 0.9;
                double yBias = (strandFrac - 0.5) * Math.Min(worldRect.Height * 0.36, 18.0);
                double amp = data.WaveAmpPx * (0.62 + 0.45 * Math.Sin(strandFrac * Math.PI + 0.4));
                ColorRgba baseCol = ColorRgba.Lerp(data.PrimaryColor, data.SecondaryColor, strandFrac);

                for (int k = 0; k <= SamplesPerStrand; k++)
                {
                    double u = k / (double)SamplesPerStrand;
                    double env = Math.Pow(Math.Sin(u * Math.PI), 0.78);
                    double singBoost = 1.0 + 0.45 * Math.Exp(-Math.Pow((u - singProgress) * 4.2, 2.0));
                    double wave = Math.Sin(u * Tau * freq - flowPhase * (0.85 + 0.14 * s) + phaseOffset)
                                + 0.28 * Math.Cos(u * Tau * (freq * 1.8) + flowPhase * 0.65 - s);
                    double px = xStart + (xEnd - xStart) * u;
                    double py = centerY + yBias * env + wave * amp * env * (0.85 + 0.15 * singBoost);

                    double width = Math.Max(0.4, (2.6 + 2.8 * env) * (0.85 + 0.25 * singBoost));
                    double alpha = Math.Clamp(baseCol.Alpha * lineAlpha * env * (0.68 + 0.30 * singBoost), 0.0, 1.0);

                    strandPts.Add(new Point2(px, py));
                    strandWidths.Add(width);
                    strandColors.Add(baseCol.WithAlpha(alpha));
                }

                // Soft outer silk glow pass
                AppendFeatheredRibbon(verts, indices, strandPts, strandWidths, strandColors, widthScale: 3.6, alphaScale: 0.36);
                // Crisp inner silk filament pass
                AppendFeatheredRibbon(verts, indices, strandPts, strandWidths, strandColors, widthScale: 1.0, alphaScale: 0.96);
            }

            Mesh2D weaveMesh = verts.Count > 0 && indices.Count >= 3
                ? new Mesh2D(verts.ToImmutable(), indices.ToImmutable())
                : new Mesh2D(ImmutableArray<Vertex2>.Empty, ImmutableArray<int>.Empty);
            output.DrawMesh2D(WeaveOutputs[slot], weaveMesh, line.Target);

            slot++;
        }
    }

    private static void AppendFeatheredRibbon(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        ImmutableArray<Point2>.Builder pts,
        ImmutableArray<double>.Builder widths,
        ImmutableArray<ColorRgba>.Builder colors,
        double widthScale,
        double alphaScale)
    {
        int count = pts.Count;
        if (count < 2)
            return;

        int baseVertex = verts.Count;
        for (int i = 0; i < count; i++)
        {
            Point2 prev = i > 0 ? pts[i - 1] : pts[i];
            Point2 next = i + 1 < count ? pts[i + 1] : pts[i];
            double dx = next.X - prev.X;
            double dy = next.Y - prev.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            double nx = len > 1e-4 ? -dy / len : 0.0;
            double ny = len > 1e-4 ? dx / len : 1.0;

            double halfW = Math.Max(0.25, widths[i] * widthScale * 0.5);
            ColorRgba c = colors[i];
            ColorRgba coreCol = new(c.Red, c.Green, c.Blue, Math.Clamp(c.Alpha * alphaScale, 0.0, 1.0));
            ColorRgba edgeCol = new(c.Red, c.Green, c.Blue, 0.0);

            Point2 p = pts[i];
            verts.Add(new Vertex2(new Vector2(p.X - nx * halfW, p.Y - ny * halfW), new Vector2(0.0, 0.0), edgeCol));
            verts.Add(new Vertex2(new Vector2(p.X, p.Y), new Vector2(0.5, 0.5), coreCol));
            verts.Add(new Vertex2(new Vector2(p.X + nx * halfW, p.Y + ny * halfW), new Vector2(1.0, 1.0), edgeCol));
        }

        for (int i = 0; i < count - 1; i++)
        {
            int v0 = baseVertex + i * 3;
            int v1 = v0 + 3;
            indices.Add(v0);
            indices.Add(v0 + 1);
            indices.Add(v1 + 1);
            indices.Add(v0);
            indices.Add(v1 + 1);
            indices.Add(v1);

            indices.Add(v0 + 1);
            indices.Add(v0 + 2);
            indices.Add(v1 + 2);
            indices.Add(v0 + 1);
            indices.Add(v1 + 2);
            indices.Add(v1 + 1);
        }
    }

    private static double ComputeLineSingProgress(BindingId bindingId, ImmutableArray<FrameToken> tokens)
    {
        int total = 0;
        double sungSum = 0.0;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.BindingId != bindingId)
                continue;
            total++;
            if (tok.Performance.IsSung)
                sungSum += 1.0;
            else if (tok.Performance.IsCurrent && tok.Performance.Progress is { } p)
                sungSum += Math.Clamp(p, 0.0, 1.0);
        }
        return total > 0 ? Math.Clamp(sungSum / total, 0.0, 1.0) : 0.5;
    }

    private static double ComputeLineEnvelope(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Ease.OutCubic(Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0));

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = Math.Clamp(1.0 - u * u, 0.0, 1.0);
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }
}
