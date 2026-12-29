using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AutumnLeafWhirlData(
    SpriteHandle LeafSmall,
    SpriteHandle LeafLarge,
    int LeafStyle,
    double WhirlStrength,
    double TumbleSpeed,
    double HueShiftRad,
    int LayerMode) : PreparedEffect;

public sealed class AutumnLeafWhirl : IPureKaraokeEffect<AutumnLeafWhirlData>, IPureVisualEffect<AutumnLeafWhirlData>
{
    private const int StyleMaple = 0;
    private const int StyleFresh = 1;
    private const int StyleClover = 2;

    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId LineLeafId = new("line-leaves");
    private static readonly EmitterId TokenLeafId = new("token-leaves");
    private static readonly OutputId LeavesBehindId = new("leaves-behind");
    private static readonly OutputId LeavesAboveId = new("leaves-above");

    public AutumnLeafWhirlData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        string styleStr = p.GetEnum("leafStyle");
        int leafStyle = string.Equals(styleStr, "fresh", StringComparison.Ordinal)
            ? StyleFresh
            : string.Equals(styleStr, "clover", StringComparison.Ordinal)
                ? StyleClover
                : StyleMaple;

        int leafCount = Math.Clamp((int)p.GetInteger("leafCount"), 6, 48);
        double whirlStrength = Math.Clamp(p.GetNumber("whirlStrength"), 0.2, 2.5);
        double tumbleSpeed = Math.Clamp(p.GetNumber("tumbleSpeed"), 0.4, 6.0);
        double hueShiftDeg = Math.Clamp(p.GetNumber("hueShiftDeg"), -180.0, 180.0);

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        string resId = leafStyle == StyleFresh
            ? "leaf-fresh"
            : leafStyle == StyleClover
                ? "leaf-clover"
                : "leaf-maple";

        SpriteHandle smallSprite = source.Resources.GetSprite(resId, "small");
        SpriteHandle largeSprite = source.Resources.GetSprite(resId, "large");

        var lineSpec = new ParticleSpec
        {
            LifetimeUs = 4_800_000L,
            SizePx = 28.0,
            Color = ColorRgba.White,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "leaf-line",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var tokenSpec = lineSpec with
        {
            LifetimeUs = 2_800_000L,
            SeedStreamKey = "leaf-token",
        };

        var enterSel = new TimelineSelector(TimelineEventKind.BindingEntered, new TimelineScope.Project());
        var enterRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int enterCount = source.Timeline.Count(enterSel);
        for (int i = 0; i < enterCount; i++)
        {
            if (source.Timeline.Nth(enterSel, i) is BindingEntered ev)
            {
                enterRows.Add(new BurstEventRow(
                    ev.EventId,
                    leafCount,
                    new BurstAnchor.SourceLine(ev.Binding.LineId),
                    lineSpec));
            }
        }
        var linePlan = new EventBurstPlan(LineLeafId, enterSel, enterRows.ToImmutable());

        var loadRange = new TimeRange(0, endUs + 2_000_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var tokenSel = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var tokenRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        int refillCount = Math.Clamp((int)Math.Ceiling(leafCount / 6.0), 1, 6);
        int tokenCount = source.Timeline.Count(tokenSel);
        for (int i = 0; i < tokenCount; i++)
        {
            if (source.Timeline.Nth(tokenSel, i) is TokenStarted ev &&
                HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
            {
                tokenRows.Add(new BurstEventRow(
                    ev.EventId,
                    refillCount,
                    new BurstAnchor.SourceToken(ev.TokenId),
                    tokenSpec));
            }
        }
        var tokenPlan = new EventBurstPlan(TokenLeafId, tokenSel, tokenRows.ToImmutable());

        return new AutumnLeafWhirlData(
            smallSprite,
            largeSprite,
            leafStyle,
            whirlStrength,
            tumbleSpeed,
            hueShiftDeg * Math.PI / 180.0,
            layerMode)
        {
            Particles = new ParticleSchedule([], [linePlan, tokenPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(LeavesBehindId, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(LeavesAboveId, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, AutumnLeafWhirlData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, AutumnLeafWhirlData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            output.DrawAtlasSprites(LeavesBehindId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.BehindText);
            output.DrawAtlasSprites(LeavesAboveId, ImmutableArray<AtlasSprite>.Empty, OverlayLayer.AboveText);
            return;
        }

        var behind = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var above = ImmutableArray.CreateBuilder<AtlasSprite>(d.LayerMode == LayerBehind ? 0 : alive.Length);
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isLineBurst = particle.Id.EmitterId == LineLeafId;
            if (!isLineBurst && particle.Id.EmitterId != TokenLeafId)
                continue;

            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is null)
                continue;

            long rawAgeUs = now - particle.BirthUs;
            if (rawAgeUs < 0L)
                continue;

            ulong seed = ComputeParticleSeed(particle);
            double rStagger = frame.Random.GetUnitDouble("stagger", seed);
            long staggerUs = isLineBurst ? (long)(rStagger * 900_000.0) : (long)(rStagger * 150_000.0);
            long ageUs = rawAgeUs - staggerUs;
            if (ageUs < 0L)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs - staggerUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.001 || age01 >= 0.995)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(particle.Source.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / 900_000.0, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
            if (lineExitFade <= 0.02)
                continue;

            Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                ? ink
                : lineGeom.BaseGeometry.AdvanceBounds;
            Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
            double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
            double scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.45, 4.5);

            double rX = frame.Random.GetUnitDouble("lx", seed);
            double rY = frame.Random.GetUnitDouble("ly", seed);
            double rSize = frame.Random.GetUnitDouble("lsz", seed);
            double rPhase = frame.Random.GetUnitDouble("lph", seed);
            double rSpeed = frame.Random.GetUnitDouble("lspd", seed);
            double rTint = frame.Random.GetUnitDouble("ltint", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            Point2 origin;
            if (isLineBurst)
            {
                double localX = box.Left - 90.0 + (box.Width + 140.0) * rX;
                double localY = box.Top - box.Height * 0.75 + box.Height * 1.65 * rY;
                origin = lineGeom.BaseGeometry.MapPoint(new Point2(localX, localY));
            }
            else
            {
                origin = new Point2(
                    particle.Birth.BirthPosition.X + (rX - 0.5) * 90.0 * scale,
                    particle.Birth.BirthPosition.Y + (rY - 0.6) * 75.0 * scale);
            }

            double ageSec = ageUs / 1_000_000.0;
            double windX = (78.0 + 48.0 * rSpeed) * d.WhirlStrength * scale;
            double fallY = (24.0 + 26.0 * rSize) * scale;

            // Swirling vortex eddy + curl turbulence
            double eddyAngle = ageSec * (2.4 + 1.4 * rSpeed) * d.WhirlStrength + rPhase * Math.PI * 2.0;
            double eddyRadius = (16.0 + 26.0 * rPhase) * d.WhirlStrength * scale * Math.Sin(age01 * Math.PI);
            Point2 curl = Motion.CurlNoise(origin, 18.0 * d.WhirlStrength * scale, 1.15, ageUs, (uint)(seed & 0xFFFFFFFFUL));

            double px = curl.X + windX * ageSec + Math.Cos(eddyAngle) * eddyRadius;
            double py = curl.Y + fallY * ageSec + Math.Sin(eddyAngle) * eddyRadius * 0.58;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
            double fadeOut = age01 <= 0.54 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.54) / 0.46, 0.0, 1.0));
            double alpha = Math.Clamp(0.92 * fadeIn * fadeOut * lineExitFade, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            int frameVariant = SpriteSheet.FrameBySeed((uint)(seed & 0xFFFFFFFFUL), 2);
            double leafSize = (22.0 + 18.0 * rSize) * scale * (0.78 + 0.22 * fadeIn) * (frameVariant == 1 ? 1.12 : 0.92);

            // 3D tumbling projection with invertible cosine floor
            double rx = ageSec * d.TumbleSpeed * (0.85 + 0.45 * rSpeed) + rPhase * 5.0;
            double ry = ageSec * d.TumbleSpeed * (1.05 + 0.40 * rSize) + rX * 4.2;
            double rz = ageSec * (1.6 + 1.2 * rPhase) + rY * 6.28;
            Affine2 mat = BuildCentered3DSpriteMatrix(px, py, leafSize, rx, ry, rz);

            // Subtle organic tint variation + optional user hue shift
            ColorRgba warmBias = d.LeafStyle == StyleMaple
                ? ColorRgba.Lerp(new ColorRgba(1.0, 0.96, 0.88, 1.0), new ColorRgba(1.0, 0.78, 0.42, 1.0), rTint * 0.65)
                : ColorRgba.Lerp(ColorRgba.White, new ColorRgba(0.86, 1.0, 0.84, 1.0), rTint * 0.55);

            ColorRgba finalTint = Math.Abs(d.HueShiftRad) > 0.01
                ? RotateHue(warmBias, d.HueShiftRad).WithAlpha(alpha)
                : warmBias.WithAlpha(alpha);

            SpriteHandle sprite = leafSize > 32.0 ? d.LeafLarge : d.LeafSmall;
            var item = new AtlasSprite(sprite, mat, finalTint);
            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.44);
            if (drawAbove) above.Add(item);
            else behind.Add(item);
        }

        output.DrawAtlasSprites(LeavesBehindId, behind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : behind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(LeavesAboveId, above.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : above.ToImmutable(), OverlayLayer.AboveText);
    }

    private static Affine2 BuildCentered3DSpriteMatrix(double cx, double cy, double size, double rx, double ry, double rz)
    {
        double rawCosX = Math.Cos(rx);
        double sinX = Math.Sin(rx);
        double rawCosY = Math.Cos(ry);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double cosX = (rawCosX >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosX), 0.16);
        double cosY = (rawCosY >= 0.0 ? 1.0 : -1.0) * Math.Max(Math.Abs(rawCosY), 0.16);

        double a = size * (cosY * cosZ);
        double c = size * (-cosY * sinZ);
        double b = size * (sinZ * cosX + cosZ * sinY * sinX);
        double d = size * (cosZ * cosX - sinZ * sinY * sinX);

        double tx = cx - 0.5 * (a + c);
        double ty = cy - 0.5 * (b + d);
        return new Affine2(a, b, c, d, tx, ty);
    }

    private static ColorRgba RotateHue(ColorRgba c, double rad)
    {
        double cosA = Math.Cos(rad);
        double sinA = Math.Sin(rad);
        double k = (1.0 - cosA) / 3.0;
        double s = Math.Sqrt(1.0 / 3.0) * sinA;

        double m00 = cosA + k;
        double m01 = k - s;
        double m02 = k + s;
        double m10 = k + s;
        double m11 = cosA + k;
        double m12 = k - s;
        double m20 = k - s;
        double m21 = k + s;
        double m22 = cosA + k;

        return new ColorRgba(
            Math.Clamp(c.Red * m00 + c.Green * m01 + c.Blue * m02, 0.0, 1.0),
            Math.Clamp(c.Red * m10 + c.Green * m11 + c.Blue * m12, 0.0, 1.0),
            Math.Clamp(c.Red * m20 + c.Green * m21 + c.Blue * m22, 0.0, 1.0),
            c.Alpha);
    }

    private static long ResolveEndUs(DeclareContext source)
    {
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
            if (tokens[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        return endUs;
    }

    private static LineGeometrySample? FindLineGeometry(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Target.BindingId == bindingId) return lines[i];
        return null;
    }

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
        return false;
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Burst burst)
        {
            h ^= unchecked((ulong)burst.ParticleOrdinal) * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)burst.PlanOrdinal) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
