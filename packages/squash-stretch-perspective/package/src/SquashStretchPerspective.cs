using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SquashStretchPerspectiveData(
    double StretchTension,
    double SquashAmount,
    double PerspectiveTilt,
    string AnchorMode,
    double MotionSpeed,
    double CanvasScale,
    ImmutableArray<double> PivotXBuckets,
    ImmutableArray<GridWarp> WarpTable) : PreparedEffect;

/// <summary>
/// 透视仰倾与挤压拉伸（SDK 2.10 · GridWarp）：
/// 基于传统手绘动画 Squash & Stretch 原则，在 Declare 预建 4×4 梯形透视查表，
/// 实现起唱时底边稳固微宽、顶部弹性拉长后仰，回落期微幅压扁再回弹定格，热路径零分配。
/// </summary>
public sealed class SquashStretchPerspective : IPureKaraokeEffect<SquashStretchPerspectiveData>
{
    private const int GridCols = 4;
    private const int GridRows = 4;
    private const int NegativeSteps = 8;
    private const int PositiveSteps = 16;
    private const int TotalImpulseSteps = NegativeSteps + PositiveSteps + 1;

    private static readonly ImmutableArray<double> BasePivotBuckets =
    [
        24.0, 48.0, 72.0, 100.0, 134.0, 174.0, 220.0, 276.0, 340.0
    ];

    public SquashStretchPerspectiveData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double stretchTension = Math.Clamp(p.GetNumber("stretchTension"), 0.0, 0.65);
        double squashAmount = Math.Clamp(p.GetNumber("squashAmount"), 0.0, 0.40);
        double perspectiveTilt = Math.Clamp(p.GetNumber("perspectiveTilt"), 0.0, 0.50);
        string anchorMode = p.GetEnum("anchorMode");
        double motionSpeed = Math.Clamp(p.GetNumber("motionSpeed"), 0.4, 2.2);

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        bool centerAnchor = string.Equals(anchorMode, "center", StringComparison.Ordinal);

        double domLeft = -220.0 * canvasScale;
        double domTop = -300.0 * canvasScale;
        double domRight = 620.0 * canvasScale;
        double domBottom = 200.0 * canvasScale;
        Rect2 domain = new Rect2(domLeft, domTop, domRight, domBottom);

        double pivotY = centerAnchor ? -44.0 * canvasScale : 8.0 * canvasScale;
        double refSpanY = Math.Max(24.0, 96.0 * canvasScale);
        int vertCount = (GridCols + 1) * (GridRows + 1);

        var bucketsBuilder = ImmutableArray.CreateBuilder<double>(BasePivotBuckets.Length);
        for (int b = 0; b < BasePivotBuckets.Length; b++)
            bucketsBuilder.Add(BasePivotBuckets[b] * canvasScale);
        ImmutableArray<double> scaledBuckets = bucketsBuilder.MoveToImmutable();

        var tableBuilder = ImmutableArray.CreateBuilder<GridWarp>(scaledBuckets.Length * TotalImpulseSteps);

        for (int b = 0; b < scaledBuckets.Length; b++)
        {
            double pivotX = scaledBuckets[b];
            for (int si = 0; si < TotalImpulseSteps; si++)
            {
                int signedStep = si - NegativeSteps;
                double impulse = signedStep >= 0
                    ? signedStep / (double)PositiveSteps
                    : (signedStep / (double)NegativeSteps) * 0.45;

                double sy = impulse >= 0.0
                    ? 1.0 + stretchTension * impulse
                    : Math.Max(0.55, 1.0 + squashAmount * (impulse / 0.45));
                double sxBase = Math.Clamp(1.0 / Math.Sqrt(sy), 0.65, 1.45);

                var verts = ImmutableArray.CreateBuilder<Point2>(vertCount);
                for (int r = 0; r <= GridRows; r++)
                {
                    double v = r / (double)GridRows;
                    double syLocal = domTop + (domBottom - domTop) * v;
                    double hNorm = Math.Clamp((syLocal - pivotY) / refSpanY, -1.35, 0.45);
                    double topWeight = Math.Clamp(-hNorm, 0.0, 1.35);

                    double taper = perspectiveTilt * impulse * (0.30 - 0.85 * topWeight);
                    double rowScaleX = Math.Clamp(sxBase * (1.0 + taper), 0.45, 1.65);
                    double leanX = -perspectiveTilt * 9.0 * canvasScale * impulse * topWeight;

                    for (int c = 0; c <= GridCols; c++)
                    {
                        double u = c / (double)GridCols;
                        double sx = domLeft + (domRight - domLeft) * u;
                        double bowLift = -4.5 * canvasScale * stretchTension * Math.Max(0.0, impulse)
                            * Math.Sin(u * Math.PI) * topWeight;

                        double destX = pivotX + (sx - pivotX) * rowScaleX + leanX;
                        double destY = pivotY + (syLocal - pivotY) * sy + bowLift;
                        verts.Add(new Point2(destX, destY));
                    }
                }

                ImmutableArray<Point2> safeVerts = EnforceMonotonic(verts.MoveToImmutable(), GridCols, GridRows, canvasScale);
                tableBuilder.Add(new GridWarp(domain, GridCols, GridRows, safeVerts));
            }
        }

        return new SquashStretchPerspectiveData(
            stretchTension,
            squashAmount,
            perspectiveTilt,
            anchorMode,
            motionSpeed,
            canvasScale,
            scaledBuckets,
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, SquashStretchPerspectiveData data, TextOutput output)
    {
        if (data.StretchTension <= 1e-4 && data.SquashAmount <= 1e-4 && data.PerspectiveTilt <= 1e-4)
            return;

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

            long activeUs = Math.Clamp((long)Math.Round(tr.DurationUs / data.MotionSpeed), 260_000L, 780_000L);
            if (frame.TimeUs <= tr.StartUs || frame.TimeUs >= tr.StartUs + activeUs)
                continue;

            TokenGeometrySample? geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null
                || !geometry.BaseGeometry.CanTransformIndependently
                || geometry.BaseGeometry.InkBounds is null)
            {
                continue;
            }

            double p = Math.Clamp((frame.TimeUs - tr.StartUs) / (double)activeUs, 0.0, 1.0);
            double fade = 1.0 - SmoothStep(0.72, 1.0, p);
            double impulse = 1.48 * Math.Exp(-2.05 * p) * Math.Sin(p * Math.PI * 2.55) * fade;
            if (Math.Abs(impulse) <= 0.02)
                continue;

            int signedStep = impulse >= 0.0
                ? Math.Clamp((int)Math.Round(impulse * PositiveSteps), 0, PositiveSteps)
                : Math.Clamp((int)Math.Round((impulse / 0.45) * NegativeSteps), -NegativeSteps, 0);
            if (signedStep == 0)
                continue;

            Rect2 baseAdv = geometry.BaseGeometry.AdvanceBounds;
            Rect2 familyBounds = geometry.FamilyGeometry.InkBounds is { } fInk
                ? UnionRect(baseAdv, fInk)
                : baseAdv;

            int bucketIdx = FindClosestBucket(data.PivotXBuckets, familyBounds.Center.X);
            GridWarp warp = data.WarpTable[bucketIdx * TotalImpulseSteps + (signedStep + NegativeSteps)];
            Rect2 dom = warp.Domain;
            double pad = 20.0 * data.CanvasScale;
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
                double sy = impulse >= 0.0
                    ? 1.0 + data.StretchTension * impulse
                    : Math.Max(0.55, 1.0 + data.SquashAmount * (impulse / 0.45));
                double sx = Math.Clamp(1.0 / Math.Sqrt(sy), 0.65, 1.45);
                Point2 pivot = string.Equals(data.AnchorMode, "center", StringComparison.Ordinal)
                    ? familyBounds.Center
                    : new Point2(familyBounds.Center.X, Math.Max(geometry.BaseGeometry.Baseline.Y, familyBounds.Bottom));
                output.AppendTransform(
                    token.WithRuby,
                    new Affine2(sx, 0.0, 0.0, sy, pivot.X * (1.0 - sx), pivot.Y * (1.0 - sy)));
            }
        }
    }

    private static int FindClosestBucket(ImmutableArray<double> buckets, double targetX)
    {
        int bestIdx = 0;
        double bestDist = Math.Abs(targetX - buckets[0]);
        for (int i = 1; i < buckets.Length; i++)
        {
            double d = Math.Abs(targetX - buckets[i]);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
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

    private static Rect2 UnionRect(Rect2 a, Rect2 b)
        => new Rect2(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / Math.Max(1e-6, edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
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
