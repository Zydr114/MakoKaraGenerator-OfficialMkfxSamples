using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct SparkleVerticalSpan(double TopOffsetLocal, double BottomOffsetLocal);

public readonly record struct SparkleScaledSpan(Vector2 Top, Vector2 Bottom);

public readonly record struct SparkleHeadRef(bool Found, Point2 Position, Vector2 SweepDirection);

public sealed record SparkleCursorTrailData(
    VectorHandle StarVector,
    long LifeUs,
    double LengthPx,
    double StarSizePx,
    double HeightScale,
    double SpreadXPx,
    double DriftSpeedPx,
    double TwinkleStrength,
    double MaxTiltRad,
    double SpinHz,
    ColorRgba ColorA,
    ColorRgba ColorB,
    double ColorRatio,
    int LayerMode) : PreparedEffect;

/// <summary>
/// 星芒轨迹（扫字线粒子）：随卡拉 OK 扫字线在完整字形高度范围内散发纤巧双色四角星芒（✦），
/// 生成后几乎原地轻盈闪烁，按距扫字线尾迹长度与存活时长双重柔和淡出。
/// </summary>
public sealed class SparkleCursorTrail : IPureKaraokeEffect<SparkleCursorTrailData>, IPureVisualEffect<SparkleCursorTrailData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;

    private static readonly EmitterId SparklesEmitterId = new("cursor-sparkles");
    private static readonly OutputId StarsBehindId = new("stars-behind");
    private static readonly OutputId StarsAboveId = new("stars-above");

    public SparkleCursorTrailData Declare(DeclareContext source)
    {
        var p = source.Parameters;

        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var sourceLines = source.Content.Lines;
        for (int i = 0; i < sourceLines.Length; i++)
        {
            if (sourceLines[i].TimeRange is { IsValid: true } range)
                endUs = Math.Max(endUs, range.EndUs);
        }
        var sourceTokens = source.Content.Tokens;
        for (int i = 0; i < sourceTokens.Length; i++)
        {
            if (sourceTokens[i].TimeRange is { IsValid: true } range)
                endUs = Math.Max(endUs, range.EndUs);
        }

        double rate = p.GetNumber("rate");
        long lifeUs = Math.Clamp(p.GetDuration("lifeUs"), 150_000L, 3_000_000L);
        double lengthPx = p.GetNumber("lengthPx");
        double starSizePx = p.GetNumber("starSizePx");
        double heightScale = p.GetNumber("heightScale");
        double spreadXPx = p.GetNumber("spreadXPx");
        double driftSpeedPx = p.GetNumber("driftSpeedPx");
        double twinkleStrength = Math.Clamp(p.GetNumber("twinkleStrength"), 0.0, 0.9);
        double maxTiltRad = p.GetNumber("maxTiltDeg") * (Math.PI / 180.0);
        double spinHz = p.GetNumber("spinHz");
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        double colorRatio = Math.Clamp(p.GetNumber("colorRatio"), 0.0, 1.0);

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "mixed", StringComparison.Ordinal)
                ? LayerMixed
                : LayerAbove;

        var fullRange = new TimeRange(0, endUs);

        var sparkleSpec = new ParticleSpec
        {
            LifetimeUs = lifeUs,
            SizePx = Math.Max(4.0, starSizePx),
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "sparkle-cursor-trail",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var emissionPlan = new CursorEmissionPlan(
            SparklesEmitterId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            sparkleSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        return new SparkleCursorTrailData(
            source.Resources.GetVector("sparkle-star"),
            lifeUs,
            lengthPx,
            starSizePx,
            heightScale,
            spreadXPx,
            driftSpeedPx,
            twinkleStrength,
            maxTiltRad,
            spinHz,
            colorA,
            colorB,
            colorRatio,
            layerMode)
        {
            Particles = new ParticleSchedule([emissionPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(StarsBehindId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(StarsAboveId, VisualPrimitiveKind.Paths, OverlayLayer.AboveText, VisualResourceKind.SvgVector),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SparkleCursorTrailData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, SparkleCursorTrailData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawPaths(StarsBehindId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.BehindText);
            output.DrawPaths(StarsAboveId, ImmutableArray<VectorVisual>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behindStars = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var aboveStars = ImmutableArray.CreateBuilder<VectorVisual>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        long now = frame.TimeUs;
        var cursors = frame.FinalGeometry.Playback.IsAvailable
            ? frame.FinalGeometry.Playback.Cursors
            : ImmutableArray<CursorGeometry>.Empty;
        var tokens = frame.FinalGeometry.Tokens;
        var presentedTokens = frame.FinalGeometry.Presentations.TokensInBinding;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            if (particle.Id.EmitterId != SparklesEmitterId)
                continue;
            if (particle.Source is not ParticleSource.Cursor cursorSrc)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            // 仅在所属歌词行仍在画布上呈现时绘制，避免旧行切换后星芒残留覆盖到新行
            BindingId bindingId = cursorSrc.BindingId;
            LineGeometrySample? lineGeom = FindLineGeometry(lines, bindingId);
            if (lineGeom is null)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            double ageSec = ageUs / 1_000_000.0;

            ulong seed = ComputeParticleSeed(particle);

            double rX = frame.Random.GetUnitDouble("sparkle-x", seed);
            double rY = frame.Random.GetUnitDouble("sparkle-y", seed);
            double rSize = frame.Random.GetUnitDouble("sparkle-size", seed);
            double rColor = frame.Random.GetUnitDouble("sparkle-color", seed);
            double rLayer = frame.Random.GetUnitDouble("sparkle-layer", seed);
            double rPhase = frame.Random.GetUnitDouble("sparkle-phase", seed);
            double rTwinkleFreq = frame.Random.GetUnitDouble("sparkle-twinkle", seed);
            double rTilt = frame.Random.GetUnitDouble("sparkle-tilt", seed);
            double rSpinDir = frame.Random.GetUnitDouble("sparkle-spin-dir", seed);
            double rDriftDir = frame.Random.GetUnitDouble("sparkle-drift-dir", seed);

            // 映射完整字形高度范围（顶缘至底缘）并按 heightScale 调节
            SparkleVerticalSpan span = ComputeVerticalSpan(lineGeom.BaseGeometry);
            Point2 advCenter = lineGeom.BaseGeometry.AdvanceBounds.Center;
            Point2 anchorLocal = new Point2(advCenter.X, lineGeom.ProgressPath.CenterY);
            Vector2 topOffsetWorld = lineGeom.BaseGeometry.MapVectorAt(anchorLocal, new Vector2(0.0, span.TopOffsetLocal));
            Vector2 bottomOffsetWorld = lineGeom.BaseGeometry.MapVectorAt(anchorLocal, new Vector2(0.0, span.BottomOffsetLocal));
            Vector2 xJitterWorld = d.SpreadXPx > 0.001
                ? lineGeom.BaseGeometry.MapVectorAt(anchorLocal, new Vector2((rX - 0.5) * 2.0 * d.SpreadXPx, 0.0))
                : Vector2.Zero;

            SparkleScaledSpan scaled = ScaleAroundMid(topOffsetWorld, bottomOffsetWorld, d.HeightScale);
            Vector2 yOffsetWorld = new Vector2(
                scaled.Top.X + (scaled.Bottom.X - scaled.Top.X) * rY,
                scaled.Top.Y + (scaled.Bottom.Y - scaled.Top.Y) * rY);

            Point2 spawnPos = new Point2(
                particle.Birth.BirthPosition.X + xJitterWorld.X + yOffsetWorld.X,
                particle.Birth.BirthPosition.Y + xJitterWorld.Y + yOffsetWorld.Y);

            Point2 starPos = spawnPos;
            if (d.DriftSpeedPx > 0.001)
            {
                double driftAngle = rDriftDir * (Math.PI * 2.0);
                double driftDist = d.DriftSpeedPx * ageSec;
                starPos = new Point2(
                    spawnPos.X + Math.Cos(driftAngle) * driftDist,
                    spawnPos.Y + Math.Sin(driftAngle) * driftDist);
            }

            // 沿扫字线后方有效像素长度衰减，保持精致清爽的尾迹带
            SparkleHeadRef headRef = ResolveHeadReference(
                cursors,
                presentedTokens,
                tokens,
                lineGeom,
                bindingId,
                cursorSrc.Track,
                now);

            double distFade = 1.0;
            if (headRef.Found && d.LengthPx > 0.001)
            {
                double alongDist =
                    (headRef.Position.X - starPos.X) * headRef.SweepDirection.X +
                    (headRef.Position.Y - starPos.Y) * headRef.SweepDirection.Y;
                double distFrac = Math.Clamp(Math.Max(0.0, alongDist) / d.LengthPx, 0.0, 1.0);
                if (distFrac >= 0.999)
                    continue;
                distFade = 1.0 - Math.Pow(distFrac, 1.45);
            }

            double popIn = Curves.EaseOut(Math.Clamp(ageUs / 65_000.0, 0.0, 1.0));
            double ageFade = age01 <= 0.52
                ? 1.0
                : 1.0 - Curves.EaseOut(Math.Clamp((age01 - 0.52) / 0.48, 0.0, 1.0));
            double visibility = popIn * distFade * ageFade;
            if (visibility <= 0.01)
                continue;

            // 轻盈闪烁呼吸：大小星芒错落明暗变化
            double twinkleOsc = 0.5 + 0.5 * Math.Sin(ageSec * (Math.PI * 2.0) * (2.0 + 1.6 * rTwinkleFreq) + rPhase * (Math.PI * 2.0));
            double twinkleAlpha = 1.0 - d.TwinkleStrength * (1.0 - twinkleOsc);
            double twinkleScale = 1.0 - (d.TwinkleStrength * 0.36) * (1.0 - twinkleOsc);

            double sizeFactor = 0.62 + 0.76 * rSize;
            double size = d.StarSizePx * sizeFactor * (0.35 + 0.65 * popIn) * (0.70 + 0.30 * distFade * ageFade) * twinkleScale;
            if (size <= 0.8)
                continue;

            ColorRgba pickedColor = rColor < d.ColorRatio ? d.ColorA : d.ColorB;
            double alpha = Math.Clamp(pickedColor.Alpha * visibility * twinkleAlpha, 0.0, 1.0);
            if (alpha <= 0.01)
                continue;

            double tiltRad = (rTilt - 0.5) * 2.0 * d.MaxTiltRad;
            double spinDir = rSpinDir < 0.5 ? -1.0 : 1.0;
            double angleRad = tiltRad + spinDir * (Math.PI * 2.0) * d.SpinHz * ageSec;

            ColorRgba tint = new ColorRgba(pickedColor.Red, pickedColor.Green, pickedColor.Blue, alpha);
            VectorVisual visual = new VectorVisual(d.StarVector, BuildCenteredTransform(starPos, size, angleRad), tint);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.5);
            if (drawAbove)
                aboveStars.Add(visual);
            else
                behindStars.Add(visual);
        }

        output.DrawPaths(
            StarsBehindId,
            behindStars.Count == 0 ? ImmutableArray<VectorVisual>.Empty : behindStars.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawPaths(
            StarsAboveId,
            aboveStars.Count == 0 ? ImmutableArray<VectorVisual>.Empty : aboveStars.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static SparkleHeadRef ResolveHeadReference(
        ImmutableArray<CursorGeometry> cursors,
        ImmutableArray<FrameToken> presentedTokens,
        ImmutableArray<TokenGeometrySample> tokens,
        LineGeometrySample lineGeom,
        BindingId bindingId,
        CursorTrackId trackId,
        long now)
    {
        if (!cursors.IsDefaultOrEmpty)
        {
            for (int i = 0; i < cursors.Length; i++)
            {
                var c = cursors[i];
                if (c.Identity.BindingId == bindingId && c.TrackId == trackId)
                {
                    var head = c.At(CursorAnchorMode.AdvanceCenter);
                    return new SparkleHeadRef(true, head.Position, NormalizeOrRight(head.Direction));
                }
            }

            for (int i = 0; i < cursors.Length; i++)
            {
                var c = cursors[i];
                if (c.Identity.BindingId == bindingId)
                {
                    var head = c.At(CursorAnchorMode.AdvanceCenter);
                    return new SparkleHeadRef(true, head.Position, NormalizeOrRight(head.Direction));
                }
            }
        }

        // 兜底：若当前行播放头刚结束但行尚未隐藏，沿最后一个已唱字或整行终点计算尾迹方向
        var path = lineGeom.ProgressPath;
        Point2 pStart = lineGeom.BaseGeometry.MapPoint(path.At(0.0, CursorAnchorMode.AdvanceCenter));
        Point2 pEnd = lineGeom.BaseGeometry.MapPoint(path.At(1.0, CursorAnchorMode.AdvanceCenter));
        Vector2 lineDir = NormalizeOrRight(new Vector2(pEnd.X - pStart.X, pEnd.Y - pStart.Y));

        long latestEndUs = long.MinValue;
        Point2 latestPos = pEnd;
        bool foundToken = false;

        for (int i = 0; i < presentedTokens.Length; i++)
        {
            var tk = presentedTokens[i];
            if (tk.BindingId != bindingId)
                continue;
            if (tk.Performance.TimeRange is not { IsValid: true } tr || tr.StartUs > now)
                continue;

            long refEnd = tr.EndUs;
            if (!foundToken || refEnd >= latestEndUs)
            {
                for (int g = 0; g < tokens.Length; g++)
                {
                    if (tokens[g].WithRuby != tk.WithRuby)
                        continue;

                    double p = tk.Performance.Progress ?? (now >= tr.EndUs ? 1.0 : 0.0);
                    Point2 localPos = tokens[g].ProgressPath is { } tPath
                        ? tPath.At(Math.Clamp(p, 0.0, 1.0), CursorAnchorMode.AdvanceCenter)
                        : tokens[g].BaseGeometry.AdvanceBounds.Center;
                    latestPos = tokens[g].MapPoint(localPos);
                    latestEndUs = refEnd;
                    foundToken = true;
                    break;
                }
            }
        }

        return new SparkleHeadRef(true, foundToken ? latestPos : pEnd, lineDir);
    }

    private static SparkleVerticalSpan ComputeVerticalSpan(GeometrySample baseGeom)
    {
        Rect2 adv = baseGeom.AdvanceBounds;
        double centerY = adv.Center.Y;
        Rect2 box = baseGeom.InkBounds ?? adv;

        double topOffset = box.Top - centerY;
        double bottomOffset = box.Bottom - centerY;
        double minHalf = Math.Max(14.0, adv.Height * 0.34);

        if (bottomOffset - topOffset < minHalf * 2.0)
        {
            double mid = (topOffset + bottomOffset) * 0.5;
            topOffset = mid - minHalf;
            bottomOffset = mid + minHalf;
        }

        return new SparkleVerticalSpan(topOffset, bottomOffset);
    }

    private static SparkleScaledSpan ScaleAroundMid(Vector2 top, Vector2 bottom, double scale)
    {
        double midX = (top.X + bottom.X) * 0.5;
        double midY = (top.Y + bottom.Y) * 0.5;
        return new SparkleScaledSpan(
            new Vector2(midX + (top.X - midX) * scale, midY + (top.Y - midY) * scale),
            new Vector2(midX + (bottom.X - midX) * scale, midY + (bottom.Y - midY) * scale));
    }

    private static Vector2 NormalizeOrRight(Vector2 v)
    {
        double len = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        return len > 1e-6 ? new Vector2(v.X / len, v.Y / len) : new Vector2(1.0, 0.0);
    }

    private static LineGeometrySample? FindLineGeometry(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Target.BindingId == bindingId)
                return lines[i];
        }
        return null;
    }

    private static Affine2 BuildCenteredTransform(Point2 center, double sizePx, double angleRad)
    {
        double s = Math.Max(0.8, sizePx);
        double ca = Math.Cos(angleRad) * s;
        double sa = Math.Sin(angleRad) * s;
        double tx = center.X - 0.5 * ca + 0.5 * sa;
        double ty = center.Y - 0.5 * sa - 0.5 * ca;
        return new Affine2(ca, sa, -sa, ca, tx, ty);
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Continuous cont)
        {
            h ^= cont.SequenceStartingAt1 * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)cont.EpisodeStartUs) * 0x94D049BB133111EBUL;
        }
        else if (particle.Id.Origin is ParticleOrigin.Burst burst)
        {
            h ^= unchecked((ulong)burst.ParticleOrdinal) * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)burst.PlanOrdinal) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30;
        h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27;
        h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
