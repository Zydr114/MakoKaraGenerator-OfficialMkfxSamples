using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct KerningFocusCursor(
    bool Valid,
    double FocusX,
    double RefCharWidth,
    double Envelope);

public sealed record ElasticKerningBreatheData(
    double SpreadPx,
    double RadiusChars,
    double CenterScale,
    double LiftPx,
    long ReleaseUs) : PreparedEffect;

/// <summary>
/// 字距弹性舒展（SDK 2.10）：
/// 以当前唱字播放头为中心，令左右邻字按光滑一阶高斯导数核（u·exp(0.5·(1-u²))）向两侧对称舒展让位，
/// 同时焦点字轻幅放大微抬，避免放大后字边互相碰撞，呈现优雅的呼吸感排版。
/// </summary>
public sealed class ElasticKerningBreathe : IPureKaraokeEffect<ElasticKerningBreatheData>
{
    public ElasticKerningBreatheData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        return new ElasticKerningBreatheData(
            Math.Clamp(p.GetNumber("spreadPx"), 0.0, 36.0),
            Math.Clamp(p.GetNumber("radiusChars"), 0.6, 4.5),
            Math.Clamp(p.GetNumber("centerScale"), 1.0, 1.6),
            Math.Clamp(p.GetNumber("liftPx"), 0.0, 24.0),
            Math.Max(40_000L, (long)Math.Round(p.GetNumber("releaseMs") * 1000.0)));
    }

    public void Evaluate(in TextFrame frame, ElasticKerningBreatheData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            if (load.Phase == TextLinePhase.ExitReplica)
                continue;

            var cursor = ResolveFocusCursor(tokens, geometries, load.Line.BindingId, frame.TimeUs, data.ReleaseUs);
            if (!cursor.Valid || cursor.Envelope <= 1e-4)
                continue;

            double sigma = Math.Max(12.0, cursor.RefCharWidth * data.RadiusChars);

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != load.Line.BindingId)
                    continue;

                var geom = FindGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                Rect2 adv = geom.BaseGeometry.AdvanceBounds;
                Point2 worldCenter = geom.BaseGeometry.BaseWorldMatrix.Map(adv.Center);
                double dx = worldCenter.X - cursor.FocusX;
                double u = dx / sigma;

                if (Math.Abs(u) > 4.2)
                    continue;

                // u * exp(0.5 * (1 - u^2)) peaks at +-1.0 with magnitude 1.0 and equals 0 at u=0
                double pushWeight = u * Math.Exp(0.5 * (1.0 - u * u)) * cursor.Envelope;
                double pushX = data.SpreadPx * pushWeight;

                // Center emphasis Gaussian bell
                double focusWeight = Math.Exp(-0.85 * u * u) * cursor.Envelope;
                double scale = Math.Max(0.05, 1.0 + (data.CenterScale - 1.0) * focusWeight);
                double liftY = -data.LiftPx * focusWeight;

                if (Math.Abs(pushX) < 1e-3 && Math.Abs(liftY) < 1e-3 && Math.Abs(scale - 1.0) < 5e-4)
                    continue;

                Point2 pivot = new Point2(adv.Center.X, adv.Bottom);
                Affine2 xf = Affine2.Translation(pushX, liftY).Compose(Affine2.ScaleAt(scale, pivot));
                output.AppendTransform(token.WithRuby, xf);
            }
        }
    }

    private static KerningFocusCursor ResolveFocusCursor(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId,
        long timeUs,
        long releaseUs)
    {
        bool hasAny = false;
        long lineStartUs = long.MaxValue;
        long lineEndUs = long.MinValue;
        double widthSum = 0.0;
        int widthCount = 0;

        bool foundCurrent = false;
        double curX = 0.0;

        bool hasPrev = false;
        long prevEndUs = long.MinValue;
        double prevX = 0.0;

        bool hasNext = false;
        long nextStartUs = long.MaxValue;
        double nextX = 0.0;

        double firstX = 0.0;
        double lastX = 0.0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var tk = tokens[i];
            if (tk.BindingId != bindingId)
                continue;
            if (tk.Performance.TimeRange is not { IsValid: true } tr)
                continue;

            var geom = FindGeometry(geometries, tk.WithRuby);
            if (geom is null)
                continue;

            Rect2 adv = geom.BaseGeometry.AdvanceBounds;
            Affine2 mat = geom.BaseGeometry.BaseWorldMatrix;
            double centerX = mat.Map(adv.Center).X;

            if (adv.Width > 1.0)
            {
                widthSum += adv.Width;
                widthCount++;
            }

            if (!hasAny || tr.StartUs < lineStartUs)
            {
                lineStartUs = tr.StartUs;
                firstX = centerX;
            }
            if (!hasAny || tr.EndUs > lineEndUs)
            {
                lineEndUs = tr.EndUs;
                lastX = centerX;
            }
            hasAny = true;

            if (tk.Performance.IsCurrent && tk.Performance.Progress is { } progress)
            {
                double clamped = Math.Clamp(progress, 0.0, 1.0);
                Point2 localPt = geom.ProgressPath is { } path
                    ? path.At(clamped, CursorAnchorMode.AdvanceCenter)
                    : new Point2(adv.Left + adv.Width * clamped, adv.Center.Y);
                curX = mat.Map(localPt).X;
                foundCurrent = true;
            }
            else if (tr.EndUs <= timeUs)
            {
                if (!hasPrev || tr.EndUs > prevEndUs)
                {
                    hasPrev = true;
                    prevEndUs = tr.EndUs;
                    prevX = centerX;
                }
            }
            else if (tr.StartUs > timeUs)
            {
                if (!hasNext || tr.StartUs < nextStartUs)
                {
                    hasNext = true;
                    nextStartUs = tr.StartUs;
                    nextX = centerX;
                }
            }
        }

        if (!hasAny)
            return default;

        double refWidth = widthCount > 0 ? widthSum / widthCount : 72.0;

        if (timeUs < lineStartUs)
        {
            long preUs = Math.Min(120_000L, releaseUs);
            long before = lineStartUs - timeUs;
            if (before >= preUs)
                return default;
            double u = 1.0 - Math.Clamp(before / (double)preUs, 0.0, 1.0);
            return new KerningFocusCursor(true, firstX, refWidth, 0.5 - 0.5 * Math.Cos(u * Math.PI));
        }

        if (timeUs >= lineEndUs)
        {
            long after = timeUs - lineEndUs;
            if (after >= releaseUs)
                return default;
            double u = Math.Clamp(after / (double)releaseUs, 0.0, 1.0);
            return new KerningFocusCursor(true, lastX, refWidth, 1.0 - Ease.OutCubic(u));
        }

        double headEnv = Math.Min(1.0, (timeUs - lineStartUs) / 90_000.0);
        if (foundCurrent)
            return new KerningFocusCursor(true, curX, refWidth, Math.Sin(headEnv * (Math.PI * 0.5)));

        if (hasPrev && hasNext)
        {
            long gap = Math.Max(1L, nextStartUs - prevEndUs);
            double u = Math.Clamp((timeUs - prevEndUs) / (double)gap, 0.0, 1.0);
            double interpX = prevX + (nextX - prevX) * (0.5 - 0.5 * Math.Cos(u * Math.PI));
            double gapEnv = gap > releaseUs
                ? Math.Max(
                    1.0 - Math.Clamp((timeUs - prevEndUs) / (double)releaseUs, 0.0, 1.0),
                    1.0 - Math.Clamp((nextStartUs - timeUs) / (double)Math.Min(140_000L, releaseUs), 0.0, 1.0))
                : 1.0;
            return new KerningFocusCursor(true, interpX, refWidth, headEnv * gapEnv);
        }

        return new KerningFocusCursor(true, hasPrev ? prevX : firstX, refWidth, headEnv);
    }

    private static TokenGeometrySample? FindGeometry(
        ImmutableArray<TokenGeometrySample> geometries,
        TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }
}
