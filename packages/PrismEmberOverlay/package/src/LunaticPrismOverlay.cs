using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record LunaticPrismOverlayData(
    ColorRgba LatticeColor,
    ColorRgba PrismColor,
    ColorRgba EmberColor,
    double LatticeOpacity,
    double Density,
    double PrismSpectrum,
    bool EnableAudioPulse,
    SpriteHandle CageSmall,
    SpriteHandle CageLarge,
    SpriteHandle CrestSmall,
    SpriteHandle CrestLarge,
    SpriteHandle ShardSmall,
    SpriteHandle ShardLarge,
    SpriteHandle PetalSmall,
    SpriteHandle PetalLarge,
    ImmutableArray<ColorRgba> JewelPalette,
    ImmutableDictionary<EventId, ulong> EventSeeds,
    ImmutableDictionary<LineId, ulong> LineSeeds) : PreparedEffect;

public sealed class LunaticPrismOverlay : IPureKaraokeEffect<LunaticPrismOverlayData>, IPureVisualEffect<LunaticPrismOverlayData>
{
    private const double FallbackBpm = 148.0;
    private const double BandHeightRatio = 1.20; // Tightly hugs base glyph height (~1.2x font height)

    private static readonly EmitterId ShardBurstEmitterId = new("shard_burst");
    private static readonly EmitterId EmberCursorEmitterId = new("ember_cursor");

    private static readonly OutputId LatticeBehindOut = new("lattice_behind");
    private static readonly OutputId CrystalsBehindOut = new("crystals_behind");
    private static readonly OutputId ShardsAboveOut = new("shards_above");
    private static readonly OutputId EmbersAboveOut = new("embers_above");

    private readonly record struct WorldRect(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Math.Max(1.0, Right - Left);
        public double Height => Math.Max(1.0, Bottom - Top);
        public double CenterX => (Left + Right) * 0.5;
        public double CenterY => (Top + Bottom) * 0.5;
    }

    public LunaticPrismOverlayData Declare(DeclareContext source)
    {
        ColorRgba latticeColor = source.Parameters.GetColor("latticeColor");
        ColorRgba prismColor = source.Parameters.GetColor("prismColor");
        ColorRgba emberColor = source.Parameters.GetColor("emberColor");
        double latticeOpacity = Math.Clamp(source.Parameters.GetNumber("latticeOpacity"), 0.0, 1.0);
        double density = Math.Clamp(source.Parameters.GetNumber("density"), 0.3, 1.8);
        double prismSpectrum = Math.Clamp(source.Parameters.GetNumber("prismSpectrum"), 0.0, 1.0);
        bool enableAudioPulse = source.Parameters.GetBoolean("enableAudioPulse");

        SpriteHandle cageSmall = source.Resources.GetSprite("prism-cage", "small");
        SpriteHandle cageLarge = source.Resources.GetSprite("prism-cage", "large");
        SpriteHandle crestSmall = source.Resources.GetSprite("gothic-crest", "small");
        SpriteHandle crestLarge = source.Resources.GetSprite("gothic-crest", "large");
        SpriteHandle shardSmall = source.Resources.GetSprite("crystal-shard", "small");
        SpriteHandle shardLarge = source.Resources.GetSprite("crystal-shard", "large");
        SpriteHandle petalSmall = source.Resources.GetSprite("crimson-petal", "small");
        SpriteHandle petalLarge = source.Resources.GetSprite("crimson-petal", "large");

        // Restrained 7-color Flandre jewel palette (low glare, high elegance)
        ImmutableArray<ColorRgba> jewelPalette =
        [
            new ColorRgba(0.92, 0.28, 0.38, 1.0), // Crimson Ruby
            new ColorRgba(0.95, 0.62, 0.36, 1.0), // Amber Topaz
            new ColorRgba(0.96, 0.86, 0.52, 1.0), // Moon Citrine
            new ColorRgba(0.54, 0.86, 0.72, 1.0), // Soft Emerald
            new ColorRgba(0.54, 0.82, 0.96, 1.0), // Ice Sapphire
            new ColorRgba(0.68, 0.60, 0.96, 1.0), // Twilight Amethyst
            new ColorRgba(0.92, 0.56, 0.80, 1.0), // Rose Quartz
        ];

        // 1. TokenStarted crystal shard & petal bursts (Custom rendered & font-size scaled in EvaluateVisuals)
        int burstCount = Math.Clamp((int)Math.Round(4.0 * density), 1, 7);
        var shardSpec = new ParticleSpec
        {
            LifetimeUs = 1_650_000L,
            SizePx = 18.0,
            Color = prismColor,
            SeedStreamKey = "lunatic_shards",
            SpreadPx = 10.0,
            Velocity = new Vector2(10.0, -14.0),
            Layer = OverlayLayer.AboveText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(3.0, -4.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, new CurveValue.ControlPoints([new(0.0, 0.0), new(0.55, 0.20), new(1.0, 1.0)])),
                Size = new ParticleAgeCurve(0.85, 1.12, Curves.EaseOutCurve),
            },
        };

        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        var eventSeedBuilder = ImmutableDictionary.CreateBuilder<EventId, ulong>();
        var lineSeedBuilder = ImmutableDictionary.CreateBuilder<LineId, ulong>();

        var events = source.Timeline.Events;
        ulong eventSeq = 1UL;
        ulong lineSeq = 1UL;

        for (int i = 0; i < events.Length; i++)
        {
            if (events[i] is TokenStarted started)
            {
                burstRows.Add(new BurstEventRow(
                    started.EventId,
                    burstCount,
                    new BurstAnchor.SourceToken(started.TokenId),
                    shardSpec));
                if (!eventSeedBuilder.ContainsKey(started.EventId))
                {
                    eventSeedBuilder.Add(started.EventId, eventSeq);
                }
                eventSeq++;
            }
            else if (events[i] is LinePerformanceStarted lineStarted)
            {
                if (!lineSeedBuilder.ContainsKey(lineStarted.LineId))
                {
                    lineSeedBuilder.Add(lineStarted.LineId, lineSeq);
                    lineSeq++;
                }
            }
        }

        var srcLines = source.Content.Lines;
        for (int i = 0; i < srcLines.Length; i++)
        {
            if (!lineSeedBuilder.ContainsKey(srcLines[i].Id))
            {
                lineSeedBuilder.Add(srcLines[i].Id, lineSeq);
                lineSeq++;
            }
        }

        var burstPlan = new EventBurstPlan(
            ShardBurstEmitterId,
            new TimelineSelector(TimelineEventKind.TokenStarted),
            burstRows.ToImmutable());

        // 2. Continuous golden-crimson embers along singing cursor (font-size scaled in EvaluateVisuals)
        long projDurUs = Math.Max(1_000_000L, source.ProjectDurationUs ?? 60_000_000L);
        var fullRange = new TimeRange(0L, projDurUs);
        double emberRate = Math.Clamp(22.0 * density, 8.0, 40.0);
        var emberSpec = new ParticleSpec
        {
            LifetimeUs = 1_150_000L,
            SizePx = 4.2,
            Color = emberColor,
            SeedStreamKey = "lunatic_embers",
            SpreadPx = 6.0,
            Velocity = new Vector2(8.0, -14.0),
            Layer = OverlayLayer.AboveText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(3.0, -8.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        var cursorPlan = new CursorEmissionPlan(
            EmberCursorEmitterId,
            new RateTrack([new RateSegment(fullRange, emberRate, emberRate)], [fullRange]),
            emberSpec,
            CursorAnchorMode.Baseline,
            new BridgePolicy(TransitionMode.Bridge, 220_000L, 1_000_000L, Curves.EaseOutCurve));

        return new LunaticPrismOverlayData(
            latticeColor,
            prismColor,
            emberColor,
            latticeOpacity,
            density,
            prismSpectrum,
            enableAudioPulse,
            cageSmall,
            cageLarge,
            crestSmall,
            crestLarge,
            shardSmall,
            shardLarge,
            petalSmall,
            petalLarge,
            jewelPalette,
            eventSeedBuilder.ToImmutable(),
            lineSeedBuilder.ToImmutable())
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(LatticeBehindOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(CrystalsBehindOut, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(ShardsAboveOut, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(EmbersAboveOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, LunaticPrismOverlayData data, TextOutput output)
    {
        // Strictly pure canvas overlay: zero text transform, opacity, fill, stroke, or lineExit interference!
    }

    public void EvaluateVisuals(in VisualFrame frame, LunaticPrismOverlayData data, VisualOutput output)
    {
        var latticeSegs = ImmutableArray.CreateBuilder<Segment>();
        var crystalsBehind = ImmutableArray.CreateBuilder<AtlasSprite>();
        var shardsAbove = ImmutableArray.CreateBuilder<AtlasSprite>();
        var embersAbove = ImmutableArray.CreateBuilder<Dot>();

        double timeSec = frame.TimeUs / 1_000_000.0;
        double beatPulse = SampleBeatPulse(in frame, data.EnableAudioPulse, timeSec);

        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Tokens;

        // === 1. Per-line font-adaptive 1.2x-height gothic stained-glass ribbon & crystal framing ===
        for (int l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(line.Target.BindingId);
            double lineEnv = ComputeLineEnvelope(frame.TimeUs, pres);
            if (lineEnv <= 0.005)
                continue;

            // Measure base glyphs ONLY (excluding Ruby) so vertical band scales strictly with true base font height!
            WorldRect baseBox = MeasureBaseGlyphRect(line, tokens);
            double fontH = Math.Max(16.0, baseBox.Height);

            ulong lineSeed = data.LineSeeds.ContainsKey(line.Target.LineId) ? data.LineSeeds[line.Target.LineId] : (ulong)(l + 1);
            double phase = frame.Random.GetUnitDouble("line-phase", lineSeed) * Math.PI * 2.0;

            if (data.LatticeOpacity > 0.01)
            {
                EmitGothicRibbonLattice(latticeSegs, baseBox, fontH, data, lineEnv, beatPulse, timeSec, phase);
            }

            EmitGothicCrestsAndCrystals(crystalsBehind, baseBox, fontH, data, lineEnv, beatPulse, timeSec, lineSeed, in frame);
        }

        // === 2. Font-size-adaptive perimeter shards, crimson petals & micro-embers ===
        var alive = frame.Particles.Alive;
        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            double lifeSpan = Math.Max(1.0, (double)(p.DeathUs - p.BirthUs));
            double age = Math.Clamp((frame.TimeUs - p.BirthUs) / lifeSpan, 0.0, 1.0);
            if (age <= 0.0 || age >= 1.0)
                continue;

            double fadeIn = Curves.EaseOut(Math.Clamp(age / 0.14, 0.0, 1.0));
            double fadeOut = Math.Clamp(1.0 - Curves.EaseOut(Math.Clamp((age - 0.35) / 0.65, 0.0, 1.0)), 0.0, 1.0);
            double alphaEnv = fadeIn * fadeOut;
            if (alphaEnv <= 0.01)
                continue;

            double fontH = ResolveParticleFontHeight(p, lines, tokens);
            if (p.Id.EmitterId == ShardBurstEmitterId)
            {
                EmitBurstShard(shardsAbove, crystalsBehind, embersAbove, p, fontH, age, alphaEnv, data, in frame);
            }
            else if (p.Id.EmitterId == EmberCursorEmitterId)
            {
                EmitCursorEmber(embersAbove, shardsAbove, p, fontH, age, alphaEnv, data, beatPulse, timeSec, in frame);
            }
        }

        // === 3. Font-adaptive baseline cursor ember glint ===
        if (frame.FinalGeometry.Playback.IsAvailable)
        {
            var cursors = frame.FinalGeometry.Playback.GetCursors(CursorAnchorMode.Baseline);
            for (int c = 0; c < cursors.Length; c++)
            {
                var cursor = cursors[c];
                double fontH = ResolveBindingFontHeight(cursor.BindingId, lines, tokens);
                double scale = Math.Clamp(fontH / 96.0, 0.35, 2.2);

                Point2 pos = cursor.Position;
                double haloAlpha = Math.Clamp(0.26 + 0.16 * beatPulse, 0.0, 0.45);
                double coreAlpha = Math.Clamp(0.58 + 0.22 * beatPulse, 0.0, 0.82);
                Point2 underPos = new(pos.X, pos.Y + 0.065 * fontH);
                embersAbove.Add(new Dot(underPos, (3.8 + 1.2 * beatPulse) * scale, WithAlpha(data.LatticeColor, haloAlpha)));
                embersAbove.Add(new Dot(underPos, (1.5 + 0.45 * beatPulse) * scale, WithAlpha(data.EmberColor, coreAlpha)));
            }
        }

        output.DrawSegments(LatticeBehindOut, latticeSegs.Count == 0 ? ImmutableArray<Segment>.Empty : latticeSegs.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(CrystalsBehindOut, crystalsBehind.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : crystalsBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawAtlasSprites(ShardsAboveOut, shardsAbove.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : shardsAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(EmbersAboveOut, embersAbove.Count == 0 ? ImmutableArray<Dot>.Empty : embersAbove.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitGothicRibbonLattice(
        ImmutableArray<Segment>.Builder segs,
        WorldRect baseBox,
        double fontH,
        LunaticPrismOverlayData data,
        double lineEnv,
        double beatPulse,
        double timeSec,
        double phase)
    {
        double baseOp = Math.Clamp(data.LatticeOpacity * lineEnv, 0.0, 0.88);
        double pulseBoost = 0.86 + 0.26 * beatPulse;

        // Strictly constrain total band height to ~1.20x base font height!
        double halfBandH = fontH * (BandHeightRatio * 0.5);
        double top = baseBox.CenterY - halfBandH;
        double bottom = baseBox.CenterY + halfBandH;
        double bandH = bottom - top;

        // Font-proportional horizontal extension & stroke thickness
        double padX = fontH * 0.72;
        double left = baseBox.Left - padX;
        double right = baseBox.Right + padX;
        double spanW = Math.Max(fontH * 1.2, right - left);

        double thinW = Math.Max(0.75, fontH * 0.011);
        double midW = Math.Max(1.05, fontH * 0.0155);
        double haloW = Math.Max(2.4, fontH * 0.040);

        double innerInsetY = bandH * 0.085;
        double innerTop = top + innerInsetY;
        double innerBottom = bottom - innerInsetY;
        double railInsetX = fontH * 0.26;
        double railL = left + railInsetX;
        double railR = right - railInsetX;

        // === A. Double-rail gothic filigree frame with spear-tip chevron end finials ===
        double railAlpha = Math.Clamp(baseOp * 0.54 * pulseBoost, 0.0, 0.62);
        double subRailAlpha = Math.Clamp(baseOp * 0.30 * pulseBoost, 0.0, 0.38);
        ColorRgba mainRailCol = WithAlpha(BlendColor(data.LatticeColor, data.PrismColor, 0.22), railAlpha);
        ColorRgba subRailCol = WithAlpha(data.LatticeColor, subRailAlpha);
        ColorRgba accentCol = WithAlpha(BlendColor(data.PrismColor, data.EmberColor, 0.25), Math.Clamp(railAlpha * 1.15, 0.0, 0.72));

        // Outer top & bottom main rails
        segs.Add(new Segment(new Point2(railL, top), new Point2(railR, top), midW, mainRailCol));
        segs.Add(new Segment(new Point2(railL, bottom), new Point2(railR, bottom), midW, mainRailCol));

        // Inner parallel filigree rails
        double innerL = railL + fontH * 0.16;
        double innerR = railR - fontH * 0.16;
        if (innerR > innerL + fontH * 0.2)
        {
            segs.Add(new Segment(new Point2(innerL, innerTop), new Point2(innerR, innerTop), thinW, subRailCol));
            segs.Add(new Segment(new Point2(innerL, innerBottom), new Point2(innerR, innerBottom), thinW, subRailCol));
        }

        // Tapered gothic chevron / spear-tip end brackets enclosing the flanking crystals
        double midY = baseBox.CenterY;
        Point2 tipL = new(left - fontH * 0.14, midY);
        Point2 tipR = new(right + fontH * 0.14, midY);

        segs.Add(new Segment(new Point2(railL, top), tipL, midW, mainRailCol));
        segs.Add(new Segment(new Point2(railL, bottom), tipL, midW, mainRailCol));
        segs.Add(new Segment(new Point2(railR, top), tipR, midW, mainRailCol));
        segs.Add(new Segment(new Point2(railR, bottom), tipR, midW, mainRailCol));

        // Inner nested chevron echoes for ornate stained-glass silhouette
        double innerTipOffset = fontH * 0.14;
        Point2 inTipL = new(left + innerTipOffset, midY);
        Point2 inTipR = new(right - innerTipOffset, midY);
        segs.Add(new Segment(new Point2(innerL, innerTop), inTipL, thinW, subRailCol));
        segs.Add(new Segment(new Point2(innerL, innerBottom), inTipL, thinW, subRailCol));
        segs.Add(new Segment(new Point2(innerR, innerTop), inTipR, thinW, subRailCol));
        segs.Add(new Segment(new Point2(innerR, innerBottom), inTipR, thinW, subRailCol));

        // Ornate spear-point diamond finials on outer tips
        double tipDiamondR = fontH * 0.065;
        EmitDiamond(segs, tipL, tipDiamondR, thinW, accentCol);
        EmitDiamond(segs, tipR, tipDiamondR, thinW, accentCol);
        EmitDiamond(segs, new Point2(railL, top), tipDiamondR * 0.72, thinW, accentCol);
        EmitDiamond(segs, new Point2(railR, top), tipDiamondR * 0.72, thinW, accentCol);
        EmitDiamond(segs, new Point2(railL, bottom), tipDiamondR * 0.72, thinW, accentCol);
        EmitDiamond(segs, new Point2(railR, bottom), tipDiamondR * 0.72, thinW, accentCol);

        // === B. Continuous stained-glass gothic diamond trellis strictly inside [innerTop, innerBottom] ===
        double trellisSpan = Math.Max(fontH * 0.5, innerR - innerL);
        double targetCellW = fontH * 0.92;
        int cells = Math.Clamp((int)Math.Round(trellisSpan / targetCellW), 2, 18);
        double cellW = trellisSpan / cells;
        double studR = fontH * 0.042;
        double cuspH = bandH * 0.14;

        for (int c = 0; c < cells; c++)
        {
            double x0 = innerL + c * cellW;
            double x1 = x0 + cellW;
            double xm = (x0 + x1) * 0.5;

            // Gently dim trellis behind center glyphs for maximum readability, slightly richer toward flanks
            double normCenter = Math.Abs(((c + 0.5) / cells) - 0.5) * 2.0; // 0 at center, 1 at edges
            double cellWeight = 0.58 + 0.42 * normCenter;
            double trellisA = Math.Clamp(baseOp * 0.28 * pulseBoost * cellWeight, 0.0, 0.36);
            ColorRgba trellisCol = WithAlpha(data.LatticeColor, trellisA);
            ColorRgba highlightCol = WithAlpha(BlendColor(data.LatticeColor, data.PrismColor, 0.42), trellisA * 0.85);

            // Diamond stained-glass leadwork: (x0, midY) -> (xm, innerTop) -> (x1, midY) -> (xm, innerBottom) -> (x0, midY)
            segs.Add(new Segment(new Point2(x0, midY), new Point2(xm, innerTop), thinW, trellisCol));
            segs.Add(new Segment(new Point2(xm, innerTop), new Point2(x1, midY), thinW, trellisCol));
            segs.Add(new Segment(new Point2(x1, midY), new Point2(xm, innerBottom), thinW, trellisCol));
            segs.Add(new Segment(new Point2(xm, innerBottom), new Point2(x0, midY), thinW, trellisCol));

            // Delicate inner gothic arch / lancet cusp ticks along top & bottom edges
            segs.Add(new Segment(new Point2(xm, top), new Point2(xm, innerTop + cuspH), thinW, highlightCol));
            segs.Add(new Segment(new Point2(xm, bottom), new Point2(xm, innerBottom - cuspH), thinW, highlightCol));

            // Tiny diamond rivet studs on every cell crown along outer rails
            EmitDiamond(segs, new Point2(xm, top), studR, thinW, WithAlpha(data.PrismColor, trellisA * 1.45));
            EmitDiamond(segs, new Point2(xm, bottom), studR, thinW, WithAlpha(data.PrismColor, trellisA * 1.45));

            // Subtle vertical hairline divider at alternate diamond nodes
            if (c > 0 && c % 2 == 0)
            {
                segs.Add(new Segment(new Point2(x0, innerTop), new Point2(x0, innerBottom), thinW * 0.85, WithAlpha(data.LatticeColor, trellisA * 0.55)));
                EmitDiamond(segs, new Point2(x0, midY), studR * 0.85, thinW * 0.9, WithAlpha(data.EmberColor, trellisA * 1.15));
            }
        }

        // === C. Clipped PV-style crimson laser cross-beams strictly bounded inside [top, bottom] ===
        int beamPairs = Math.Clamp((int)Math.Round(spanW / (fontH * 3.4)), 2, 5);
        double drift = Math.Sin(timeSec * 0.55 + phase) * (fontH * 0.16);
        double beamSlant = bandH * 0.72; // Strict 1.2x-height vertical bounds!

        for (int k = 0; k < beamPairs; k++)
        {
            double frac = (k + 0.5) / beamPairs;
            double cx = railL + (railR - railL) * (0.12 + 0.76 * frac) + drift * (k % 2 == 0 ? 1.0 : -0.8);

            double xA0 = Math.Clamp(cx - beamSlant, railL, railR);
            double xA1 = Math.Clamp(cx + beamSlant, railL, railR);
            double xB0 = Math.Clamp(cx - beamSlant * 0.82, railL, railR);
            double xB1 = Math.Clamp(cx + beamSlant * 0.82, railL, railR);

            double edgeWeight = 0.72 + 0.28 * Math.Abs(frac - 0.5) * 2.0;
            double haloA = Math.Clamp(baseOp * 0.20 * pulseBoost * edgeWeight, 0.0, 0.26);
            double coreA = Math.Clamp(baseOp * 0.48 * pulseBoost * edgeWeight, 0.0, 0.54);

            Point2 a0 = new(xA0, top);
            Point2 a1 = new(xA1, bottom);
            segs.Add(new Segment(a0, a1, haloW, WithAlpha(data.LatticeColor, haloA)));
            segs.Add(new Segment(a0, a1, midW, WithAlpha(BlendColor(data.LatticeColor, data.PrismColor, 0.36), coreA)));

            Point2 b0 = new(xB0, bottom);
            Point2 b1 = new(xB1, top);
            segs.Add(new Segment(b0, b1, haloW * 0.82, WithAlpha(data.LatticeColor, haloA * 0.78)));
            segs.Add(new Segment(b0, b1, thinW, WithAlpha(BlendColor(data.LatticeColor, data.PrismColor, 0.28), coreA * 0.76)));
        }
    }

    private static void EmitGothicCrestsAndCrystals(
        ImmutableArray<AtlasSprite>.Builder behindSprites,
        WorldRect baseBox,
        double fontH,
        LunaticPrismOverlayData data,
        double lineEnv,
        double beatPulse,
        double timeSec,
        ulong lineSeed,
        in VisualFrame frame)
    {
        double baseOp = Math.Clamp(lineEnv * (0.30 + 0.42 * data.LatticeOpacity), 0.0, 0.74);
        if (baseOp <= 0.01)
            return;

        double scalePulse = 1.0 + 0.032 * beatPulse;

        // 1. Subtle gothic moon-rose stained-glass medallion centered behind the lyric ribbon (strictly <= 1.12x fontH)
        double crestSize = fontH * 1.08 * scalePulse;
        double crestRot = timeSec * 0.08 * ((lineSeed % 2UL == 0UL) ? 1.0 : -1.0);
        ColorRgba crestTint = WithAlpha(BlendColor(data.LatticeColor, data.PrismColor, 0.45), baseOp * 0.40);
        SpriteHandle crestSprite = crestSize > 96.0 ? data.CrestLarge : data.CrestSmall;
        behindSprites.Add(new AtlasSprite(crestSprite, BuildSpriteTransform(baseBox.CenterX, baseBox.CenterY, crestSize, crestSize, crestRot), crestTint));

        // On wider lines, add two smaller companion medallions near 20% and 80% span
        if (baseBox.Width > fontH * 5.2)
        {
            double subSize = fontH * 0.76 * scalePulse;
            ColorRgba subTint = WithAlpha(BlendColor(data.PrismColor, data.LatticeColor, 0.52), baseOp * 0.32);
            SpriteHandle subSprite = subSize > 96.0 ? data.CrestLarge : data.CrestSmall;
            behindSprites.Add(new AtlasSprite(subSprite, BuildSpriteTransform(baseBox.Left + baseBox.Width * 0.18, baseBox.CenterY, subSize, subSize, -crestRot * 1.3), subTint));
            behindSprites.Add(new AtlasSprite(subSprite, BuildSpriteTransform(baseBox.Left + baseBox.Width * 0.82, baseBox.CenterY, subSize, subSize, crestRot * 1.3 + 0.7), subTint));
        }

        // 2. Flanking octahedral crystal cages strictly proportional to fontH (height = 0.90x fontH, fits inside 1.2x band!)
        double padX = fontH * 0.46;
        double leftBob = Math.Sin(timeSec * 1.15 + lineSeed * 1.3) * (fontH * 0.055);
        double rightBob = Math.Cos(timeSec * 1.05 + lineSeed * 2.1) * (fontH * 0.055);

        double leftH = fontH * 0.90 * scalePulse;
        double rightH = fontH * 0.82 * scalePulse;
        SpriteHandle cageSprite = leftH > 80.0 ? data.CageLarge : data.CageSmall;

        ColorRgba cageTintL = WithAlpha(BlendColor(data.PrismColor, data.LatticeColor, 0.30), baseOp * 0.90);
        ColorRgba cageTintR = WithAlpha(BlendColor(data.PrismColor, data.EmberColor, 0.24), baseOp * 0.82);

        behindSprites.Add(new AtlasSprite(
            cageSprite,
            BuildSpriteTransform(baseBox.Left - padX, baseBox.CenterY + leftBob, leftH * 0.68, leftH, 0.08 * Math.Sin(timeSec * 0.8 + lineSeed)),
            cageTintL));

        behindSprites.Add(new AtlasSprite(
            cageSprite,
            BuildSpriteTransform(baseBox.Right + padX, baseBox.CenterY + rightBob, rightH * 0.68, rightH, -0.09 * Math.Cos(timeSec * 0.75 + lineSeed * 1.7)),
            cageTintR));

        // 3. Tiny ambient crystal splinters drifting gently right along the 1.2x ribbon rails
        int ambientShards = Math.Clamp((int)Math.Round(3.0 * data.Density), 2, 5);
        for (int k = 0; k < ambientShards; k++)
        {
            ulong sKey = lineSeed * 31UL + (ulong)(k + 1);
            double rx = frame.Random.GetUnitDouble("amb-x", sKey);
            double ry = frame.Random.GetUnitDouble("amb-y", sKey);
            double rCol = frame.Random.GetUnitDouble("amb-col", sKey);

            double x = baseBox.Left + baseBox.Width * (0.08 + 0.84 * rx) + Math.Sin(timeSec * 0.65 + k * 1.9) * (fontH * 0.12);
            double edgeSign = (k % 2 == 0) ? -1.0 : 1.0;
            // Stay tightly inside +/- 0.56x fontH so ambient shards never bleed into adjacent lines!
            double y = baseBox.CenterY + edgeSign * (fontH * (0.42 + 0.13 * ry)) + Math.Cos(timeSec * 0.8 + k * 2.3) * (fontH * 0.03);
            double sz = fontH * (0.14 + 0.10 * ry);
            double rot = timeSec * (0.22 * edgeSign) + k * 1.25;

            ColorRgba col = WithAlpha(PickJewelTint(data, rCol, 0.58), baseOp * 0.66);
            behindSprites.Add(new AtlasSprite(data.ShardSmall, BuildSpriteTransform(x, y, sz * 0.74, sz, rot), col));
        }
    }

    private static void EmitBurstShard(
        ImmutableArray<AtlasSprite>.Builder aboveSprites,
        ImmutableArray<AtlasSprite>.Builder behindSprites,
        ImmutableArray<Dot>.Builder embers,
        ParticleView p,
        double fontH,
        double age,
        double alphaEnv,
        LunaticPrismOverlayData data,
        in VisualFrame frame)
    {
        ulong hashSeed = ComputeParticleSeed(p, data);
        double rAngle = frame.Random.GetUnitDouble("sh-ang", hashSeed);
        double rType = frame.Random.GetUnitDouble("sh-type", hashSeed);
        double rJewel = frame.Random.GetUnitDouble("sh-col", hashSeed);
        double rSide = frame.Random.GetUnitDouble("sh-side", hashSeed);

        double scale = Math.Clamp(fontH / 96.0, 0.35, 2.2);

        // Push shards outward strictly proportional to fontH (stays inside ~0.62x fontH from line center!)
        double vertSign = rSide < 0.5 ? -1.0 : 1.0;
        double easeOut = Curves.EaseOut(age);
        double pushY = vertSign * fontH * (0.24 + 0.34 * easeOut);
        double driftX = (rAngle - 0.5) * fontH * 0.34 * easeOut;

        // Re-center particle drift around birth position scaled to fontH so velocity never overshoots on small fonts
        double rawDx = (p.Position.X - p.Birth.BirthPosition.X) * scale;
        double rawDy = (p.Position.Y - p.Birth.BirthPosition.Y) * scale * 0.55;

        double wx = p.Birth.BirthPosition.X + rawDx + driftX;
        double wy = p.Birth.BirthPosition.Y + rawDy + pushY;
        double rot = (rAngle * Math.PI * 2.0) + vertSign * age * (1.8 + rType * 1.4);

        bool isPetal = rType > 0.58;
        double size = Math.Max(4.5, fontH * (isPetal ? 0.21 : 0.19) * (0.76 + 0.42 * rAngle));
        double finalAlpha = Math.Clamp(alphaEnv * 0.84, 0.0, 0.86);

        ColorRgba tint = isPetal
            ? WithAlpha(BlendColor(data.LatticeColor, data.EmberColor, 0.28 + 0.35 * rJewel), finalAlpha)
            : WithAlpha(PickJewelTint(data, rJewel, 1.0), finalAlpha);

        SpriteHandle sprite = isPetal
            ? (size > 26.0 ? data.PetalLarge : data.PetalSmall)
            : (size > 26.0 ? data.ShardLarge : data.ShardSmall);

        Affine2 mat = BuildSpriteTransform(wx, wy, size * 0.76, size, rot);
        if (rSide < 0.35 || rSide > 0.65)
        {
            aboveSprites.Add(new AtlasSprite(sprite, mat, tint));
        }
        else
        {
            behindSprites.Add(new AtlasSprite(sprite, mat, WithAlpha(tint, finalAlpha * 0.82)));
        }

        if (age < 0.45 && rType < 0.35)
        {
            double gAlpha = Math.Clamp((1.0 - age / 0.45) * 0.70, 0.0, 0.74);
            embers.Add(new Dot(new Point2(wx, wy), Math.Max(0.75, (1.3 + 0.7 * (1.0 - age)) * scale), WithAlpha(data.EmberColor, gAlpha)));
        }
    }

    private static void EmitCursorEmber(
        ImmutableArray<Dot>.Builder embers,
        ImmutableArray<AtlasSprite>.Builder aboveSprites,
        ParticleView p,
        double fontH,
        double age,
        double alphaEnv,
        LunaticPrismOverlayData data,
        double beatPulse,
        double timeSec,
        in VisualFrame frame)
    {
        ulong seed = ComputeParticleSeed(p, data);
        double rKind = frame.Random.GetUnitDouble("em-kind", seed);
        double rSway = frame.Random.GetUnitDouble("em-sway", seed);
        double rHue = frame.Random.GetUnitDouble("em-hue", seed);

        double scale = Math.Clamp(fontH / 96.0, 0.35, 2.2);
        double swayX = Math.Sin(timeSec * (2.2 + rSway * 1.8) + rKind * 6.2831853) * fontH * (0.05 + 0.08 * age);

        double rawDx = (p.Position.X - p.Birth.BirthPosition.X) * scale;
        double rawDy = (p.Position.Y - p.Birth.BirthPosition.Y) * scale;

        double wx = p.Birth.BirthPosition.X + rawDx + swayX;
        double wy = p.Birth.BirthPosition.Y + rawDy + fontH * (0.08 - 0.14 * age);

        double radius = Math.Max(0.75, (p.SizePx * 0.42 * scale) * (0.65 + 0.65 * rSway) * (1.0 - 0.35 * age));
        double alpha = Math.Clamp(alphaEnv * (0.66 + 0.18 * beatPulse), 0.0, 0.84);

        ColorRgba col = rHue < 0.58
            ? BlendColor(data.EmberColor, data.LatticeColor, rHue * 0.65)
            : BlendColor(data.LatticeColor, data.PrismColor, (rHue - 0.58) * 1.4);

        embers.Add(new Dot(new Point2(wx, wy), radius, WithAlpha(col, alpha)));

        if (rKind > 0.84)
        {
            double pSize = Math.Max(4.5, fontH * (0.10 + 0.06 * rSway));
            double rot = rKind * 6.28 + age * 2.1;
            aboveSprites.Add(new AtlasSprite(
                data.PetalSmall,
                BuildSpriteTransform(wx, wy + fontH * 0.05, pSize * 0.72, pSize, rot),
                WithAlpha(BlendColor(data.LatticeColor, data.EmberColor, 0.45), alpha * 0.74)));
        }
    }

    private static WorldRect MeasureBaseGlyphRect(LineGeometrySample line, ImmutableArray<TokenGeometrySample> tokens)
    {
        bool found = false;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        BindingId bindingId = line.Target.BindingId;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            if (tok.WithRuby.BindingId != bindingId)
                continue;

            // Use BaseGeometry (excludes Ruby!) and prefer InkBounds height when present for tight true glyph height
            Rect2 localBox = tok.BaseGeometry.AdvanceBounds;
            Rect2? ink = tok.BaseGeometry.InkBounds;
            double topY = ink is { } ib ? Math.Min(ib.Top, localBox.Top + localBox.Height * 0.12) : localBox.Top;
            double botY = ink is { } ib2 ? Math.Max(ib2.Bottom, localBox.Bottom - localBox.Height * 0.10) : localBox.Bottom;

            Point2 p0 = tok.BaseGeometry.MapPoint(new Point2(localBox.Left, topY));
            Point2 p1 = tok.BaseGeometry.MapPoint(new Point2(localBox.Right, topY));
            Point2 p2 = tok.BaseGeometry.MapPoint(new Point2(localBox.Right, botY));
            Point2 p3 = tok.BaseGeometry.MapPoint(new Point2(localBox.Left, botY));

            minX = Math.Min(minX, Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)));
            maxX = Math.Max(maxX, Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)));
            minY = Math.Min(minY, Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)));
            maxY = Math.Max(maxY, Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
            found = true;
        }

        if (found && maxX > minX && maxY > minY)
        {
            return new WorldRect(minX, minY, maxX, maxY);
        }

        return MapLineWorldRect(line);
    }

    private static double ResolveParticleFontHeight(
        ParticleView p,
        ImmutableArray<LineGeometrySample> lines,
        ImmutableArray<TokenGeometrySample> tokens)
    {
        return ResolveBindingFontHeight(p.Source.BindingId, lines, tokens);
    }

    private static double ResolveBindingFontHeight(
        BindingId bindingId,
        ImmutableArray<LineGeometrySample> lines,
        ImmutableArray<TokenGeometrySample> tokens)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Target.BindingId == bindingId)
            {
                return Math.Max(16.0, MeasureBaseGlyphRect(lines[i], tokens).Height);
            }
        }
        if (lines.Length > 0)
        {
            return Math.Max(16.0, MeasureBaseGlyphRect(lines[0], tokens).Height);
        }
        return 80.0;
    }

    private static void EmitDiamond(ImmutableArray<Segment>.Builder segs, Point2 c, double r, double width, ColorRgba col)
    {
        double rx = r * 0.78;
        Point2 t = new(c.X, c.Y - r);
        Point2 ri = new(c.X + rx, c.Y);
        Point2 b = new(c.X, c.Y + r);
        Point2 le = new(c.X - rx, c.Y);
        segs.Add(new Segment(t, ri, width, col));
        segs.Add(new Segment(ri, b, width, col));
        segs.Add(new Segment(b, le, width, col));
        segs.Add(new Segment(le, t, width, col));
    }

    private static ColorRgba PickJewelTint(LunaticPrismOverlayData data, double unitRand, double spectrumWeight)
    {
        int idx = Math.Clamp((int)Math.Floor(unitRand * data.JewelPalette.Length), 0, data.JewelPalette.Length - 1);
        ColorRgba jewel = data.JewelPalette[idx];
        double mixAmt = Math.Clamp(data.PrismSpectrum * spectrumWeight, 0.0, 1.0);
        return BlendColor(data.PrismColor, jewel, mixAmt);
    }

    private static ulong ComputeParticleSeed(ParticleView p, LunaticPrismOverlayData data)
    {
        ulong baseSeed = (ulong)(p.BirthUs ^ (p.DeathUs * 31L));
        if (p.Birth.EventId is { } eid && data.EventSeeds.ContainsKey(eid))
        {
            baseSeed ^= data.EventSeeds[eid] * 2654435761UL;
        }
        return baseSeed ^ (ulong)((long)Math.Round(p.Birth.BirthPosition.X * 13.0) * 1000003L) ^ (ulong)((long)Math.Round(p.Birth.BirthPosition.Y * 17.0) * 9176L);
    }

    private static double SampleBeatPulse(in VisualFrame frame, bool enableAudio, double timeSec)
    {
        if (enableAudio)
        {
            var sample = frame.Audio.GetAt(frame.TimeUs);
            if (sample.Availability == AudioAvailability.Available && sample.Values is { } v)
            {
                return Math.Clamp(v.Pulse * 0.70 + v.BassLevel * 0.30, 0.0, 1.0);
            }
        }
        double phase = (timeSec * (FallbackBpm / 60.0)) % 1.0;
        return Math.Pow(Math.Max(0.0, 1.0 - phase * 2.2), 2.0) * 0.45;
    }

    private static double ComputeLineEnvelope(long timeUs, SourcePresentationLoad? pres)
    {
        if (pres is null)
            return 1.0;

        double fadeIn = Curves.EaseOut(Math.Clamp((timeUs - pres.RevealTimeUs) / 320_000.0, 0.0, 1.0));
        if (pres.HideTimeUs is { } hideUs)
        {
            if (timeUs >= hideUs)
            {
                return Math.Clamp(1.0 - (timeUs - hideUs) / 280_000.0, 0.0, 1.0);
            }
            double remUs = hideUs - timeUs;
            if (remUs < 220_000.0)
            {
                return Math.Clamp(fadeIn * (remUs / 220_000.0), 0.0, 1.0);
            }
        }
        return fadeIn;
    }

    private static WorldRect MapLineWorldRect(LineGeometrySample line)
    {
        Rect2 local = line.BaseGeometry.AdvanceBounds;
        Point2 p0 = line.BaseGeometry.MapPoint(new Point2(local.Left, local.Top));
        Point2 p1 = line.BaseGeometry.MapPoint(new Point2(local.Right, local.Top));
        Point2 p2 = line.BaseGeometry.MapPoint(new Point2(local.Right, local.Bottom));
        Point2 p3 = line.BaseGeometry.MapPoint(new Point2(local.Left, local.Bottom));

        double minX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
        double maxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
        double minY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
        double maxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
        return new WorldRect(minX, minY, maxX, maxY);
    }

    private static Affine2 BuildSpriteTransform(double cx, double cy, double width, double height, double rotRad)
    {
        double w = Math.Max(2.0, width);
        double h = Math.Max(2.0, height);
        double c = Math.Cos(rotRad);
        double s = Math.Sin(rotRad);

        double a = c * w;
        double b = s * w;
        double mc = -s * h;
        double d = c * h;
        double tx = cx - 0.5 * (a + mc);
        double ty = cy - 0.5 * (b + d);
        return new Affine2(a, b, mc, d, tx, ty);
    }

    private static ColorRgba WithAlpha(ColorRgba c, double alpha)
        => new(c.Red, c.Green, c.Blue, Math.Clamp(alpha, 0.0, 1.0));

    private static ColorRgba BlendColor(ColorRgba a, ColorRgba b, double t)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * u, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * u, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * u, 0.0, 1.0),
            Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * u, 0.0, 1.0));
    }
}
