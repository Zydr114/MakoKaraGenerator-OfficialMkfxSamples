using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ChronoAfterimageEchoData(
    int GhostCount,
    long IntervalUs,
    double Decay,
    double ChromaShiftPx,
    double LiftPx,
    double SwoopPx,
    double PeakScale,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ChronoAfterimageEcho : IPureKaraokeEffect<ChronoAfterimageEchoData>, IPureVisualEffect<ChronoAfterimageEchoData>
{
    private const int MaxHistoryCount = 6;
    private const int GlowSteps = 32;
    private const int MaxLineSlots = 4;

    private static readonly ImmutableArray<OutputId> GhostOutputs =
    [
        new OutputId("ghosts-0"),
        new OutputId("ghosts-1"),
        new OutputId("ghosts-2"),
        new OutputId("ghosts-3"),
    ];

    public ChronoAfterimageEchoData Declare(DeclareContext source)
    {
        int ghostCount = Math.Clamp((int)source.Parameters.GetInteger("ghostCount"), 2, MaxHistoryCount);
        double intervalMs = Math.Clamp(source.Parameters.GetNumber("intervalMs"), 12.0, 80.0);
        long intervalUs = (long)Math.Round(intervalMs * 1000.0);
        source.DeclareHistory(MaxHistoryCount, intervalUs);

        double decay = Math.Clamp(source.Parameters.GetNumber("decay"), 0.35, 0.92);
        double chromaShiftPx = Math.Clamp(source.Parameters.GetNumber("chromaShiftPx"), 0.0, 24.0);
        double liftPx = Math.Clamp(source.Parameters.GetNumber("liftPx"), 0.0, 48.0);
        double swoopPx = Math.Clamp(source.Parameters.GetNumber("swoopPx"), -48.0, 48.0);
        double peakScale = Math.Clamp(source.Parameters.GetNumber("peakScale"), 1.0, 1.6);
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowOpacity > 0.0)
        {
            ColorRgba cyanGlow = new(0.22, 0.92, 1.0, 1.0);
            var builder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                builder.Add(new GlowValue(cyanGlow, Math.Clamp(glowOpacity * t, 0.0, 1.0), 12.0 * t + 2.0, spreadPx: 1.5 * t));
            }
            glowTable = builder.MoveToImmutable();
        }

        return new ChronoAfterimageEchoData(
            ghostCount,
            intervalUs,
            decay,
            chromaShiftPx,
            liftPx,
            swoopPx,
            peakScale,
            glowTable)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(GhostOutputs[0], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 16384),
                new VisualOutputDeclaration(GhostOutputs[1], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 16384),
                new VisualOutputDeclaration(GhostOutputs[2], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 16384),
                new VisualOutputDeclaration(GhostOutputs[3], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 16384),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ChronoAfterimageEchoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;
            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            int geomIdx = FindTokenGeometryIndex(geometries, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geometry = geometries[geomIdx];
            if (!geometry.BaseGeometry.CanTransformIndependently)
                continue;

            if (!token.Performance.IsCurrent || token.Performance.Progress is not { } rawProgress)
                continue;

            double progress = Math.Clamp(rawProgress, 0.0, 1.0);
            double kick = Math.Sin(Math.Pow(progress, 0.72) * Math.PI);
            if (kick <= 1e-4)
                continue;

            Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
            double swoop = Math.Sin(progress * Math.PI * 2.0) * 0.55 + Math.Sin(progress * Math.PI) * 0.45;
            double dx = data.SwoopPx * swoop;
            double dy = -data.LiftPx * kick;
            double scale = Math.Max(0.05, 1.0 + (data.PeakScale - 1.0) * kick);
            double tilt = -0.065 * kick;

            output.AppendTransform(
                token.WithRuby,
                Affine2.Translation(dx, dy).Compose(RotateScaleAt(scale, tilt, pivot)));

            if (!data.GlowTable.IsEmpty)
            {
                int bucket = Math.Clamp((int)Math.Round(kick * GlowSteps), 1, GlowSteps);
                output.AddGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket], weight: 1.0);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ChronoAfterimageEchoData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Tokens;
        if (tokens.IsEmpty)
            return;

        if (frame.Binding is EffectBinding.Tokens)
        {
            EvaluateTokenBindingVisuals(in frame, data, output, tokens);
            return;
        }

        var lines = frame.FinalGeometry.Lines;
        int slot = 0;

        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            if (IsLineExiting(in frame, line.Target.BindingId))
                continue;

            TextSurface surface = frame.TextSurfaces.Get(line.Target, TextSurfaceParts.All);
            Rect2 sb = surface.Bounds;
            if (sb.Width <= 1.0 || sb.Height <= 1.0)
                continue;

            var verts = ImmutableArray.CreateBuilder<Vertex2>();
            var indices = ImmutableArray.CreateBuilder<int>();

            for (int t = 0; t < tokens.Length; t++)
            {
                var tokenGeom = tokens[t];
                if (tokenGeom.WithRuby.BindingId != line.Target.BindingId)
                    continue;

                var curGeom = tokenGeom.FamilyGeometry;
                if (curGeom.IsClipped || curGeom.InkBounds is not { } ink || ink.Width <= 0.5 || ink.Height <= 0.5)
                    continue;

                var history = frame.Geometry.SampleHistory(tokenGeom.WithRuby, data.GhostCount, data.IntervalUs);
                if (history.IsEmpty)
                    continue;

                Rect2 localRect = new(ink.Left - 4.0, ink.Top - 14.0, ink.Right + 4.0, ink.Bottom + 14.0);
                Point2 localCenter = curGeom.AdvanceBounds.Center;
                Point2 curCenter = curGeom.MapPoint(localCenter);
                Vector2 curScale = curGeom.GetLocalScale(localCenter);

                Vector2 uvTL = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Left, localRect.Top)), sb);
                Vector2 uvTR = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Right, localRect.Top)), sb);
                Vector2 uvBR = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Right, localRect.Bottom)), sb);
                Vector2 uvBL = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Left, localRect.Bottom)), sb);

                EmitHistoryGhosts(
                    verts,
                    indices,
                    history,
                    localRect,
                    localCenter,
                    curCenter,
                    curScale,
                    uvTL,
                    uvTR,
                    uvBR,
                    uvBL,
                    data.Decay,
                    data.ChromaShiftPx);
            }

            if (verts.Count > 0 && indices.Count > 0)
            {
                output.DrawMesh2D(GhostOutputs[slot], new Mesh2D(verts.ToImmutable(), indices.ToImmutable()), surface);
                slot++;
            }
        }
    }

    private static void EvaluateTokenBindingVisuals(
        in VisualFrame frame,
        ChronoAfterimageEchoData data,
        VisualOutput output,
        ImmutableArray<TokenGeometrySample> tokens)
    {
        int slot = 0;
        for (int t = 0; t < tokens.Length && slot < MaxLineSlots; t++)
        {
            var tokenGeom = tokens[t];
            if (IsLineExiting(in frame, tokenGeom.WithRuby.BindingId))
                continue;

            var curGeom = tokenGeom.FamilyGeometry;
            if (curGeom.IsClipped || curGeom.InkBounds is not { } ink || ink.Width <= 0.5 || ink.Height <= 0.5)
                continue;

            var history = frame.Geometry.SampleHistory(tokenGeom.WithRuby, data.GhostCount, data.IntervalUs);
            if (history.IsEmpty)
                continue;

            TextSurface surface = frame.TextSurfaces.Get(tokenGeom.WithRuby, TextSurfaceParts.All);
            Rect2 sb = surface.Bounds;
            if (sb.Width <= 1.0 || sb.Height <= 1.0)
                continue;

            var verts = ImmutableArray.CreateBuilder<Vertex2>();
            var indices = ImmutableArray.CreateBuilder<int>();

            Rect2 localRect = new(ink.Left - 8.0, ink.Top - 14.0, ink.Right + 8.0, ink.Bottom + 14.0);
            Point2 localCenter = curGeom.AdvanceBounds.Center;
            Point2 curCenter = curGeom.MapPoint(localCenter);
            Vector2 curScale = curGeom.GetLocalScale(localCenter);

            Vector2 uvTL = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Left, localRect.Top)), sb);
            Vector2 uvTR = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Right, localRect.Top)), sb);
            Vector2 uvBR = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Right, localRect.Bottom)), sb);
            Vector2 uvBL = ToSurfaceUv(curGeom.MapPoint(new Point2(localRect.Left, localRect.Bottom)), sb);

            EmitHistoryGhosts(
                verts,
                indices,
                history,
                localRect,
                localCenter,
                curCenter,
                curScale,
                uvTL,
                uvTR,
                uvBR,
                uvBL,
                data.Decay,
                data.ChromaShiftPx);

            if (verts.Count > 0 && indices.Count > 0)
            {
                output.DrawMesh2D(GhostOutputs[slot], new Mesh2D(verts.ToImmutable(), indices.ToImmutable()), surface);
                slot++;
            }
        }
    }

    private static void EmitHistoryGhosts(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        ImmutableArray<GeometrySample> history,
        Rect2 localRect,
        Point2 localCenter,
        Point2 curCenter,
        Vector2 curScale,
        Vector2 uvTL,
        Vector2 uvTR,
        Vector2 uvBR,
        Vector2 uvBL,
        double decay,
        double chromaShiftPx)
    {
        for (int h = history.Length - 1; h >= 0; h--)
        {
            var histGeom = history[h];
            if (histGeom.IsClipped)
                continue;

            Point2 histCenter = histGeom.MapPoint(localCenter);
            Vector2 histScale = histGeom.GetLocalScale(localCenter);
            double dx = histCenter.X - curCenter.X;
            double dy = histCenter.Y - curCenter.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double scaleDiff = Math.Abs(histScale.X - curScale.X) + Math.Abs(histScale.Y - curScale.Y);

            if (dist < 0.35 && scaleDiff < 0.008)
                continue;

            double ageFactor = Math.Pow(decay, h + 1);
            double baseAlpha = Math.Clamp(0.70 * ageFactor, 0.0, 1.0);
            if (baseAlpha <= 0.015)
                continue;

            Point2 pTL = histGeom.MapPoint(new Point2(localRect.Left, localRect.Top));
            Point2 pTR = histGeom.MapPoint(new Point2(localRect.Right, localRect.Top));
            Point2 pBR = histGeom.MapPoint(new Point2(localRect.Right, localRect.Bottom));
            Point2 pBL = histGeom.MapPoint(new Point2(localRect.Left, localRect.Bottom));

            double shift = chromaShiftPx * (0.55 + 0.45 * (h + 1) / Math.Max(1, history.Length));
            Vector2 cyanOffset = new(-shift, -shift * 0.25);
            Vector2 magentaOffset = new(shift, shift * 0.25);

            ColorRgba cyanTint = new(0.14, 0.94, 1.0, Math.Clamp(baseAlpha * 0.88, 0.0, 1.0));
            ColorRgba magentaTint = new(1.0, 0.20, 0.78, Math.Clamp(baseAlpha * 0.78, 0.0, 1.0));

            AddTexturedQuad(verts, indices, pTL, pTR, pBR, pBL, uvTL, uvTR, uvBR, uvBL, cyanOffset, cyanTint);
            AddTexturedQuad(verts, indices, pTL, pTR, pBR, pBL, uvTL, uvTR, uvBR, uvBL, magentaOffset, magentaTint);
        }
    }

    private static void AddTexturedQuad(
        ImmutableArray<Vertex2>.Builder verts,
        ImmutableArray<int>.Builder indices,
        Point2 pTL,
        Point2 pTR,
        Point2 pBR,
        Point2 pBL,
        Vector2 uvTL,
        Vector2 uvTR,
        Vector2 uvBR,
        Vector2 uvBL,
        Vector2 offset,
        ColorRgba color)
    {
        double w = pTR.X - pTL.X;
        double h = pBL.Y - pTL.Y;
        if (Math.Abs(w) < 0.05 && Math.Abs(h) < 0.05)
            return;

        int baseIndex = verts.Count;
        verts.Add(new Vertex2(new Vector2(pTL.X + offset.X, pTL.Y + offset.Y), uvTL, color));
        verts.Add(new Vertex2(new Vector2(pTR.X + offset.X, pTR.Y + offset.Y), uvTR, color));
        verts.Add(new Vertex2(new Vector2(pBR.X + offset.X, pBR.Y + offset.Y), uvBR, color));
        verts.Add(new Vertex2(new Vector2(pBL.X + offset.X, pBL.Y + offset.Y), uvBL, color));

        indices.Add(baseIndex);
        indices.Add(baseIndex + 1);
        indices.Add(baseIndex + 2);
        indices.Add(baseIndex);
        indices.Add(baseIndex + 2);
        indices.Add(baseIndex + 3);
    }

    private static Vector2 ToSurfaceUv(Point2 canvasPt, Rect2 bounds)
    {
        return new Vector2(
            (canvasPt.X - bounds.Left) / bounds.Width,
            (canvasPt.Y - bounds.Top) / bounds.Height);
    }

    private static bool IsLineExiting(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        return pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs;
    }

    private static int FindTokenGeometryIndex(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static Affine2 RotateScaleAt(double scale, double angleRad, Point2 pivot)
    {
        double s = Math.Max(0.05, scale);
        double cos = Math.Cos(angleRad) * s;
        double sin = Math.Sin(angleRad) * s;
        double tx = pivot.X - (cos * pivot.X - sin * pivot.Y);
        double ty = pivot.Y - (sin * pivot.X + cos * pivot.Y);
        return new Affine2(cos, sin, -sin, cos, tx, ty);
    }
}
