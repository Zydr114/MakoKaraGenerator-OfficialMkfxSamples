using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record DiamondLoomBackdropData(
    int LoomDensity,
    ColorRgba WireColor,
    double DotRadiusPx,
    double BackdropOpacity,
    Mesh2D DotCircleMesh) : PreparedEffect;

public sealed class DiamondLoomBackdrop
    : IPureKaraokeEffect<DiamondLoomBackdropData>,
      IPureVisualEffect<DiamondLoomBackdropData>
{
    private const int MaxLineSlots = 4;
    private const long EnterDurationUs = 360_000L;
    private const long ExitDurationUs = 380_000L;

    private static readonly ImmutableArray<OutputId> FrameOutputs =
    [
        new OutputId("frame-0"),
        new OutputId("frame-1"),
        new OutputId("frame-2"),
        new OutputId("frame-3"),
    ];

    private static readonly ImmutableArray<OutputId> LoomOutputs =
    [
        new OutputId("loom-0"),
        new OutputId("loom-1"),
        new OutputId("loom-2"),
        new OutputId("loom-3"),
    ];

    private static readonly ImmutableArray<OutputId> DotOutputs =
    [
        new OutputId("dots-0"),
        new OutputId("dots-1"),
        new OutputId("dots-2"),
        new OutputId("dots-3"),
    ];

    public DiamondLoomBackdropData Declare(DeclareContext source)
    {
        int loomDensity = (int)Math.Clamp(source.Parameters.GetInteger("loomDensity"), 2L, 10L);
        ColorRgba wireColor = source.Parameters.GetColor("wireColor");
        double dotRadiusPx = Math.Clamp(source.Parameters.GetNumber("dotRadiusPx"), 0.8, 6.0);
        double backdropOpacity = Math.Clamp(source.Parameters.GetNumber("backdropOpacity"), 0.05, 1.0);

        ColorRgba dotCol = wireColor.WithAlpha(Math.Clamp(wireColor.Alpha * backdropOpacity * 0.78, 0.05, 1.0));
        Mesh2D circleMesh = Mesh.Circle(new Point2(0.0, 0.0), 1.0, segments: 14, color: dotCol);

        return new DiamondLoomBackdropData(loomDensity, wireColor, dotRadiusPx, backdropOpacity, circleMesh)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(FrameOutputs[0], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(FrameOutputs[1], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(FrameOutputs[2], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(FrameOutputs[3], VisualPrimitiveKind.Polyline, VisualLayer.BehindLine, 512),
                new VisualOutputDeclaration(LoomOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(LoomOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(LoomOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(LoomOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(DotOutputs[0], VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(DotOutputs[1], VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(DotOutputs[2], VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 4096),
                new VisualOutputDeclaration(DotOutputs[3], VisualPrimitiveKind.Instances, VisualLayer.BehindLine, 4096),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DiamondLoomBackdropData data, TextOutput output)
    {
        // Pure BehindLine geometric backdrop: zero text transform or opacity override.
    }

    public void EvaluateVisuals(in VisualFrame frame, DiamondLoomBackdropData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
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

            EnvelopeState env = ComputeEnvelope(frame, line.Target.BindingId);
            if (env.Alpha <= 0.005)
                continue;

            double lineW = Math.Max(80.0, worldRect.Width);
            double lineH = Math.Max(36.0, worldRect.Height);
            Point2 center = new((worldRect.Left + worldRect.Right) * 0.5, (worldRect.Top + worldRect.Bottom) * 0.5);
            double masterAlpha = Math.Clamp(data.WireColor.Alpha * data.BackdropOpacity * env.Alpha, 0.0, 1.0);

            // 1. Primary outer diamond portal via DrawPolyline (VisualLayer.BehindLine)
            double portalHalfR = Math.Max(lineH * 1.15, 76.0) * env.Scale;
            var portalPts = ImmutableArray.CreateBuilder<Point2>(5);
            portalPts.Add(new Point2(center.X, center.Y - portalHalfR));
            portalPts.Add(new Point2(center.X + portalHalfR, center.Y));
            portalPts.Add(new Point2(center.X, center.Y + portalHalfR));
            portalPts.Add(new Point2(center.X - portalHalfR, center.Y));
            portalPts.Add(new Point2(center.X, center.Y - portalHalfR));
            output.DrawPolyline(
                FrameOutputs[slot],
                portalPts.MoveToImmutable(),
                1.6,
                data.WireColor.WithAlpha(Math.Clamp(masterAlpha * 0.72, 0.0, 1.0)),
                line.Target);

            // 2. Diamond lattice chain, nested inner wireframe, and horizontal guide hairlines via DrawMesh2D
            var verts = ImmutableArray.CreateBuilder<Vertex2>(512);
            var indices = ImmutableArray.CreateBuilder<int>(1536);

            // Translucent filled diamond chain spanning the line
            int tileCount = Math.Clamp(data.LoomDensity, 2, 10);
            double stepX = tileCount > 1 ? lineW / (tileCount - 1) : 0.0;
            double tileHalf = Math.Max(26.0, lineH * 0.68);
            double spanStart = tileCount > 1 ? worldRect.Left : center.X;

            for (int k = 0; k < tileCount; k++)
            {
                double u = tileCount > 1 ? k / (double)(tileCount - 1) : 0.5;
                double distCenter = Math.Abs(u - 0.5) * 2.0;
                double tileEnv = Math.Clamp((env.Alpha - distCenter * 0.18) / 0.82, 0.0, 1.0);
                if (tileEnv <= 0.01)
                    continue;

                double tx = spanStart + k * stepX;
                double rTile = tileHalf * (0.65 + 0.35 * tileEnv);
                double fillAlpha = Math.Clamp(masterAlpha * 0.16 * (0.65 + 0.35 * Math.Sin(u * Math.PI)) * tileEnv, 0.0, 1.0);
                double rimAlpha = Math.Clamp(masterAlpha * 0.44 * tileEnv, 0.0, 1.0);

                ColorRgba fillCenterCol = new(data.WireColor.Red, data.WireColor.Green, data.WireColor.Blue, fillAlpha);
                ColorRgba fillEdgeCol = new(data.WireColor.Red, data.WireColor.Green, data.WireColor.Blue, fillAlpha * 0.25);
                AppendFilledDiamond(verts, indices, new Point2(tx, center.Y), rTile, fillCenterCol, fillEdgeCol);

                ColorRgba rimCol = new(data.WireColor.Red, data.WireColor.Green, data.WireColor.Blue, rimAlpha);
                AppendWireDiamond(verts, indices, new Point2(tx, center.Y), rTile * 0.84, 1.1, rimCol);
            }

            // Inner concentric diamond frame
            double innerHalfR = portalHalfR * 0.82;
            AppendWireDiamond(
                verts,
                indices,
                center,
                innerHalfR,
                1.1,
                data.WireColor.WithAlpha(Math.Clamp(masterAlpha * 0.46, 0.0, 1.0)));

            // Flanking horizontal guide rays and corner brackets
            double rayPad = Math.Clamp(lineH * 1.15, 48.0, 96.0) * env.Alpha;
            if (rayPad > 4.0)
            {
                ColorRgba rayCol = data.WireColor.WithAlpha(Math.Clamp(masterAlpha * 0.56, 0.0, 1.0));
                ColorRgba rayFadeCol = data.WireColor.WithAlpha(0.0);
                double leftInner = worldRect.Left - 14.0;
                double leftOuter = leftInner - rayPad;
                double rightInner = worldRect.Right + 14.0;
                double rightOuter = rightInner + rayPad;

                AppendLineSegment(verts, indices, new Point2(leftOuter, center.Y), new Point2(leftInner, center.Y), 1.5, rayFadeCol, rayCol);
                AppendLineSegment(verts, indices, new Point2(rightInner, center.Y), new Point2(rightOuter, center.Y), 1.5, rayCol, rayFadeCol);

                double bYTop = center.Y - lineH * 0.62;
                double bYBot = center.Y + lineH * 0.62;
                double bracketLen = Math.Min(48.0, rayPad * 0.65);
                ColorRgba bracketCol = data.WireColor.WithAlpha(Math.Clamp(masterAlpha * 0.40, 0.0, 1.0));
                AppendLineSegment(verts, indices, new Point2(leftInner - bracketLen, bYTop), new Point2(leftInner, bYTop), 1.1, rayFadeCol, bracketCol);
                AppendLineSegment(verts, indices, new Point2(rightInner, bYBot), new Point2(rightInner + bracketLen, bYBot), 1.1, bracketCol, rayFadeCol);
            }

            Mesh2D loomMesh = verts.Count > 0 && indices.Count >= 3
                ? new Mesh2D(verts.ToImmutable(), indices.ToImmutable())
                : new Mesh2D(ImmutableArray<Vertex2>.Empty, ImmutableArray<int>.Empty);
            output.DrawMesh2D(LoomOutputs[slot], loomMesh, line.Target);

            // 3. Flanking pixel dot matrix via DrawInstances + pre-built Mesh.Circle (VisualLayer.BehindLine)
            const int cols = 5;
            const int rows = 3;
            double spacing = Math.Max(9.0, data.DotRadiusPx * 4.2);
            double gridW = (cols - 1) * spacing;
            double gridH = (rows - 1) * spacing;
            double anchorPad = 30.0;
            double leftGridX = worldRect.Left - anchorPad - gridW;
            double rightGridX = worldRect.Right + anchorPad;
            double leftGridY = center.Y - gridH - 12.0;
            double rightGridY = center.Y + 12.0;

            var dotTransforms = ImmutableArray.CreateBuilder<Affine2>(cols * rows * 2);
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    double colFrac = c / (double)(cols - 1);
                    double leftScale = (0.45 + 0.55 * colFrac) * env.Alpha;
                    double rightScale = (0.45 + 0.55 * (1.0 - colFrac)) * env.Alpha;

                    double radL = data.DotRadiusPx * leftScale;
                    if (radL >= 0.25)
                    {
                        dotTransforms.Add(new Affine2(radL, 0.0, 0.0, radL, leftGridX + c * spacing, leftGridY + r * spacing));
                    }

                    double radR = data.DotRadiusPx * rightScale;
                    if (radR >= 0.25)
                    {
                        dotTransforms.Add(new Affine2(radR, 0.0, 0.0, radR, rightGridX + c * spacing, rightGridY + r * spacing));
                    }
                }
            }

            output.DrawInstances(
                DotOutputs[slot],
                data.DotCircleMesh,
                dotTransforms.Count == 0 ? ImmutableArray<Affine2>.Empty : dotTransforms.ToImmutable(),
                line.Target);

            slot++;
        }
    }

    private static void AppendFilledDiamond(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 center,
        double halfR,
        ColorRgba centerCol,
        ColorRgba edgeCol)
    {
        if (halfR <= 1.0)
            return;

        int v0 = verts.Count;
        verts.Add(new Vertex2(new Vector2(center.X, center.Y), new Vector2(0.5, 0.5), centerCol));
        verts.Add(new Vertex2(new Vector2(center.X, center.Y - halfR), new Vector2(0.5, 0.0), edgeCol));
        verts.Add(new Vertex2(new Vector2(center.X + halfR, center.Y), new Vector2(1.0, 0.5), edgeCol));
        verts.Add(new Vertex2(new Vector2(center.X, center.Y + halfR), new Vector2(0.5, 1.0), edgeCol));
        verts.Add(new Vertex2(new Vector2(center.X - halfR, center.Y), new Vector2(0.0, 0.5), edgeCol));

        indices.Add(v0); indices.Add(v0 + 1); indices.Add(v0 + 2);
        indices.Add(v0); indices.Add(v0 + 2); indices.Add(v0 + 3);
        indices.Add(v0); indices.Add(v0 + 3); indices.Add(v0 + 4);
        indices.Add(v0); indices.Add(v0 + 4); indices.Add(v0 + 1);
    }

    private static void AppendWireDiamond(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 center,
        double halfR,
        double width,
        ColorRgba color)
    {
        if (halfR <= 2.0)
            return;
        Point2 top = new(center.X, center.Y - halfR);
        Point2 right = new(center.X + halfR, center.Y);
        Point2 bottom = new(center.X, center.Y + halfR);
        Point2 left = new(center.X - halfR, center.Y);
        AppendLineSegment(verts, indices, top, right, width, color, color);
        AppendLineSegment(verts, indices, right, bottom, width, color, color);
        AppendLineSegment(verts, indices, bottom, left, width, color, color);
        AppendLineSegment(verts, indices, left, top, width, color, color);
    }

    private static void AppendLineSegment(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 p0,
        Point2 p1,
        double width,
        ColorRgba c0,
        ColorRgba c1)
    {
        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 0.5)
            return;

        double halfW = Math.Max(0.35, width * 0.5);
        double nx = -dy / len * halfW;
        double ny = dx / len * halfW;

        int v0 = verts.Count;
        verts.Add(new Vertex2(new Vector2(p0.X - nx, p0.Y - ny), new Vector2(0.0, 0.0), c0));
        verts.Add(new Vertex2(new Vector2(p0.X + nx, p0.Y + ny), new Vector2(0.0, 1.0), c0));
        verts.Add(new Vertex2(new Vector2(p1.X + nx, p1.Y + ny), new Vector2(1.0, 1.0), c1));
        verts.Add(new Vertex2(new Vector2(p1.X - nx, p1.Y - ny), new Vector2(1.0, 0.0), c1));

        indices.Add(v0); indices.Add(v0 + 1); indices.Add(v0 + 2);
        indices.Add(v0); indices.Add(v0 + 2); indices.Add(v0 + 3);
    }

    private readonly record struct EnvelopeState(double Alpha, double Scale);

    private static EnvelopeState ComputeEnvelope(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return new EnvelopeState(1.0, 1.0);

        double enterU = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterDurationUs)
            enterU = Ease.OutCubic(Math.Clamp(enterElapsed / (double)EnterDurationUs, 0.0, 1.0));

        double exitU = 0.0;
        bool exiting = false;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            exiting = true;
            exitU = Ease.OutCubic(Math.Clamp((frame.TimeUs - hideUs) / (double)ExitDurationUs, 0.0, 1.0));
        }

        double alpha = exiting ? Math.Clamp(1.0 - exitU, 0.0, 1.0) : enterU;
        double scale = exiting ? (1.0 + 0.14 * exitU) : (0.76 + 0.24 * enterU);
        return new EnvelopeState(alpha, scale);
    }
}
