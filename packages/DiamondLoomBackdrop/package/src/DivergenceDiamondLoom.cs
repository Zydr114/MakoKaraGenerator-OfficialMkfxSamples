using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LineLoomMeta(
    bool IsChorus,
    ColorRgba Primary,
    ColorRgba Secondary,
    int Side);

public sealed record DivergenceDiamondLoomData(
    VectorHandle TileVector,
    VectorHandle FrameVector,
    MediaQueryId BandQueryId,
    double PortalScale,
    double ChainOpacity,
    bool ShowDotMatrix,
    double AdaptiveContrast,
    long EnterDurationUs,
    long ExitDurationUs,
    ColorRgba PrimaryFallback,
    ColorRgba SecondaryFallback,
    ImmutableDictionary<LineId, LineLoomMeta> LineMetas) : PreparedEffect;

public sealed class DivergenceDiamondLoom : IPureVisualEffect<DivergenceDiamondLoomData>
{
    private const double DegToRad = Math.PI / 180.0;
    private static readonly OutputId DiamondsOut = new("diamonds");
    private static readonly OutputId LinesOut = new("lines");
    private static readonly OutputId DotsOut = new("dots");

    public DivergenceDiamondLoomData Declare(DeclareContext source)
    {
        VectorHandle tileVec = source.Resources.GetVector("diamond-fill");
        VectorHandle frameVec = source.Resources.GetVector("diamond-frame");
        MediaQueryId bandQuery = source.Media.GetId("lyricBand");

        ColorRgba primaryFb = source.Parameters.GetColor("primaryFallback");
        ColorRgba secondaryFb = source.Parameters.GetColor("secondaryFallback");

        var performerOrder = ImmutableDictionary.CreateBuilder<PerformerId, int>();
        var performers = source.Content.Performers;
        for (int i = 0; i < performers.Length; i++)
        {
            if (!performerOrder.ContainsKey(performers[i].Id))
                performerOrder.Add(performers[i].Id, performers[i].SourceOrder);
        }
        var orderMap = performerOrder.ToImmutable();

        var lineBuilder = ImmutableDictionary.CreateBuilder<LineId, LineLoomMeta>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.HasPerformers)
            {
                var cols = line.PerformerColors;
                ColorRgba p = PerformerPalette.PrimaryOr(cols, primaryFb);
                ColorRgba s = line.IsChorus ? PerformerPalette.Pick(cols, -1, secondaryFb) : p;
                PerformerId pid = line.PerformerIds[0];
                int ord = orderMap.ContainsKey(pid) ? orderMap[pid] : 0;
                int side = line.IsChorus ? 0 : ((ord & 1) == 0 ? -1 : 1);
                lineBuilder[line.Id] = new LineLoomMeta(line.IsChorus, p, s, side);
            }
            else
            {
                int mod = line.SourceOrder % 3;
                if (mod == 0)
                    lineBuilder[line.Id] = new LineLoomMeta(false, primaryFb, secondaryFb, -1);
                else if (mod == 1)
                    lineBuilder[line.Id] = new LineLoomMeta(false, secondaryFb, primaryFb, 1);
                else
                    lineBuilder[line.Id] = new LineLoomMeta(true, primaryFb, secondaryFb, 0);
            }
        }

        return new DivergenceDiamondLoomData(
            tileVec,
            frameVec,
            bandQuery,
            source.Parameters.GetNumber("portalScale"),
            source.Parameters.GetNumber("chainOpacity"),
            source.Parameters.GetBoolean("showDotMatrix"),
            source.Parameters.GetNumber("adaptiveContrast"),
            Math.Max(100_000L, source.Parameters.GetDuration("enterDuration")),
            Math.Max(100_000L, source.Parameters.GetDuration("exitDuration")),
            primaryFb,
            secondaryFb,
            lineBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(DiamondsOut, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(LinesOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText, VisualResourceKind.None),
                new VisualOutputDeclaration(DotsOut, VisualPrimitiveKind.Dots, OverlayLayer.BehindText, VisualResourceKind.None),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DivergenceDiamondLoomData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, DivergenceDiamondLoomData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;

        var paths = ImmutableArray.CreateBuilder<VectorVisual>();
        var segments = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();

        if (lines.Length == 0)
        {
            output.DrawPaths(DiamondsOut, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
            output.DrawSegments(LinesOut, ImmutableArray<Segment>.Empty, OverlayLayer.BehindText);
            output.DrawDots(DotsOut, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
            return;
        }

        double canvasW = frame.CanvasSize.X;
        double canvasH = frame.CanvasSize.Y;

        for (int li = 0; li < lines.Length; li++)
        {
            var lineGeom = lines[li];
            var lineTarget = lineGeom.Target;
            var pres = frame.Indexes.Presentations.Get(lineTarget.BindingId);

            long revealUs = pres?.RevealTimeUs ?? 0L;
            double enterU = Math.Clamp((frame.TimeUs - revealUs) / (double)data.EnterDurationUs, 0.0, 1.0);
            double enterEase = Curves.EaseOut(enterU);

            bool isExiting = false;
            double exitU = 0.0;
            if (pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
            {
                isExiting = true;
                exitU = Math.Clamp((frame.TimeUs - hideUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                if (exitU >= 1.0)
                    continue;
            }
            double exitEase = Curves.EaseOut(exitU);

            // Global visibility envelope: 1.0 during hold (pure static between enter and exit!)
            double globalAlpha = isExiting ? (1.0 - exitEase) : enterEase;
            if (globalAlpha <= 0.005)
                continue;

            var meta = data.LineMetas.ContainsKey(lineTarget.LineId)
                ? data.LineMetas[lineTarget.LineId]
                : new LineLoomMeta(false, data.PrimaryFallback, data.SecondaryFallback, -1);

            // Strictly use line's base AdvanceBounds so per-token animations never move or resize the loom.
            Rect2 adv = lineGeom.BaseGeometry.AdvanceBounds;
            Point2 c0 = lineGeom.BaseGeometry.MapPoint(new Point2(adv.Left, adv.Top));
            Point2 c1 = lineGeom.BaseGeometry.MapPoint(new Point2(adv.Right, adv.Top));
            Point2 c2 = lineGeom.BaseGeometry.MapPoint(new Point2(adv.Right, adv.Bottom));
            Point2 c3 = lineGeom.BaseGeometry.MapPoint(new Point2(adv.Left, adv.Bottom));

            double minX = Math.Min(Math.Min(c0.X, c1.X), Math.Min(c2.X, c3.X));
            double maxX = Math.Max(Math.Max(c0.X, c1.X), Math.Max(c2.X, c3.X));
            double minY = Math.Min(Math.Min(c0.Y, c1.Y), Math.Min(c2.Y, c3.Y));
            double maxY = Math.Max(Math.Max(c0.Y, c1.Y), Math.Max(c2.Y, c3.Y));

            if (double.IsNaN(minX) || double.IsInfinity(minX) || maxX <= minX)
            {
                Point2 fallbackCenter = lineGeom.BaseGeometry.MapPoint(adv.Center);
                minX = fallbackCenter.X - 240.0;
                maxX = fallbackCenter.X + 240.0;
                minY = fallbackCenter.Y - 52.0;
                maxY = fallbackCenter.Y + 52.0;
            }

            double lineW = Math.Max(140.0, maxX - minX);
            double lineH = Math.Max(72.0, maxY - minY);
            Point2 center = new((minX + maxX) * 0.5, (minY + maxY) * 0.5);

            // Sample background luminance for dark/bright MV contrast adaptation
            double bgLum = 0.14;
            double rectL = Math.Clamp(minX - 40.0, 0.0, Math.Max(0.0, canvasW - 2.0));
            double rectT = Math.Clamp(minY - 40.0, 0.0, Math.Max(0.0, canvasH - 2.0));
            double rectR = Math.Clamp(maxX + 40.0, rectL + 1.0, canvasW);
            double rectB = Math.Clamp(maxY + 40.0, rectT + 1.0, canvasH);
            if (rectR > rectL && rectB > rectT)
            {
                var mediaSample = frame.Media.Sample(data.BandQueryId, new Rect2(rectL, rectT, rectR, rectB), frame.TimeUs);
                if (mediaSample.Input.State == MediaInputState.Available && mediaSample.CanvasValues is { } cv)
                {
                    bgLum = Math.Clamp(cv.MeanPremulY, 0.0, 1.0);
                }
            }

            double brightFactor = Math.Clamp((bgLum - 0.35) / 0.45, 0.0, 1.0) * data.AdaptiveContrast;

            // 1. Overlapping horizontal diamond chain: bloom center-out on enter, shrink center-out on exit, static during hold
            if (data.ChainOpacity > 0.01)
            {
                int tileCount = Math.Clamp((int)Math.Round(lineW / (lineH * 0.88)) + 2, 5, 13);
                double baseTileSize = Math.Max(84.0, lineH * 1.44);
                double spanStart = center.X - lineW * 0.52;
                double stepX = tileCount > 1 ? (lineW * 1.04) / (tileCount - 1) : 0.0;

                for (int k = 0; k < tileCount; k++)
                {
                    double u = tileCount > 1 ? k / (double)(tileCount - 1) : 0.5;
                    double distFromCenter = Math.Abs(u - 0.5) * 2.0; // 0 at center, 1 at edges
                    double tx = spanStart + k * stepX;
                    double ty = center.Y;

                    double localFactor;
                    if (isExiting)
                    {
                        double delay = (1.0 - distFromCenter) * 0.36;
                        double localU = Math.Clamp((exitU - delay) / (1.0 - delay), 0.0, 1.0);
                        localFactor = 1.0 - Curves.EaseOut(localU);
                    }
                    else if (enterU < 1.0)
                    {
                        double delay = distFromCenter * 0.40;
                        double localU = Math.Clamp((enterU - delay) / (1.0 - delay), 0.0, 1.0);
                        localFactor = Curves.EaseOut(localU);
                    }
                    else
                    {
                        localFactor = 1.0;
                    }

                    if (localFactor <= 0.01)
                        continue;

                    double edgeFalloff = 0.72 + 0.28 * Math.Sin(u * Math.PI);
                    double tileAlpha = Math.Clamp(
                        data.ChainOpacity * edgeFalloff * (1.0 + brightFactor * 0.38) * localFactor,
                        0.0,
                        0.92);

                    ColorRgba tileCol = meta.IsChorus
                        ? LerpColor(meta.Primary, meta.Secondary, u, tileAlpha)
                        : WithAlpha(meta.Primary, tileAlpha);

                    double tileScale = Math.Max(0.08, 0.14 + 0.86 * localFactor);
                    double tileSize = baseTileSize * tileScale;
                    paths.Add(new VectorVisual(
                        data.TileVector,
                        BuildCenteredAffine(new Point2(tx, ty), tileSize, tileSize, 0.0),
                        tileCol));
                }
            }

            // 2. Nested wireframe diamond portal: zoom + slight settle turn on enter, expand-fade on exit, static during hold
            double portalBase = Math.Max(lineH * 2.55, 220.0) * data.PortalScale;
            double portalScaleFactor = isExiting
                ? (1.0 + 0.18 * exitEase)
                : (0.62 + 0.38 * enterEase);
            double portalRotA = isExiting
                ? (meta.Side * 8.0 * exitEase * DegToRad)
                : (meta.Side * -14.0 * (1.0 - enterEase) * DegToRad);
            double frameAlpha = Math.Clamp((0.80 - brightFactor * 0.18) * globalAlpha, 0.0, 1.0);

            paths.Add(new VectorVisual(
                data.FrameVector,
                BuildCenteredAffine(center, portalBase * portalScaleFactor, portalBase * portalScaleFactor, portalRotA),
                WithAlpha(meta.Primary, frameAlpha)));

            if (meta.IsChorus)
            {
                double portalB = portalBase * 1.18 * (isExiting ? (1.0 + 0.24 * exitEase) : (0.58 + 0.42 * enterEase));
                double rotB = 0.08 + (isExiting ? (-10.0 * exitEase * DegToRad) : (16.0 * (1.0 - enterEase) * DegToRad));
                paths.Add(new VectorVisual(
                    data.FrameVector,
                    BuildCenteredAffine(center, portalB, portalB, rotB),
                    WithAlpha(meta.Secondary, frameAlpha * 0.85)));
            }

            // 3. Hairline horizontal guide rays & brackets: extend outward on enter, retract inward on exit
            double rayExtent = isExiting ? (1.0 - exitEase) : enterEase;
            double rayPad = 114.0 * rayExtent;
            double rayAlpha = Math.Clamp(0.68 * globalAlpha, 0.0, 1.0);
            if (rayPad > 2.0 && rayAlpha > 0.01)
            {
                double leftX = center.X - lineW * 0.5 - rayPad;
                double rightX = center.X + lineW * 0.5 + rayPad;
                ColorRgba rayColL = WithAlpha(meta.Primary, rayAlpha);
                ColorRgba rayColR = WithAlpha(meta.IsChorus ? meta.Secondary : meta.Primary, rayAlpha);

                segments.Add(new Segment(new Point2(leftX, center.Y), new Point2(center.X - lineW * 0.5 - 16.0, center.Y), 1.8, rayColL));
                segments.Add(new Segment(new Point2(center.X + lineW * 0.5 + 16.0, center.Y), new Point2(rightX, center.Y), 1.8, rayColR));

                double bracketLen = 68.0 * rayExtent;
                double bracketYTop = center.Y - lineH * 0.66;
                double bracketYBot = center.Y + lineH * 0.66;
                if (bracketLen > 2.0)
                {
                    segments.Add(new Segment(new Point2(leftX + 18.0, bracketYTop), new Point2(leftX + 18.0 + bracketLen, bracketYTop), 1.3, WithAlpha(meta.Primary, rayAlpha * 0.65)));
                    segments.Add(new Segment(new Point2(rightX - 18.0 - bracketLen, bracketYBot), new Point2(rightX - 18.0, bracketYBot), 1.3, WithAlpha(meta.IsChorus ? meta.Secondary : meta.Primary, rayAlpha * 0.65)));
                }
            }

            // 4. Flanking pixel dot matrices: column-fade on enter/exit, static during hold
            if (data.ShowDotMatrix)
            {
                const int cols = 6;
                const int rows = 4;
                double spacing = 12.0;
                double gridW = (cols - 1) * spacing;
                double gridH = (rows - 1) * spacing;

                double fullRayPad = 114.0;
                double leftGridX = center.X - lineW * 0.5 - fullRayPad * 0.86 - gridW;
                double rightGridX = center.X + lineW * 0.5 + fullRayPad * 0.86;
                double leftGridY = center.Y - gridH - 18.0;
                double rightGridY = center.Y + 18.0;

                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        double colFrac = c / (double)(cols - 1);
                        double dotEnvL;
                        double dotEnvR;
                        if (isExiting)
                        {
                            dotEnvL = 1.0 - Curves.EaseOut(Math.Clamp((exitU - colFrac * 0.35) / 0.65, 0.0, 1.0));
                            dotEnvR = 1.0 - Curves.EaseOut(Math.Clamp((exitU - (1.0 - colFrac) * 0.35) / 0.65, 0.0, 1.0));
                        }
                        else if (enterU < 1.0)
                        {
                            dotEnvL = Curves.EaseOut(Math.Clamp((enterU - (1.0 - colFrac) * 0.38) / 0.62, 0.0, 1.0));
                            dotEnvR = Curves.EaseOut(Math.Clamp((enterU - colFrac * 0.38) / 0.62, 0.0, 1.0));
                        }
                        else
                        {
                            dotEnvL = 1.0;
                            dotEnvR = 1.0;
                        }

                        if (dotEnvL > 0.01)
                        {
                            double fadeL = (0.35 + 0.55 * colFrac) * dotEnvL;
                            dots.Add(new Dot(
                                new Point2(leftGridX + c * spacing, leftGridY + r * spacing),
                                2.4,
                                WithAlpha(meta.Primary, fadeL)));
                        }

                        if (dotEnvR > 0.01)
                        {
                            double fadeR = (0.35 + 0.55 * (1.0 - colFrac)) * dotEnvR;
                            dots.Add(new Dot(
                                new Point2(rightGridX + c * spacing, rightGridY + r * spacing),
                                2.4,
                                WithAlpha(meta.IsChorus ? meta.Secondary : meta.Primary, fadeR)));
                        }
                    }
                }
            }
        }

        output.DrawPaths(DiamondsOut, paths.Count == 0 ? ImmutableArray<VectorVisual>.Empty : paths.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(LinesOut, segments.Count == 0 ? ImmutableArray<Segment>.Empty : segments.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(DotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.BehindText);
    }

    private static Affine2 BuildCenteredAffine(Point2 center, double width, double height, double rotRad)
    {
        double sx = Math.Max(0.05, width);
        double sy = Math.Max(0.05, height);
        double cos = Math.Cos(rotRad);
        double sin = Math.Sin(rotRad);
        double a = sx * cos;
        double b = sx * sin;
        double c = -sy * sin;
        double d = sy * cos;
        double tx = center.X - (a * 0.5 + c * 0.5);
        double ty = center.Y - (b * 0.5 + d * 0.5);
        return new Affine2(a, b, c, d, tx, ty);
    }

    private static ColorRgba WithAlpha(ColorRgba c, double alpha)
        => new(c.Red, c.Green, c.Blue, Math.Clamp(alpha, 0.0, 1.0));

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * k, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * k, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * k, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }
}
