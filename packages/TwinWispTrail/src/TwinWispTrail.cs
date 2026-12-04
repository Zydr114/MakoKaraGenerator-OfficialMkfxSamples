using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record TwinWispTrailData(
    VectorHandle MoteVector,
    long TrailUs,
    double RibbonWidthPx,
    double OrbSizePx,
    double OrbitRadiusPx,
    double WeaveHz,
    ColorRgba AzureColor,
    ColorRgba RoseColor,
    bool ShowBondBridge,
    int MoteCount,
    double MoteSizePx,
    OverlayLayer WispLayer,
    double FallbackBpm) : PreparedEffect;

/// <summary>双星结缕轨迹：还原《天结神缘》ED标志性的苍蓝与桜绯双色光灵，随卡拉OK扫字播放头交织盘旋并拉出纤细丝缕光带，辅以行底架桥微光丝线与静谧星尘。</summary>
public sealed class TwinWispTrail : IPureKaraokeEffect<TwinWispTrailData>, IPureVisualEffect<TwinWispTrailData>
{
    private const long SpineGapSplitUs = 110_000L;
    private const double SpineJumpSplitPx = 180.0;
    private const int BridgeSegments = 18;

    private static readonly EmitterId SpineEmitterId = new("spine");
    private static readonly EmitterId MotesEmitterId = new("motes");
    private static readonly OutputId BondBridgeOutputId = new("bond-bridge");
    private static readonly OutputId MotePathsOutputId = new("mote-paths");
    private static readonly OutputId MoteDotsOutputId = new("mote-dots");
    private static readonly OutputId WispRibbonsOutputId = new("wisp-ribbons");
    private static readonly OutputId WispOrbsOutputId = new("wisp-orbs");

    public TwinWispTrailData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TimeRange is { } range)
                endUs = Math.Max(endUs, range.EndUs);
        }
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].TimeRange is { } range)
                endUs = Math.Max(endUs, range.EndUs);
        }

        double ribbonWidthPx = p.GetNumber("ribbonWidthPx");
        double orbSizePx = p.GetNumber("orbSizePx");
        double orbitRadiusPx = p.GetNumber("orbitRadiusPx");
        double weaveHz = p.GetNumber("weaveHz");
        long trailUs = p.GetDuration("trailUs");
        ColorRgba azureColor = p.GetColor("azureColor");
        ColorRgba roseColor = p.GetColor("roseColor");
        bool bridgeLines = p.GetBoolean("bridgeLines");
        bool showBondBridge = p.GetBoolean("showBondBridge");
        int moteCount = Math.Clamp((int)p.GetInteger("moteCount"), 0, 8);
        double moteSizePx = p.GetNumber("moteSizePx");
        OverlayLayer wispLayer = string.Equals(p.GetEnum("wispLayer"), "behind", StringComparison.Ordinal)
            ? OverlayLayer.BehindText
            : OverlayLayer.AboveText;
        double fallbackBpm = p.GetNumber("fallbackBpm");

        var fullRange = new TimeRange(0, endUs);
        var bridge = bridgeLines
            ? new BridgePolicy(TransitionMode.Bridge, 260_000L, 2_200_000L, Curves.EaseInOutCurve)
            : BridgePolicy.Jump;

        var spineSpec = new ParticleSpec
        {
            LifetimeUs = Math.Max(1L, Math.Min(5_000_000L, trailUs + 80_000L)),
            SizePx = 2.0,
            Color = azureColor,
            SpreadPx = 0.0,
            TrailDurationUs = 0L,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = wispLayer,
            SeedStreamKey = "twin-wisp-spine",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var spinePlan = new CursorEmissionPlan(
            SpineEmitterId,
            new RateTrack([new RateSegment(fullRange, 60.0, 60.0)], [fullRange]),
            spineSpec,
            CursorAnchorMode.AdvanceCenter,
            bridge);

        var tokenSelector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var moteRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        if (moteCount > 0)
        {
            var moteSpec = new ParticleSpec
            {
                LifetimeUs = 1_450_000L,
                SizePx = moteSizePx,
                Color = azureColor,
                SpreadPx = 44.0,
                TrailDurationUs = 0L,
                Velocity = new Vector2(0.0, 16.0),
                Rendering = ParticleRenderMode.Custom,
                Layer = OverlayLayer.BehindText,
                SeedStreamKey = "twin-wisp-motes",
                Motion = new ParticleMotion
                {
                    Acceleration = new Vector2(0.0, 4.0),
                    Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                    Size = new ParticleAgeCurve(0.85, 0.55, Curves.LinearCurve),
                },
            };

            int tokenEventCount = source.Timeline.Count(tokenSelector);
            for (int i = 0; i < tokenEventCount; i++)
            {
                if (source.Timeline.Nth(tokenSelector, i) is TokenStarted ev)
                {
                    moteRows.Add(new BurstEventRow(
                        ev.EventId,
                        moteCount,
                        new BurstAnchor.SourceToken(ev.TokenId),
                        moteSpec));
                }
            }
        }
        var moteBurstPlan = new EventBurstPlan(MotesEmitterId, tokenSelector, moteRows.ToImmutable());

        return new TwinWispTrailData(
            source.Resources.GetVector("starlight-mote"),
            trailUs,
            ribbonWidthPx,
            orbSizePx,
            orbitRadiusPx,
            weaveHz,
            azureColor,
            roseColor,
            showBondBridge,
            moteCount,
            moteSizePx,
            wispLayer,
            fallbackBpm)
        {
            Particles = new ParticleSchedule([spinePlan], [moteBurstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BondBridgeOutputId, VisualPrimitiveKind.Trails, OverlayLayer.BehindText),
                new VisualOutputDeclaration(MotePathsOutputId, VisualPrimitiveKind.Paths, OverlayLayer.BehindText, VisualResourceKind.SvgVector),
                new VisualOutputDeclaration(MoteDotsOutputId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(WispRibbonsOutputId, VisualPrimitiveKind.Trails, wispLayer),
                new VisualOutputDeclaration(WispOrbsOutputId, VisualPrimitiveKind.Dots, wispLayer),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, TwinWispTrailData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, TwinWispTrailData d, VisualOutput output)
    {
        long now = frame.TimeUs;
        double nowSec = now / 1_000_000.0;
        double energy = SampleAudioEnergy(frame.Audio, now, d.FallbackBpm);
        double breathScale = 1.0 + 0.14 * energy;
        double energyAlpha = 0.86 + 0.14 * energy;

        var bridgeTrails = ImmutableArray.CreateBuilder<Trail>();
        var motePaths = ImmutableArray.CreateBuilder<VectorVisual>();
        var moteDots = ImmutableArray.CreateBuilder<Dot>();
        var wispRibbons = ImmutableArray.CreateBuilder<Trail>();
        var wispOrbs = ImmutableArray.CreateBuilder<Dot>();

        var lineGeoms = frame.FinalGeometry.Lines;
        var playback = frame.FinalGeometry.Playback;
        var cursors = playback.IsAvailable ? playback.Cursors : ImmutableArray<CursorGeometry>.Empty;

        // 1. 行底"架桥"进度细丝（BehindText）：沿已唱进度铺陈苍蓝→桜绯细微丝线，强调扫字行进
        if (d.ShowBondBridge && lineGeoms.Length > 0)
        {
            EmitBondBridgeFilaments(bridgeTrails, lineGeoms, cursors, frame.FinalGeometry.Presentations.TokensInBinding, d, energyAlpha);
        }

        // 2. 静谧星尘与柔光微珠（BehindText，仅在所属行仍在画布上时显示）
        if (d.MoteCount > 0 && lineGeoms.Length > 0)
        {
            EmitStarlightMotes(frame, d, lineGeoms, motePaths, moteDots, now);
        }

        // 3. 苍绯双星交织丝缕轨迹
        if (d.TrailUs > 0)
        {
            EmitTwinRibbons(frame, d, cursors, wispRibbons, now, energyAlpha);
        }

        // 4. 当前扫字播放头双生光灵核心（柔光外晕 + 饱和主色 + 珠白心点）
        if (!cursors.IsDefaultOrEmpty)
        {
            double angularRate = Math.PI * 2.0 * d.WeaveHz;
            ColorRgba coreWhite = new ColorRgba(0.97, 0.99, 1.0, 1.0);
            ColorRgba azureCore = LerpColor(d.AzureColor, coreWhite, 0.72, 0.96);
            ColorRgba roseCore = LerpColor(d.RoseColor, coreWhite, 0.72, 0.96);

            for (int i = 0; i < cursors.Length; i++)
            {
                var head = cursors[i].At(CursorAnchorMode.AdvanceCenter);
                Vector2 tangent = NormalizeOrDefault(head.Direction);
                Vector2 normal = new Vector2(-tangent.Y, tangent.X);
                double phase = nowSec * angularRate;
                Vector2 offset = ComputeHelixOffset(tangent, normal, d.OrbitRadiusPx, phase);

                Point2 posA = new Point2(head.Position.X + offset.X, head.Position.Y + offset.Y);
                Point2 posB = new Point2(head.Position.X - offset.X, head.Position.Y - offset.Y);

                EmitWispOrb(wispOrbs, posA, d.OrbSizePx * breathScale, d.AzureColor, azureCore, energyAlpha);
                EmitWispOrb(wispOrbs, posB, d.OrbSizePx * breathScale, d.RoseColor, roseCore, energyAlpha);
            }
        }

        output.DrawTrails(BondBridgeOutputId, bridgeTrails.ToImmutable(), OverlayLayer.BehindText);
        output.DrawPaths(MotePathsOutputId, motePaths.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(MoteDotsOutputId, moteDots.ToImmutable(), OverlayLayer.BehindText);
        output.DrawTrails(WispRibbonsOutputId, wispRibbons.ToImmutable(), d.WispLayer);
        output.DrawDots(WispOrbsOutputId, wispOrbs.ToImmutable(), d.WispLayer);
    }

    private static void EmitBondBridgeFilaments(
        ImmutableArray<Trail>.Builder trails,
        ImmutableArray<LineGeometrySample> lineGeoms,
        ImmutableArray<CursorGeometry> cursors,
        ImmutableArray<FrameToken> presentedTokens,
        TwinWispTrailData d,
        double energyAlpha)
    {
        for (int i = 0; i < lineGeoms.Length; i++)
        {
            var lineGeom = lineGeoms[i];
            BindingId bindingId = lineGeom.Target.BindingId;
            double maxProgress = ResolveLineSweepProgress(bindingId, cursors, presentedTokens);
            if (maxProgress <= 0.015)
                continue;

            var points = ImmutableArray.CreateBuilder<TrailPoint>(BridgeSegments + 1);
            for (int s = 0; s <= BridgeSegments; s++)
            {
                double frac = s / (double)BridgeSegments;
                double u = maxProgress * frac;
                Point2 localBase = lineGeom.ProgressPath.At(u, CursorAnchorMode.Baseline);
                Point2 worldBase = lineGeom.BaseGeometry.MapPoint(localBase);
                Vector2 down = lineGeom.BaseGeometry.MapVectorAt(localBase, new Vector2(0.0, 5.0));
                Point2 pt = new Point2(worldBase.X + down.X, worldBase.Y + down.Y);

                double endFade = Math.Sin(Math.Clamp(frac, 0.0, 1.0) * Math.PI);
                double headEmphasis = 0.45 + 0.55 * frac;
                double alpha = Math.Clamp(0.55 * endFade * headEmphasis * energyAlpha, 0.0, 1.0);
                double width = Math.Max(0.2, 2.4 * (0.4 + 0.6 * endFade));
                ColorRgba col = LerpColor(d.AzureColor, d.RoseColor, frac, alpha);
                points.Add(new TrailPoint(pt, width, col));
            }
            trails.Add(new Trail(points.ToImmutable()));
        }
    }

    private static void EmitStarlightMotes(
        in VisualFrame frame,
        TwinWispTrailData d,
        ImmutableArray<LineGeometrySample> lineGeoms,
        ImmutableArray<VectorVisual>.Builder paths,
        ImmutableArray<Dot>.Builder dots,
        long now)
    {
        var alive = frame.Particles.Alive;
        ColorRgba pearl = new ColorRgba(0.95, 0.98, 1.0, 1.0);

        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Id.EmitterId != MotesEmitterId)
                continue;
            if (!HasLineBinding(lineGeoms, p.Source.BindingId))
                continue;

            long ageUs = now - p.BirthUs;
            if (ageUs < 0)
                continue;

            long life = Math.Max(1L, p.DeathUs - p.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            double ageSec = ageUs / 1_000_000.0;

            ulong seed = ParticleSeed(p);
            double rKind = frame.Random.GetUnitDouble("mote-kind", seed);
            double rColor = frame.Random.GetUnitDouble("mote-color", seed);
            double rPhase = frame.Random.GetUnitDouble("mote-phase", seed);
            double rSize = frame.Random.GetUnitDouble("mote-size", seed);
            double rDrift = frame.Random.GetUnitDouble("mote-drift", seed);

            double swayX = Math.Sin(ageSec * (1.8 + 1.1 * rDrift) + rPhase * 6.2831853) * 8.0 * age01;
            Point2 pos = new Point2(p.Position.X + swayX, p.Position.Y);

            double fadeIn = Math.Clamp(ageUs / 140_000.0, 0.0, 1.0);
            double fadeOut = 1.0 - Curves.EaseOut(Math.Clamp((age01 - 0.35) / 0.65, 0.0, 1.0));
            double twinkle = 0.68 + 0.32 * Math.Sin(ageSec * 4.2 + rPhase * 6.2831853);
            double alpha = Math.Clamp(0.74 * fadeIn * fadeOut * twinkle, 0.0, 1.0);
            if (alpha <= 0.012)
                continue;

            ColorRgba picked = rColor < 0.45
                ? d.AzureColor
                : (rColor < 0.85 ? d.RoseColor : pearl);

            if (rKind < 0.45)
            {
                double size = Math.Max(3.0, d.MoteSizePx * (0.65 + 0.55 * rSize) * (0.8 + 0.2 * twinkle));
                ColorRgba tint = new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha);
                double tilt = (rPhase - 0.5) * 0.35 + ageSec * 0.25;
                paths.Add(new VectorVisual(d.MoteVector, BuildMoteTransform(pos, size, tilt), tint));
            }
            else
            {
                double radius = Math.Max(1.0, (1.5 + 1.8 * rSize) * (0.8 + 0.2 * twinkle));
                dots.Add(new Dot(pos, radius * 1.8, new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha * 0.35)));
                dots.Add(new Dot(pos, radius * 0.75, new ColorRgba(picked.Red, picked.Green, picked.Blue, alpha * 0.90)));
            }
        }
    }

    private static void EmitTwinRibbons(
        in VisualFrame frame,
        TwinWispTrailData d,
        ImmutableArray<CursorGeometry> cursors,
        ImmutableArray<Trail>.Builder ribbons,
        long now,
        double energyAlpha)
    {
        var allBirths = frame.Particles.Births.Births;
        if (allBirths.Length == 0)
            return;

        var spineBirths = ImmutableArray.CreateBuilder<ParticleBirth>(64);
        for (int i = 0; i < allBirths.Length; i++)
        {
            var b = allBirths[i];
            if (b.Id.EmitterId != SpineEmitterId)
                continue;
            if (b.BirthUs > now || now - b.BirthUs > d.TrailUs)
                continue;
            spineBirths.Add(b);
        }

        if (spineBirths.Count < 2)
            return;

        SortSpineBirthsInPlace(spineBirths);

        int segStart = 0;
        for (int i = 1; i <= spineBirths.Count; i++)
        {
            bool split = i == spineBirths.Count;
            if (!split)
            {
                var prev = spineBirths[i - 1];
                var curr = spineBirths[i];
                if (!string.Equals(TrackKey(prev), TrackKey(curr), StringComparison.Ordinal))
                {
                    split = true;
                }
                else if (curr.BirthUs - prev.BirthUs > SpineGapSplitUs)
                {
                    split = true;
                }
                else
                {
                    double dx = curr.BirthPosition.X - prev.BirthPosition.X;
                    double dy = curr.BirthPosition.Y - prev.BirthPosition.Y;
                    if (dx * dx + dy * dy > SpineJumpSplitPx * SpineJumpSplitPx)
                    {
                        split = true;
                    }
                }
            }

            if (split)
            {
                int segLen = i - segStart;
                if (segLen >= 2)
                {
                    BuildTwinSegmentTrails(spineBirths, segStart, i, cursors, d, ribbons, now, energyAlpha);
                }
                segStart = i;
            }
        }
    }

    private static void BuildTwinSegmentTrails(
        ImmutableArray<ParticleBirth>.Builder births,
        int start,
        int endExclusive,
        ImmutableArray<CursorGeometry> cursors,
        TwinWispTrailData d,
        ImmutableArray<Trail>.Builder ribbons,
        long now,
        double energyAlpha)
    {
        int count = endExclusive - start;
        var outerA = ImmutableArray.CreateBuilder<TrailPoint>(count + 1);
        var innerA = ImmutableArray.CreateBuilder<TrailPoint>(count + 1);
        var outerB = ImmutableArray.CreateBuilder<TrailPoint>(count + 1);
        var innerB = ImmutableArray.CreateBuilder<TrailPoint>(count + 1);

        double angularRate = Math.PI * 2.0 * d.WeaveHz;
        ColorRgba white = new ColorRgba(0.97, 0.99, 1.0, 1.0);
        ColorRgba azureLight = LerpColor(d.AzureColor, white, 0.55, 1.0);
        ColorRgba roseLight = LerpColor(d.RoseColor, white, 0.55, 1.0);

        Vector2 lastTangent = new Vector2(1.0, 0.0);

        for (int i = start; i < endExclusive; i++)
        {
            var b = births[i];
            Vector2 dir = ComputeLocalTangent(births, start, endExclusive, i, lastTangent);
            lastTangent = dir;
            Vector2 normal = new Vector2(-dir.Y, dir.X);

            double tSec = b.BirthUs / 1_000_000.0;
            double phase = tSec * angularRate;
            Vector2 off = ComputeHelixOffset(dir, normal, d.OrbitRadiusPx, phase);

            double ageFrac = Math.Clamp((now - b.BirthUs) / (double)d.TrailUs, 0.0, 1.0);
            double w = 1.0 - ageFrac;
            double fade = w * w;

            double outerW = Math.Max(0.1, d.RibbonWidthPx * 2.55 * w);
            double innerW = Math.Max(0.05, d.RibbonWidthPx * 0.95 * w);

            double outerAlphaA = Math.Clamp(d.AzureColor.Alpha * fade * 0.58 * energyAlpha, 0.0, 1.0);
            double innerAlphaA = Math.Clamp(d.AzureColor.Alpha * w * 0.94 * energyAlpha, 0.0, 1.0);
            double outerAlphaB = Math.Clamp(d.RoseColor.Alpha * fade * 0.58 * energyAlpha, 0.0, 1.0);
            double innerAlphaB = Math.Clamp(d.RoseColor.Alpha * w * 0.94 * energyAlpha, 0.0, 1.0);

            Point2 ptA = new Point2(b.BirthPosition.X + off.X, b.BirthPosition.Y + off.Y);
            Point2 ptB = new Point2(b.BirthPosition.X - off.X, b.BirthPosition.Y - off.Y);

            outerA.Add(new TrailPoint(ptA, outerW, new ColorRgba(d.AzureColor.Red, d.AzureColor.Green, d.AzureColor.Blue, outerAlphaA)));
            innerA.Add(new TrailPoint(ptA, innerW, LerpColor(d.AzureColor, azureLight, w, innerAlphaA)));

            outerB.Add(new TrailPoint(ptB, outerW, new ColorRgba(d.RoseColor.Red, d.RoseColor.Green, d.RoseColor.Blue, outerAlphaB)));
            innerB.Add(new TrailPoint(ptB, innerW, LerpColor(d.RoseColor, roseLight, w, innerAlphaB)));
        }

        // 将当前播放头实时坐标无缝衔接至丝带末端
        var tailBirth = births[endExclusive - 1];
        if (now - tailBirth.BirthUs > 0 && now - tailBirth.BirthUs <= 60_000L && !cursors.IsDefaultOrEmpty)
        {
            string trackKey = TrackKey(tailBirth);
            for (int c = 0; c < cursors.Length; c++)
            {
                var cursor = cursors[c];
                string cKey = cursor.TrackId.IsValid ? cursor.TrackId.Value : cursor.Identity.BindingId.Value;
                if (!string.Equals(cKey, trackKey, StringComparison.Ordinal))
                    continue;

                var head = cursor.At(CursorAnchorMode.AdvanceCenter);
                Vector2 dir = NormalizeOrDefault(head.Direction);
                Vector2 normal = new Vector2(-dir.Y, dir.X);
                Vector2 off = ComputeHelixOffset(dir, normal, d.OrbitRadiusPx, (now / 1_000_000.0) * angularRate);

                Point2 headA = new Point2(head.Position.X + off.X, head.Position.Y + off.Y);
                Point2 headB = new Point2(head.Position.X - off.X, head.Position.Y - off.Y);

                outerA.Add(new TrailPoint(headA, d.RibbonWidthPx * 2.55, new ColorRgba(d.AzureColor.Red, d.AzureColor.Green, d.AzureColor.Blue, Math.Clamp(d.AzureColor.Alpha * 0.58 * energyAlpha, 0.0, 1.0))));
                innerA.Add(new TrailPoint(headA, d.RibbonWidthPx * 0.95, new ColorRgba(azureLight.Red, azureLight.Green, azureLight.Blue, Math.Clamp(d.AzureColor.Alpha * 0.94 * energyAlpha, 0.0, 1.0))));
                outerB.Add(new TrailPoint(headB, d.RibbonWidthPx * 2.55, new ColorRgba(d.RoseColor.Red, d.RoseColor.Green, d.RoseColor.Blue, Math.Clamp(d.RoseColor.Alpha * 0.58 * energyAlpha, 0.0, 1.0))));
                innerB.Add(new TrailPoint(headB, d.RibbonWidthPx * 0.95, new ColorRgba(roseLight.Red, roseLight.Green, roseLight.Blue, Math.Clamp(d.RoseColor.Alpha * 0.94 * energyAlpha, 0.0, 1.0))));
                break;
            }
        }

        if (outerA.Count >= 2) ribbons.Add(new Trail(outerA.ToImmutable()));
        if (outerB.Count >= 2) ribbons.Add(new Trail(outerB.ToImmutable()));
        if (innerA.Count >= 2) ribbons.Add(new Trail(innerA.ToImmutable()));
        if (innerB.Count >= 2) ribbons.Add(new Trail(innerB.ToImmutable()));
    }

    private static void EmitWispOrb(
        ImmutableArray<Dot>.Builder orbs,
        Point2 pos,
        double radiusPx,
        ColorRgba baseColor,
        ColorRgba coreColor,
        double energyAlpha)
    {
        double r = Math.Max(1.0, radiusPx);
        orbs.Add(new Dot(pos, r * 2.05, new ColorRgba(baseColor.Red, baseColor.Green, baseColor.Blue, Math.Clamp(0.30 * baseColor.Alpha * energyAlpha, 0.0, 1.0))));
        orbs.Add(new Dot(pos, r * 1.12, new ColorRgba(baseColor.Red, baseColor.Green, baseColor.Blue, Math.Clamp(0.76 * baseColor.Alpha * energyAlpha, 0.0, 1.0))));
        orbs.Add(new Dot(pos, r * 0.54, new ColorRgba(coreColor.Red, coreColor.Green, coreColor.Blue, Math.Clamp(0.95 * energyAlpha, 0.0, 1.0))));
    }

    private static Vector2 ComputeHelixOffset(Vector2 tangent, Vector2 normal, double radiusPx, double phase)
    {
        double tangAmp = radiusPx * 0.42 * Math.Cos(phase);
        double normAmp = radiusPx * Math.Sin(phase);
        return new Vector2(
            tangent.X * tangAmp + normal.X * normAmp,
            tangent.Y * tangAmp + normal.Y * normAmp);
    }

    private static Vector2 ComputeLocalTangent(
        ImmutableArray<ParticleBirth>.Builder births,
        int start,
        int endExclusive,
        int index,
        Vector2 fallback)
    {
        int prevIdx = Math.Max(start, index - 1);
        int nextIdx = Math.Min(endExclusive - 1, index + 1);
        double dx = births[nextIdx].BirthPosition.X - births[prevIdx].BirthPosition.X;
        double dy = births[nextIdx].BirthPosition.Y - births[prevIdx].BirthPosition.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq > 0.25)
        {
            double inv = 1.0 / Math.Sqrt(lenSq);
            return new Vector2(dx * inv, dy * inv);
        }
        return fallback;
    }

    private static double ResolveLineSweepProgress(
        BindingId bindingId,
        ImmutableArray<CursorGeometry> cursors,
        ImmutableArray<FrameToken> tokens)
    {
        if (!cursors.IsDefaultOrEmpty)
        {
            for (int i = 0; i < cursors.Length; i++)
            {
                if (cursors[i].Identity.BindingId == bindingId)
                {
                    return Math.Clamp(cursors[i].Progress, 0.0, 1.0);
                }
            }
        }

        int total = 0;
        int sung = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.BindingId != bindingId)
                continue;
            total++;
            if (tok.Performance.IsSung)
                sung++;
        }

        if (total > 0 && sung == total)
            return 1.0;

        return 0.0;
    }

    private static bool HasLineBinding(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Target.BindingId == bindingId)
                return true;
        }
        return false;
    }

    private static void SortSpineBirthsInPlace(ImmutableArray<ParticleBirth>.Builder list)
    {
        for (int i = 1; i < list.Count; i++)
        {
            var key = list[i];
            int j = i - 1;
            while (j >= 0 && CompareBirths(list[j], key) > 0)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    private static string TrackKey(ParticleBirth birth)
        => birth.Source.TrackId is { IsValid: true } tid ? tid.Value : birth.Source.BindingId.Value;

    private static int CompareBirths(ParticleBirth a, ParticleBirth b)
    {
        int trackCmp = StringComparer.Ordinal.Compare(TrackKey(a), TrackKey(b));
        if (trackCmp != 0)
            return trackCmp;
        int timeCmp = a.BirthUs.CompareTo(b.BirthUs);
        if (timeCmp != 0)
            return timeCmp;
        ulong sa = a.Id.Origin is ParticleOrigin.Continuous ca ? ca.SequenceStartingAt1 : 0UL;
        ulong sb = b.Id.Origin is ParticleOrigin.Continuous cb ? cb.SequenceStartingAt1 : 0UL;
        return sa.CompareTo(sb);
    }

    private static double SampleAudioEnergy(AudioFeatures audio, long timeUs, double fallbackBpm)
    {
        long clamped = Math.Max(0L, timeUs);
        var sample = audio.GetAt(clamped);
        if (sample.Availability == AudioAvailability.Available && sample.Values is { } values)
        {
            return Math.Clamp(0.55 * values.Pulse + 0.45 * values.BassLevel, 0.0, 1.0);
        }

        if (fallbackBpm > 0.0)
        {
            double beats = (clamped / 1_000_000.0) * (fallbackBpm / 60.0);
            double phase = beats - Math.Floor(beats);
            return Math.Clamp(0.25 + 0.55 * Math.Pow(1.0 - phase, 2.0), 0.0, 1.0);
        }

        return 0.25;
    }

    private static Vector2 NormalizeOrDefault(Vector2 v)
    {
        double len = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        if (len <= 1e-6)
            return new Vector2(1.0, 0.0);
        return new Vector2(v.X / len, v.Y / len);
    }

    private static ulong ParticleSeed(ParticleView particle)
    {
        ulong birth = unchecked((ulong)particle.BirthUs);
        if (particle.Id.Origin is ParticleOrigin.Burst burst)
            return birth ^ ((ulong)(burst.ParticleOrdinal + 1) * 0xBF58476D1CE4E5B9UL) ^ ((ulong)burst.PlanOrdinal * 0x94D049BB133111EBUL);
        return birth;
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * k, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * k, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * k, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }

    private static Affine2 BuildMoteTransform(Point2 center, double size, double angleRad)
    {
        double a = Math.Cos(angleRad) * size;
        double b = Math.Sin(angleRad) * size;
        double c = -b;
        double d = a;
        return new Affine2(a, b, c, d, center.X - (a + c) * 0.5, center.Y - (b + d) * 0.5);
    }
}
