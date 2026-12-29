using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct ArchLensCursor(
    bool Valid,
    Point2 WorldPos,
    double DirX,
    double DirY,
    double RefCharSize,
    double Envelope);

public sealed record ArchLensWarpData(
    double LensScale,
    double DomeLiftPx,
    double LensRadiusChars,
    int GridCols,
    int GridRows,
    double Smoothness,
    double CanvasScale,
    double MinLensLocalX,
    double StepLensLocalX,
    ImmutableArray<GridWarp> WarpTable) : PreparedEffect;

/// <summary>
/// 唱字凸镜网格形变（SDK 2.10）：
/// 在 Declare 预建 8×4（可选 12×6 / 6×3）正交拓扑网格与多相位凸镜查表，随播放头平滑掠过形成隐形放大凸镜与柔和球面凸起，
/// 严格保证网格正向非退化且热路径零分配，入场前与 ExitReplica 退场期完全透传。
/// </summary>
public sealed class ArchLensWarp : IPureKaraokeEffect<ArchLensWarpData>
{
    private const int PosSteps = 49;
    private const int StrengthSteps = 10;

    public ArchLensWarpData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double lensScale = Math.Clamp(p.GetNumber("lensScale"), 1.0, 1.85);
        double domeLiftPx = Math.Clamp(p.GetNumber("domeLiftPx"), 0.0, 24.0);
        double lensRadiusChars = Math.Clamp(p.GetNumber("lensRadiusChars"), 0.5, 2.5);
        string density = p.GetEnum("gridDensity");
        double smoothness = Math.Clamp(p.GetNumber("smoothness"), 0.1, 1.0);

        int cols = density switch
        {
            "12x6" => 12,
            "6x3" => 6,
            _ => 8,
        };
        int rows = density switch
        {
            "12x6" => 6,
            "6x3" => 3,
            _ => 4,
        };

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double minLensLocalX = -160.0 * canvasScale;
        double maxLensLocalX = 480.0 * canvasScale;
        double stepLensLocalX = (maxLensLocalX - minLensLocalX) / (PosSteps - 1);

        double domLeft = -240.0 * canvasScale;
        double domTop = -300.0 * canvasScale;
        double domRight = 640.0 * canvasScale;
        double domBottom = 200.0 * canvasScale;
        Rect2 domain = new Rect2(domLeft, domTop, domRight, domBottom);

        double lensCenterY = -46.0 * canvasScale;
        double refRadiusPx = Math.Max(42.0, 96.0 * canvasScale * lensRadiusChars);
        double sigma = Math.Max(36.0, refRadiusPx * 0.72);
        double invTwoSigmaSq = 1.0 / (2.0 * sigma * sigma);
        double maxExpand = lensScale - 1.0;
        double maxLift = Math.Min(domeLiftPx * canvasScale, sigma * 0.58);

        int vertCount = (cols + 1) * (rows + 1);
        var tableBuilder = ImmutableArray.CreateBuilder<GridWarp>(PosSteps * StrengthSteps);

        for (int s = 1; s <= StrengthSteps; s++)
        {
            double strength = s / (double)StrengthSteps;
            double expandStr = maxExpand * strength;
            double liftStr = maxLift * strength;

            for (int pxIdx = 0; pxIdx < PosSteps; pxIdx++)
            {
                double lensX = minLensLocalX + pxIdx * stepLensLocalX;
                var verts = ImmutableArray.CreateBuilder<Point2>(vertCount);

                for (int r = 0; r <= rows; r++)
                {
                    double v = r / (double)rows;
                    double sy = domTop + (domBottom - domTop) * v;
                    for (int c = 0; c <= cols; c++)
                    {
                        double u = c / (double)cols;
                        double sx = domLeft + (domRight - domLeft) * u;

                        double dx = sx - lensX;
                        double dy = sy - lensCenterY;
                        double distSq = dx * dx + (dy * 0.88) * (dy * 0.88);
                        double arg = distSq * invTwoSigmaSq;
                        double w = arg > 18.0 ? 0.0 : Math.Exp(-arg);

                        // Smoothly taper displacement near domain boundary so boundary remains well-formed
                        double edgeTaperX = Math.Clamp(Math.Min(u, 1.0 - u) * 5.0, 0.0, 1.0);
                        double edgeTaperY = Math.Clamp(Math.Min(v, 1.0 - v) * 4.0, 0.0, 1.0);
                        double edgeTaper = edgeTaperX * edgeTaperY;

                        double k = expandStr * w * edgeTaper;
                        double kx = k * 0.72;
                        double destX = sx + dx * kx;
                        double destY = sy + dy * k - liftStr * w * edgeTaper;
                        verts.Add(new Point2(destX, destY));
                    }
                }

                ImmutableArray<Point2> safeVerts = EnforceMonotonic(verts.MoveToImmutable(), cols, rows, canvasScale);
                tableBuilder.Add(new GridWarp(domain, cols, rows, safeVerts));
            }
        }

        return new ArchLensWarpData(
            lensScale,
            domeLiftPx,
            lensRadiusChars,
            cols,
            rows,
            smoothness,
            canvasScale,
            minLensLocalX,
            stepLensLocalX,
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, ArchLensWarpData data, TextOutput output)
    {
        bool hasScale = Math.Abs(data.LensScale - 1.0) > 1e-4;
        bool hasLift = data.DomeLiftPx > 1e-3;
        if (!hasScale && !hasLift)
            return;

        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        if (tokens.Length == 0 || geometries.Length == 0)
            return;

        bool hasCachedLine = false;
        BindingId cachedBindingId = default;
        ArchLensCursor cachedCursor = default;

        for (int t = 0; t < tokens.Length; t++)
        {
            var token = tokens[t];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;

            if (!hasCachedLine || cachedBindingId != token.BindingId)
            {
                cachedBindingId = token.BindingId;
                cachedCursor = ResolveLineLensCursor(tokens, geometries, token.BindingId, frame.TimeUs, data.Smoothness);
                hasCachedLine = true;
            }

            if (!cachedCursor.Valid || cachedCursor.Envelope <= 0.001)
                continue;

            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null
                || !geometry.BaseGeometry.CanTransformIndependently
                || geometry.BaseGeometry.InkBounds is null)
            {
                continue;
            }

            Rect2 baseAdv = geometry.BaseGeometry.AdvanceBounds;
            Rect2 familyBounds = geometry.FamilyGeometry.InkBounds is { } fInk
                ? UnionRect(baseAdv, fInk)
                : baseAdv;

            Affine2 worldMat = geometry.FamilyGeometry.BaseWorldMatrix;
            Point2 worldCenter = worldMat.Map(familyBounds.Center);

            double lensRadiusPx = Math.Max(42.0, cachedCursor.RefCharSize * data.LensRadiusChars);
            double cDx = worldCenter.X - cachedCursor.WorldPos.X;
            double cDy = worldCenter.Y - cachedCursor.WorldPos.Y;
            double maxDist = lensRadiusPx * 2.8 + baseAdv.Width;
            if (cDx * cDx + cDy * cDy > maxDist * maxDist)
                continue;

            double sigma = Math.Max(36.0, lensRadiusPx * 0.72);
            double centerWeight = Math.Exp(-(cDx * cDx + cDy * cDy) / (2.0 * sigma * sigma)) * cachedCursor.Envelope;
            if (centerWeight <= 0.05)
                continue;

            // Map lens world center into token local space
            Point2 localLens = MapInverseOrFallback(worldMat, cachedCursor.WorldPos, familyBounds.Center);
            int posIdx = Math.Clamp(
                (int)Math.Round((localLens.X - data.MinLensLocalX) / data.StepLensLocalX),
                0,
                PosSteps - 1);

            int strengthIdx = Math.Clamp(
                (int)Math.Round(cachedCursor.Envelope * StrengthSteps) - 1,
                0,
                StrengthSteps - 1);

            GridWarp warp = data.WarpTable[strengthIdx * PosSteps + posIdx];
            Rect2 dom = warp.Domain;
            double pad = 24.0 * data.CanvasScale;
            bool insideDomain =
                Math.Min(familyBounds.Left, baseAdv.Left) > dom.Left + pad &&
                Math.Max(familyBounds.Right, baseAdv.Right) < dom.Right - pad &&
                Math.Min(familyBounds.Top, baseAdv.Top) > dom.Top + pad &&
                Math.Max(familyBounds.Bottom, baseAdv.Bottom) < dom.Bottom - pad;

            if (insideDomain && !warp.IsIdentity)
            {
                output.SetWarp(token.WithRuby, warp);
            }
            else
            {
                double s = Math.Max(0.05, 1.0 + (data.LensScale - 1.0) * centerWeight);
                double lift = -Math.Min(data.DomeLiftPx, 24.0) * centerWeight;
                output.AppendTransform(
                    token.WithRuby,
                    Affine2.Translation(0.0, lift).Compose(Affine2.ScaleAt(s, baseAdv.Center)));
            }
        }
    }

    private static ImmutableArray<Point2> EnforceMonotonic(ImmutableArray<Point2> src, int cols, int rows, double scale)
    {
        double minStep = Math.Max(1.0, 2.0 * scale);
        int count = src.Length;
        var buf = ImmutableArray.CreateBuilder<Point2>(count);
        for (int i = 0; i < count; i++)
            buf.Add(src[i]);

        int stride = cols + 1;
        for (int r = 0; r <= rows; r++)
        {
            for (int c = 1; c <= cols; c++)
            {
                int idx = r * stride + c;
                int prev = idx - 1;
                if (buf[idx].X <= buf[prev].X + minStep)
                    buf[idx] = new Point2(buf[prev].X + minStep, buf[idx].Y);
            }
        }

        for (int c = 0; c <= cols; c++)
        {
            for (int r = 1; r <= rows; r++)
            {
                int idx = r * stride + c;
                int prev = idx - stride;
                if (buf[idx].Y <= buf[prev].Y + minStep)
                    buf[idx] = new Point2(buf[idx].X, buf[prev].Y + minStep);
            }
        }

        return buf.MoveToImmutable();
    }

    private static ArchLensCursor ResolveLineLensCursor(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        long timeUs,
        double smoothness)
    {
        bool hasAny = false;
        long lineStartUs = long.MaxValue;
        long lineEndUs = long.MinValue;

        Point2 firstCenter = default;
        Point2 lastCenter = default;
        Point2 firstStartPt = default;
        Point2 lastEndPt = default;
        double refHeightSum = 0.0;
        int refCount = 0;

        bool foundCurrent = false;
        Point2 currentPos = default;

        bool hasPrev = false;
        long prevEndUs = long.MinValue;
        Point2 prevEndPos = default;

        bool hasNext = false;
        long nextStartUs = long.MaxValue;
        Point2 nextStartPos = default;

        for (int i = 0; i < tokens.Length; i++)
        {
            var tk = tokens[i];
            if (tk.BindingId != bindingId)
                continue;

            var perf = tk.Performance;
            if (perf.ProgressSource is not (ProgressSource.Token or ProgressSource.RubySegment)
                || perf.TimeRange is not { IsValid: true } tr)
            {
                continue;
            }

            TokenGeometrySample? g = FindGeometry(geometries, tk.WithRuby);
            if (g is null)
                continue;

            var baseGeom = g.BaseGeometry;
            Rect2 adv = baseGeom.AdvanceBounds;
            Affine2 worldMat = baseGeom.BaseWorldMatrix;

            Point2 startLocal = g.ProgressPath is { } pathS
                ? pathS.At(0.0, CursorAnchorMode.AdvanceCenter)
                : new Point2(adv.Left, adv.Center.Y);
            Point2 endLocal = g.ProgressPath is { } pathE
                ? pathE.At(1.0, CursorAnchorMode.AdvanceCenter)
                : new Point2(adv.Right, adv.Center.Y);

            Point2 startWorld = worldMat.Map(startLocal);
            Point2 endWorld = worldMat.Map(endLocal);
            Point2 centerWorld = worldMat.Map(adv.Center);

            if (!hasAny || tr.StartUs < lineStartUs)
            {
                lineStartUs = tr.StartUs;
                firstCenter = centerWorld;
                firstStartPt = startWorld;
            }
            if (!hasAny || tr.EndUs > lineEndUs)
            {
                lineEndUs = tr.EndUs;
                lastCenter = centerWorld;
                lastEndPt = endWorld;
            }
            hasAny = true;

            if (adv.Height > 1.0)
            {
                Point2 topW = worldMat.Map(new Point2(adv.Center.X, adv.Top));
                Point2 botW = worldMat.Map(new Point2(adv.Center.X, adv.Bottom));
                double dhx = botW.X - topW.X;
                double dhy = botW.Y - topW.Y;
                double worldH = Math.Sqrt(dhx * dhx + dhy * dhy);
                if (worldH > 1.0)
                {
                    refHeightSum += worldH;
                    refCount++;
                }
            }

            if (perf.IsCurrent && perf.Progress is { } progress)
            {
                double clampedP = Math.Clamp(progress, 0.0, 1.0);
                Point2 curLocal = g.ProgressPath is { } pathC
                    ? pathC.At(clampedP, CursorAnchorMode.AdvanceCenter)
                    : new Point2(adv.Left + adv.Width * clampedP, adv.Center.Y);
                currentPos = worldMat.Map(curLocal);
                foundCurrent = true;
            }
            else if (tr.EndUs <= timeUs)
            {
                if (!hasPrev || tr.EndUs > prevEndUs)
                {
                    hasPrev = true;
                    prevEndUs = tr.EndUs;
                    prevEndPos = endWorld;
                }
            }
            else if (tr.StartUs > timeUs)
            {
                if (!hasNext || tr.StartUs < nextStartUs)
                {
                    hasNext = true;
                    nextStartUs = tr.StartUs;
                    nextStartPos = startWorld;
                }
            }
        }

        if (!hasAny)
            return default;

        double axisDx = lastCenter.X - firstCenter.X;
        double axisDy = lastCenter.Y - firstCenter.Y;
        double axisLen = Math.Sqrt(axisDx * axisDx + axisDy * axisDy);
        double dirX = axisLen > 1.0 ? axisDx / axisLen : 1.0;
        double dirY = axisLen > 1.0 ? axisDy / axisLen : 0.0;

        double refCharSize = refCount > 0 ? (refHeightSum / refCount) * 0.95 : 88.0;
        long preWarmUs = (long)Math.Round(100_000.0 + 140_000.0 * smoothness);
        long releaseUs = (long)Math.Round(160_000.0 + 260_000.0 * smoothness);

        if (timeUs < lineStartUs)
        {
            long beforeStart = lineStartUs - timeUs;
            if (beforeStart >= preWarmUs)
                return default;
            double preU = 1.0 - Math.Clamp(beforeStart / (double)preWarmUs, 0.0, 1.0);
            return new ArchLensCursor(true, firstStartPt, dirX, dirY, refCharSize, SmoothStep(preU));
        }

        if (timeUs >= lineEndUs)
        {
            long afterEnd = timeUs - lineEndUs;
            if (afterEnd >= releaseUs)
                return default;
            double outU = Math.Clamp(afterEnd / (double)releaseUs, 0.0, 1.0);
            return new ArchLensCursor(true, lastEndPt, dirX, dirY, refCharSize, 1.0 - SmoothStep(outU));
        }

        double lineInEnv = (timeUs - lineStartUs) < 90_000L
            ? SmoothStep(Math.Clamp((timeUs - lineStartUs) / 90_000.0, 0.0, 1.0))
            : 1.0;

        if (foundCurrent)
            return new ArchLensCursor(true, currentPos, dirX, dirY, refCharSize, lineInEnv);

        if (hasPrev && hasNext)
        {
            long gap = Math.Max(1L, nextStartUs - prevEndUs);
            double u = Math.Clamp((timeUs - prevEndUs) / (double)gap, 0.0, 1.0);
            Point2 interpPos = new Point2(
                prevEndPos.X + (nextStartPos.X - prevEndPos.X) * u,
                prevEndPos.Y + (nextStartPos.Y - prevEndPos.Y) * u);

            double gapEnv = 1.0;
            if (gap > releaseUs)
            {
                long sincePrev = timeUs - prevEndUs;
                long untilNext = nextStartUs - timeUs;
                double decayPart = sincePrev < releaseUs ? 1.0 - SmoothStep(sincePrev / (double)releaseUs) : 0.0;
                double wakePart = untilNext < preWarmUs ? SmoothStep(1.0 - untilNext / (double)preWarmUs) : 0.0;
                gapEnv = Math.Max(decayPart, wakePart);
                if (gapEnv <= 0.001)
                    return default;
            }
            return new ArchLensCursor(true, interpPos, dirX, dirY, refCharSize, lineInEnv * gapEnv);
        }

        if (hasPrev)
            return new ArchLensCursor(true, prevEndPos, dirX, dirY, refCharSize, lineInEnv);

        return new ArchLensCursor(true, firstStartPt, dirX, dirY, refCharSize, lineInEnv);
    }

    private static Point2 MapInverseOrFallback(Affine2 matrix, Point2 worldPoint, Point2 fallback)
    {
        double det = matrix.A * matrix.D - matrix.B * matrix.C;
        if (Math.Abs(det) <= 1e-9 || !double.IsFinite(det))
            return fallback;

        double dx = worldPoint.X - matrix.Tx;
        double dy = worldPoint.Y - matrix.Ty;
        double lx = (matrix.D * dx - matrix.C * dy) / det;
        double ly = (-matrix.B * dx + matrix.A * dy) / det;
        return double.IsFinite(lx) && double.IsFinite(ly)
            ? new Point2(lx, ly)
            : fallback;
    }

    private static Rect2 UnionRect(Rect2 a, Rect2 b)
        => new Rect2(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));

    private static double SmoothStep(double u)
    {
        double c = Math.Clamp(u, 0.0, 1.0);
        return c * c * (3.0 - 2.0 * c);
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
