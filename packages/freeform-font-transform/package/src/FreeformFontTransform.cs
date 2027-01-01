using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 任意自由字形变换 · Freeform Font Transform
public sealed record FreeformTransformData(
    double ScaleX,
    double ScaleY,
    double SkewXDeg,
    double SkewYDeg,
    double RotateDeg,
    double TrackingPx,
    double SingBoost,
    bool UseFamilyMode) : PreparedEffect;

public sealed class FreeformFontTransform : IPureKaraokeEffect<FreeformTransformData>
{
    public FreeformTransformData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new FreeformTransformData(
            Math.Clamp(p.GetNumber("scaleX"), 0.05, 4.0),
            Math.Clamp(p.GetNumber("scaleY"), 0.05, 4.0),
            Math.Clamp(p.GetNumber("skewXDeg"), -60.0, 60.0),
            Math.Clamp(p.GetNumber("skewYDeg"), -45.0, 45.0),
            p.GetNumber("rotateDeg"),
            p.GetNumber("trackingPx"),
            Math.Clamp(p.GetNumber("singBoost"), 0.0, 1.0),
            string.Equals(p.GetEnum("targetMode"), "family", StringComparison.Ordinal));
    }

    private static Affine2 BuildPivotAffine(
        Point2 pivot,
        double sx,
        double sy,
        double skewXDeg,
        double skewYDeg,
        double rotateDeg,
        double offsetX,
        double offsetY)
    {
        sx = Math.Max(0.05, sx);
        sy = Math.Max(0.05, sy);

        double kx = Math.Tan(Math.Clamp(skewXDeg, -75.0, 75.0) * (Math.PI / 180.0));
        double ky = Math.Tan(Math.Clamp(skewYDeg, -75.0, 75.0) * (Math.PI / 180.0));

        // 保证倾斜矩阵行列式 (1 - kx * ky) 绝对值不低于 0.08，防止出现不可逆奇异矩阵。
        double detSkew = 1.0 - kx * ky;
        if (Math.Abs(detSkew) < 0.08)
        {
            double sign = detSkew >= 0.0 ? 1.0 : -1.0;
            if (Math.Abs(kx) > 1e-4)
            {
                ky = (1.0 - sign * 0.08) / kx;
            }
            else
            {
                kx = 0.0;
                ky = 0.0;
            }
        }

        double rad = rotateDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        // Rotate(rad) * Skew(kx, ky) * Scale(sx, sy)
        double a = cos * sx - sin * ky * sx;
        double c = cos * kx * sy - sin * sy;
        double b = sin * sx + cos * ky * sx;
        double d = sin * kx * sy + cos * sy;

        double tx = pivot.X + offsetX - (a * pivot.X + c * pivot.Y);
        double ty = pivot.Y + offsetY - (b * pivot.X + d * pivot.Y);

        return new Affine2(a, b, c, d, tx, ty);
    }

    private static double GetSingPulse(in TextFrame frame, TokenId tokenId, BindingId bindingId)
    {
        var tokens = frame.Presentations.TokensInBinding;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.TokenId != tokenId || tok.BindingId != bindingId) continue;

            var perf = tok.Performance;
            if (perf.IsCurrent && perf.Progress is { } prog)
            {
                return Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
            }
            if (perf.IsSung && perf.TimeRange is { } range)
            {
                long postUs = frame.TimeUs - range.EndUs;
                if (postUs >= 0 && postUs <= 180_000)
                {
                    double tail = 1.0 - postUs / 180_000.0;
                    return 0.25 * tail * tail;
                }
            }
            break;
        }
        return 0.0;
    }

    public void Evaluate(in TextFrame frame, FreeformTransformData data, TextOutput output)
    {
        var loads = frame.LineLoads;
        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (data.UseFamilyMode)
            {
                var families = frame.Text.GetFamilies(load.Target);
                if (families.Length == 0) continue;

                for (int i = 0; i < families.Length; i++)
                {
                    var fam = families[i];
                    if (!fam.BaseGeometry.CanTransformIndependently) continue;

                    // 基于视觉 X 坐标统计排名以实现对称字距偏移，避免长行行尾漂移。
                    double cx = fam.BaseGeometry.AdvanceBounds.Center.X;
                    int rank = 0;
                    int total = 0;
                    for (int j = 0; j < families.Length; j++)
                    {
                        if (!families[j].BaseGeometry.CanTransformIndependently) continue;
                        total++;
                        double ox = families[j].BaseGeometry.AdvanceBounds.Center.X;
                        if (ox < cx - 0.5 || (Math.Abs(ox - cx) <= 0.5 && j < i))
                            rank++;
                    }

                    double trackOffset = total > 1 ? (rank - (total - 1) * 0.5) * data.TrackingPx : 0.0;
                    double pulse = data.SingBoost > 0.001
                        ? GetSingPulse(in frame, fam.WithRuby.TokenId, fam.WithRuby.BindingId)
                        : 0.0;

                    double sx = data.ScaleX * (1.0 + 0.14 * data.SingBoost * pulse);
                    double sy = data.ScaleY * (1.0 + 0.14 * data.SingBoost * pulse);
                    double skewX = data.SkewXDeg - 6.0 * data.SingBoost * pulse;
                    double liftY = -6.0 * data.SingBoost * pulse;

                    Point2 pivot = fam.BaseGeometry.AdvanceBounds.Center;
                    var m = BuildPivotAffine(pivot, sx, sy, skewX, data.SkewYDeg, data.RotateDeg, trackOffset, liftY);
                    output.AppendTransform(fam.WithRuby, m);
                }
            }
            else
            {
                var units = frame.Text.Select()
                    .InLoad(load.Line.BindingId)
                    .BaseOnly()
                    .WithInk()
                    .IndependentOnly()
                    .InVisualOrder();
                int count = units.Length;
                if (count == 0) continue;

                for (int i = 0; i < count; i++)
                {
                    var unit = units[i];
                    if (!unit.Geometry.CanTransformIndependently) continue;

                    double trackOffset = count > 1 ? (i - (count - 1) * 0.5) * data.TrackingPx : 0.0;
                    double pulse = data.SingBoost > 0.001
                        ? GetSingPulse(in frame, unit.Target.TokenId, unit.Target.BindingId)
                        : 0.0;

                    double sx = data.ScaleX * (1.0 + 0.14 * data.SingBoost * pulse);
                    double sy = data.ScaleY * (1.0 + 0.14 * data.SingBoost * pulse);
                    double skewX = data.SkewXDeg - 6.0 * data.SingBoost * pulse;
                    double liftY = -6.0 * data.SingBoost * pulse;

                    Point2 pivot = unit.Geometry.AdvanceBounds.Center;
                    var m = BuildPivotAffine(pivot, sx, sy, skewX, data.SkewYDeg, data.RotateDeg, trackOffset, liftY);
                    output.AppendTransform(unit.Target, m);
                }
            }
        }
    }
}
