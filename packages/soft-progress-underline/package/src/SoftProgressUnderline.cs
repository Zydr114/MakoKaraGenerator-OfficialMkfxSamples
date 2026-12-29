using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SoftProgressUnderlineData(
    double BarWidthPx,
    double OffsetYPx,
    ColorRgba TrackColor,
    ColorRgba GlowColor) : PreparedEffect;

public sealed class SoftProgressUnderline
    : IPureKaraokeEffect<SoftProgressUnderlineData>,
      IPureVisualEffect<SoftProgressUnderlineData>
{
    private const int MaxLineSlots = 4;
    private const int HeadSegments = 16;
    private const long EnterFadeUs = 200_000L;
    private const long ExitFadeUs = 260_000L;

    private static readonly ImmutableArray<int> QuadIndices = [0, 1, 3, 0, 3, 2];

    private static readonly ImmutableArray<OutputId> TrackOutputs =
    [
        new OutputId("track-0"), new OutputId("track-1"), new OutputId("track-2"), new OutputId("track-3"),
    ];
    private static readonly ImmutableArray<OutputId> FillOutputs =
    [
        new OutputId("fill-0"), new OutputId("fill-1"), new OutputId("fill-2"), new OutputId("fill-3"),
    ];
    private static readonly ImmutableArray<OutputId> HeadOutputs =
    [
        new OutputId("head-0"), new OutputId("head-1"), new OutputId("head-2"), new OutputId("head-3"),
    ];

    public SoftProgressUnderlineData Declare(DeclareContext source)
    {
        double barWidthPx = Math.Clamp(source.Parameters.GetNumber("barWidthPx"), 1.0, 10.0);
        double offsetYPx = Math.Clamp(source.Parameters.GetNumber("offsetYPx"), 2.0, 36.0);
        ColorRgba trackColor = source.Parameters.GetColor("trackColor");
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");

        return new SoftProgressUnderlineData(barWidthPx, offsetYPx, trackColor, glowColor)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(TrackOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(TrackOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(TrackOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(TrackOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(FillOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(FillOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(FillOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(FillOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 8),
                new VisualOutputDeclaration(HeadOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(HeadOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(HeadOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(HeadOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SoftProgressUnderlineData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, SoftProgressUnderlineData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;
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
                !double.IsFinite(worldRect.Bottom) || worldRect.Width <= 2.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            double left = worldRect.Left;
            double right = worldRect.Right;
            double barY = worldRect.Bottom + data.OffsetYPx;

            ColorRgba trackCol = data.TrackColor.WithAlpha(Math.Clamp(data.TrackColor.Alpha * lineAlpha, 0.0, 1.0));
            if (trackCol.Alpha > 0.005)
            {
                Mesh2D trackMesh = BuildBarMesh(left, right, barY, data.BarWidthPx * 0.5, trackCol, trackCol);
                output.DrawMesh2D(TrackOutputs[slot], trackMesh, line.Target);
            }

            double fillX = ComputeLineProgressX(line.Target.BindingId, left, right, tokens, tokenGeoms);
            if (fillX - left > 1.5)
            {
                ColorRgba fillCol = data.GlowColor.WithAlpha(Math.Clamp(data.GlowColor.Alpha * lineAlpha, 0.0, 1.0));
                if (fillCol.Alpha > 0.005)
                {
                    ColorRgba tipCol = ColorRgba.Lerp(fillCol, ColorRgba.White, 0.35).WithAlpha(fillCol.Alpha);
                    Mesh2D fillMesh = BuildBarMesh(left, fillX, barY, data.BarWidthPx * 0.60, fillCol, tipCol);
                    output.DrawMesh2D(FillOutputs[slot], fillMesh, line.Target);

                    if (fillX < right - 1.5)
                    {
                        Mesh2D headMesh = BuildHeadGlowMesh(fillX, barY, Math.Max(4.0, data.BarWidthPx * 2.5), fillCol);
                        output.DrawMesh2D(HeadOutputs[slot], headMesh, line.Target);
                    }
                }
            }

            slot++;
        }
    }

    private static Mesh2D BuildBarMesh(
        double x0,
        double x1,
        double centerY,
        double halfThick,
        ColorRgba leftColor,
        ColorRgba rightColor)
    {
        var verts = ImmutableArray.CreateBuilder<Vertex2>(4);
        verts.Add(new Vertex2(new Vector2(x0, centerY - halfThick), new Vector2(0.0, 0.0), leftColor));
        verts.Add(new Vertex2(new Vector2(x1, centerY - halfThick), new Vector2(1.0, 0.0), rightColor));
        verts.Add(new Vertex2(new Vector2(x0, centerY + halfThick), new Vector2(0.0, 1.0), leftColor));
        verts.Add(new Vertex2(new Vector2(x1, centerY + halfThick), new Vector2(1.0, 1.0), rightColor));
        return new Mesh2D(verts.MoveToImmutable(), QuadIndices);
    }

    private static double ComputeLineProgressX(
        BindingId bindingId,
        double left,
        double right,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> tokenGeoms)
    {
        double bestX = left;
        bool hasAny = false;
        bool allSung = true;

        for (int t = 0; t < tokens.Length; t++)
        {
            var tok = tokens[t];
            if (tok.BindingId != bindingId)
                continue;

            hasAny = true;
            if (!tok.Performance.IsSung && !tok.Performance.IsCurrent)
                allSung = false;

            if (tok.Performance.IsCurrent && tok.Performance.Progress is { } prog)
            {
                allSung = false;
                for (int g = 0; g < tokenGeoms.Length; g++)
                {
                    if (tokenGeoms[g].WithRuby != tok.WithRuby)
                        continue;

                    Rect2 tb = tokenGeoms[g].BaseGeometry.InkBounds ?? tokenGeoms[g].BaseGeometry.AdvanceBounds;
                    Rect2 tw = tokenGeoms[g].BaseGeometry.ProjectBounds(tb);
                    double cx = tw.Left + tw.Width * Math.Clamp(prog, 0.0, 1.0);
                    if (cx > bestX)
                        bestX = cx;
                    break;
                }
            }
            else if (tok.Performance.IsSung)
            {
                for (int g = 0; g < tokenGeoms.Length; g++)
                {
                    if (tokenGeoms[g].WithRuby != tok.WithRuby)
                        continue;

                    Rect2 tb = tokenGeoms[g].BaseGeometry.InkBounds ?? tokenGeoms[g].BaseGeometry.AdvanceBounds;
                    Rect2 tw = tokenGeoms[g].BaseGeometry.ProjectBounds(tb);
                    if (tw.Right > bestX)
                        bestX = tw.Right;
                    break;
                }
            }
        }

        if (!hasAny)
            return left;
        if (allSung)
            return right;
        return Math.Clamp(bestX, left, right);
    }

    private static Mesh2D BuildHeadGlowMesh(double cx, double cy, double radius, ColorRgba col)
    {
        var verts = ImmutableArray.CreateBuilder<Vertex2>(HeadSegments + 2);
        var indices = ImmutableArray.CreateBuilder<int>(HeadSegments * 3);

        ColorRgba centerCol = ColorRgba.Lerp(col, ColorRgba.White, 0.45);
        ColorRgba edgeCol = col.WithAlpha(0.0);

        verts.Add(new Vertex2(new Vector2(cx, cy), new Vector2(0.5, 0.5), centerCol));
        for (int i = 0; i <= HeadSegments; i++)
        {
            double ang = (i / (double)HeadSegments) * Math.PI * 2.0;
            double x = cx + Math.Cos(ang) * radius;
            double y = cy + Math.Sin(ang) * radius;
            verts.Add(new Vertex2(new Vector2(x, y), new Vector2(0.5 + 0.5 * Math.Cos(ang), 0.5 + 0.5 * Math.Sin(ang)), edgeCol));
        }

        for (int i = 1; i <= HeadSegments; i++)
        {
            indices.Add(0);
            indices.Add(i);
            indices.Add(i + 1);
        }

        return new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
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
