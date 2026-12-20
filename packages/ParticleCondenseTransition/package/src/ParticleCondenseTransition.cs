using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ParticleCondenseTransitionData(
    long EnterDurationUs,
    long ExitDurationUs,
    double GatherRatio,
    int ParticlesPerChar,
    double CloudSpreadPx,
    ColorRgba PrimaryColor,
    ColorRgba AccentColor,
    double FlareIntensity,
    double StreakStrength,
    double CanvasScale,
    SpriteHandle FlareSmall,
    SpriteHandle FlareLarge,
    ImmutableArray<GraphBindingValue> CondenseTable,
    ImmutableArray<GlowValue> FlashGlowTable,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableDictionary<LineId, int> LineSeedLanes) : PreparedEffect;

public sealed class ParticleCondenseTransition
    : IPureKaraokeEffect<ParticleCondenseTransitionData>,
      IPureVisualEffect<ParticleCondenseTransitionData>
{
    private const int GraphSteps = 48;
    private const int GlowSteps = 32;
    private const int SeedLanes = 4;

    private static readonly OutputId StreaksOut = new("streaks");
    private static readonly OutputId ParticlesOut = new("particles");
    private static readonly OutputId FlaresOut = new("flares");

    public ParticleCondenseTransitionData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long enterDurationUs = Math.Clamp(p.GetDuration("enterDuration"), 280_000L, 1_800_000L);
        long exitDurationUs = Math.Clamp(p.GetDuration("exitDuration"), 280_000L, 1_500_000L);
        double gatherRatio = Math.Clamp(p.GetNumber("gatherRatio"), 0.25, 0.82);
        int particlesPerChar = (int)Math.Clamp(p.GetInteger("particlesPerChar"), 30L, 240L);
        double cloudSpreadPx = Math.Clamp(p.GetNumber("cloudSpreadPx"), 24.0, 180.0);
        ColorRgba primaryColor = p.GetColor("primaryColor");
        ColorRgba accentColor = p.GetColor("accentColor");
        double flareIntensity = Math.Clamp(p.GetNumber("flareIntensity"), 0.0, 1.6);
        double streakStrength = Math.Clamp(p.GetNumber("streakStrength"), 0.0, 1.5);

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double cellPx = Math.Max(3.2, 4.4 * canvasScale);

        SpriteHandle flareSmall = source.Resources.GetSprite("star-flare", "small");
        SpriteHandle flareLarge = source.Resources.GetSprite("star-flare", "large");
        GraphHandle graph = source.Resources.GetGraph("condense-glyph");

        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        // Prebuild quantized GraphBindingValue lookup table: [lane * (GraphSteps + 1) + step]
        // step 0 = fully solid (no shatter, slight flash); step GraphSteps = completely shattered into stardust
        var graphBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(SeedLanes * (GraphSteps + 1));
        for (int lane = 0; lane < SeedLanes; lane++)
        {
            double seedOffset = lane * 1.93 + 0.41;
            for (int s = 0; s <= GraphSteps; s++)
            {
                double shatter = s / (double)GraphSteps;
                // Peak impact flash right as glyphs solidify/fracture (shatter ~ 0.12..0.45)
                double flashPeak = Math.Exp(-Math.Pow((shatter - 0.22) / 0.20, 2.0)) * flareIntensity;
                var uniforms = new GraphUniformValues([
                    new(("condense", "shatter"), UniformValue.Float(shatter)),
                    new(("condense", "flash"), UniformValue.Float(flashPeak)),
                    new(("condense", "cellPx"), UniformValue.Float(cellPx)),
                    new(("condense", "primaryColor"), UniformValue.Color(primaryColor)),
                    new(("condense", "accentColor"), UniformValue.Color(accentColor)),
                    new(("condense", "seedOffset"), UniformValue.Float(seedOffset)),
                ]);
                graphBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
            }
        }

        // Prebuild GlowValue table for the condensation / fracture burst bloom
        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double k = i / (double)GlowSteps;
            ColorRgba gCol = ColorRgba.Lerp(primaryColor, accentColor, 0.28 * (1.0 - k));
            glowBuilder.Add(new GlowValue(
                gCol,
                Math.Clamp(k * 0.95 * Math.Min(1.2, flareIntensity), 0.0, 1.0),
                (6.0 + 20.0 * k) * canvasScale,
                (0.5 + 2.5 * k) * canvasScale));
        }

        // Deterministic per-token seeds and per-line lanes
        var tokenSeedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            ulong h = (ulong)(i + 1) * 0x9E3779B97F4A7C15UL ^ 0x517CC1B727220A95UL;
            tokenSeedBuilder[tokens[i].Id] = h;
        }

        var lineLaneBuilder = ImmutableDictionary.CreateBuilder<LineId, int>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            lineLaneBuilder[lines[i].Id] = i % SeedLanes;
        }

        return new ParticleCondenseTransitionData(
            enterDurationUs,
            exitDurationUs,
            gatherRatio,
            particlesPerChar,
            cloudSpreadPx * canvasScale,
            primaryColor,
            accentColor,
            flareIntensity,
            streakStrength,
            canvasScale,
            flareSmall,
            flareLarge,
            graphBuilder.MoveToImmutable(),
            glowBuilder.MoveToImmutable(),
            tokenSeedBuilder.ToImmutable(),
            lineLaneBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(StreaksOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(ParticlesOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FlaresOut, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ParticleCondenseTransitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int lane = data.LineSeedLanes.ContainsKey(token.LineId) ? data.LineSeedLanes[token.LineId] : 0;

            TextLineLoad? load = null;
            for (int l = 0; l < loads.Length; l++)
            {
                if (loads[l].Line.BindingId == token.BindingId)
                {
                    load = loads[l];
                    break;
                }
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;

            // --- EXIT REPLICA: instantaneous shatter into particles ---
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long hideUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                long effExitUs = Math.Max(120_000L, Math.Min(data.ExitDurationUs, load.ExitDurationUs > 0 ? load.ExitDurationUs : data.ExitDurationUs));
                double exitU = Math.Clamp((frame.TimeUs - hideUs) / (double)effExitUs, 0.0, 1.0);

                // Glyph shatters cleanly in the first 30% of exit duration
                double shatterWin = Math.Clamp(exitU / 0.30, 0.0, 1.0);
                if (shatterWin >= 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                // Rapid shatter curve (stays bright for 2 frames then snaps apart)
                double shatter = Math.Pow(shatterWin, 0.72);
                double opacity = Math.Clamp(1.0 - Math.Pow(shatterWin, 1.85), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, opacity);

                int step = Math.Clamp((int)Math.Round(shatter * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.CondenseTable[lane * (GraphSteps + 1) + step]);

                double flashGlow = Math.Sin(shatterWin * Math.PI) * (1.0 - shatterWin * 0.4);
                int glowIdx = Math.Clamp((int)Math.Round(flashGlow * GlowSteps), 0, GlowSteps);
                if (glowIdx > 0)
                {
                    output.SetGlow(token.WithRuby, TextState.Both, data.FlashGlowTable[glowIdx]);
                }

                // Slight outward expansion snap as glyph shatters
                for (int g = 0; g < geometries.Length; g++)
                {
                    var geom = geometries[g];
                    if (geom.WithRuby != token.WithRuby || !geom.BaseGeometry.CanTransformIndependently)
                        continue;

                    double sc = 1.0 + 0.055 * shatterWin;
                    Point2 c = geom.BaseGeometry.AdvanceBounds.Center;
                    output.AppendTransform(token.WithRuby, ScaleAbout(c, sc, sc));
                    break;
                }
                continue;
            }

            // --- ENTER: particles gather first, then instantaneously condense into solid glyph ---
            long availUs = pres?.HideTimeUs is { } hUs && hUs > revealUs
                ? Math.Max(180_000L, (long)((hUs - revealUs) * 0.85))
                : data.EnterDurationUs;
            long effEnterUs = Math.Min(data.EnterDurationUs, availUs);
            double enterU = Math.Clamp((frame.TimeUs - revealUs) / (double)effEnterUs, 0.0, 1.0);

            if (enterU >= 1.0)
            {
                continue;
            }

            double snapStart = data.GatherRatio;
            if (enterU < snapStart)
            {
                // Act 1: pure particle swarm phase — keep glyph completely hidden!
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            // Act 2: instantaneous magnetic condensation window
            double s = Math.Clamp((enterU - snapStart) / Math.Max(0.05, 1.0 - snapStart), 0.0, 1.0);

            // Glyph stays invisible during early whip-in (s < 0.34), then snaps solid over s in [0.34..0.82]
            if (s < 0.34)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double formT = Math.Clamp((s - 0.34) / 0.48, 0.0, 1.0);
            double shatterAmt = Math.Pow(1.0 - formT, 1.35);
            double alpha = Math.Clamp(Math.Pow(formT, 0.65), 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, alpha);

            if (s < 0.96)
            {
                int step = Math.Clamp((int)Math.Round(shatterAmt * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.CondenseTable[lane * (GraphSteps + 1) + step]);
            }

            // Impact condensation flash bloom peaking right at solidification (s ~ 0.72)
            double impactFlash = Math.Exp(-Math.Pow((s - 0.74) / 0.16, 2.0));
            int gIdx = Math.Clamp((int)Math.Round(impactFlash * GlowSteps), 0, GlowSteps);
            if (gIdx > 0)
            {
                output.SetGlow(token.WithRuby, TextState.Both, data.FlashGlowTable[gIdx]);
            }

            // Snappy magnetic lock-in micro scale (1.08 -> 0.985 -> 1.00)
            for (int g = 0; g < geometries.Length; g++)
            {
                var geom = geometries[g];
                if (geom.WithRuby != token.WithRuby || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                double lockBounce = 1.0 + 0.08 * (1.0 - Curves.EaseOut(formT)) - 0.018 * Math.Sin(formT * Math.PI);
                double sc = Math.Max(0.08, lockBounce);
                Point2 c = geom.BaseGeometry.AdvanceBounds.Center;
                output.AppendTransform(token.WithRuby, ScaleAbout(c, sc, sc));
                break;
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ParticleCondenseTransitionData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var streaks = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();
        var flares = ImmutableArray.CreateBuilder<AtlasSprite>();

        double timeSec = frame.TimeUs / 1_000_000.0;
        double scale = data.CanvasScale;
        double spread = data.CloudSpreadPx;
        int pCount = data.ParticlesPerChar;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;

            bool isExiting = pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs;
            double enterU = 1.0;
            double exitU = 0.0;

            if (isExiting)
            {
                long hUs = pres!.HideTimeUs!.Value;
                exitU = Math.Clamp((frame.TimeUs - hUs) / (double)data.ExitDurationUs, 0.0, 1.0);
                if (exitU >= 1.0)
                    continue;
            }
            else
            {
                long availUs = pres?.HideTimeUs is { } hUs && hUs > revealUs
                    ? Math.Max(180_000L, (long)((hUs - revealUs) * 0.85))
                    : data.EnterDurationUs;
                long effEnterUs = Math.Min(data.EnterDurationUs, availUs);
                enterU = Math.Clamp((frame.TimeUs - revealUs) / (double)effEnterUs, 0.0, 1.0);
                if (enterU >= 1.0)
                    continue;
            }

            // Locate matching token geometry
            int geomIdx = -1;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    geomIdx = g;
                    break;
                }
            }
            if (geomIdx < 0)
                continue;

            var baseGeom = geoms[geomIdx].BaseGeometry;
            Rect2 ink = baseGeom.InkBounds is { Width: > 1.0, Height: > 1.0 } ib
                ? ib
                : baseGeom.AdvanceBounds;
            Point2 tokenCenter = baseGeom.MapPoint(ink.Center);
            ulong seedBase = data.TokenSeeds.ContainsKey(token.TokenId)
                ? data.TokenSeeds[token.TokenId]
                : (ulong)(i + 1) * 7919UL;

            if (!isExiting)
            {
                EmitEnterParticles(
                    frame, data, baseGeom, ink, tokenCenter, seedBase,
                    enterU, timeSec, scale, spread, pCount,
                    streaks, dots, flares);
            }
            else
            {
                EmitExitParticles(
                    frame, data, baseGeom, ink, tokenCenter, seedBase,
                    exitU, timeSec, scale, spread, pCount,
                    streaks, dots, flares);
            }
        }

        output.DrawSegments(StreaksOut, streaks.Count == 0 ? ImmutableArray<Segment>.Empty : streaks.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(ParticlesOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
        output.DrawAtlasSprites(FlaresOut, flares.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : flares.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EmitEnterParticles(
        in VisualFrame frame,
        ParticleCondenseTransitionData data,
        GeometrySample baseGeom,
        Rect2 ink,
        Point2 tokenCenter,
        ulong seedBase,
        double enterU,
        double timeSec,
        double scale,
        double spread,
        int pCount,
        ImmutableArray<Segment>.Builder streaks,
        ImmutableArray<Dot>.Builder dots,
        ImmutableArray<AtlasSprite>.Builder flares)
    {
        double snapStart = data.GatherRatio;
        double snapS = enterU <= snapStart
            ? 0.0
            : Math.Clamp((enterU - snapStart) / Math.Max(0.05, 1.0 - snapStart), 0.0, 1.0);

        for (int k = 0; k < pCount; k++)
        {
            ulong idx = seedBase ^ ((ulong)(k + 1) * 0xBF58476D1CE4E5B9UL);
            double r0 = frame.Random.GetUnitDouble("homeX", idx);
            double r1 = frame.Random.GetUnitDouble("homeY", idx);
            double r2 = frame.Random.GetUnitDouble("ang", idx);
            double r3 = frame.Random.GetUnitDouble("rad", idx);
            double r4 = frame.Random.GetUnitDouble("tier", idx);
            double r5 = frame.Random.GetUnitDouble("delay", idx);

            // Target point distributed across the glyph ink footprint
            Point2 homeLocal = new(
                ink.Left + (0.08 + 0.84 * r0) * ink.Width,
                ink.Top + (0.08 + 0.84 * r1) * ink.Height);
            Point2 targetPos = baseGeom.MapPoint(homeLocal);

            // Scattered cloud position centered over the line footprint (elliptical wider along X)
            double angle = r2 * Math.PI * 2.0;
            double radNorm = Math.Pow(r3, 0.58);
            double dx = Math.Cos(angle) * spread * 1.18 * radNorm;
            double dy = Math.Sin(angle) * spread * 0.78 * radNorm;

            // Gentle swirling magnetic hover during Act 1
            double swirlAng = (timeSec * (1.8 + 2.4 * r4) + r5 * 6.28318);
            double hoverAmp = (5.0 + 9.0 * radNorm) * scale * (1.0 - snapS);
            double swirlX = Math.Cos(swirlAng) * hoverAmp;
            double swirlY = Math.Sin(swirlAng) * hoverAmp * 0.72;

            // Slight tension draw-in during late Act 1 (0 -> 0.14), then RAZOR-SHARP quartic snap-in during Act 2!
            double preTighten = enterU < snapStart
                ? 0.14 * Math.Pow(enterU / snapStart, 2.2)
                : 0.14;

            // Per-particle tiny micro-stagger inside the instantaneous snap window
            double pSnapT = Math.Clamp((snapS - r5 * 0.10) / 0.68, 0.0, 1.0);
            double pull = enterU < snapStart
                ? preTighten
                : preTighten + (1.0 - preTighten) * Math.Pow(pSnapT, 3.8);

            // Slight curved vortex spiral while whipping inward
            double vortex = Math.Sin(pull * Math.PI) * 0.55 * (r4 > 0.5 ? 1.0 : -1.0);
            double cosV = Math.Cos(vortex);
            double sinV = Math.Sin(vortex);
            double remX = (dx + swirlX) * (1.0 - pull);
            double remY = (dy + swirlY) * (1.0 - pull);
            double curX = targetPos.X + (remX * cosV - remY * sinV);
            double curY = targetPos.Y + (remX * sinV + remY * cosV);

            // Particle birth pop-in (staggered over first 28% of Act 1) and fade-out right after hitting glyph
            double birthT = Math.Clamp((enterU - r5 * 0.24 * snapStart) / Math.Max(0.05, 0.22 * snapStart), 0.0, 1.0);
            double arriveFade = 1.0 - Math.Clamp((pSnapT - 0.84) / 0.16, 0.0, 1.0);
            double twinkle = 0.68 + 0.32 * Math.Sin(timeSec * (11.0 + 13.0 * r4) + r2 * 25.0);
            double alpha = Math.Clamp(Curves.EaseOut(birthT) * arriveFade * twinkle, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            // Color mix: ice-cyan-white core + warm-gold accents, brightening toward pure white at snap impact
            ColorRgba baseCol = r4 > 0.66
                ? LerpColor(data.PrimaryColor, data.AccentColor, 0.72 + 0.28 * r5)
                : LerpColor(data.PrimaryColor, new ColorRgba(1.0, 1.0, 1.0, 1.0), 0.28 + 0.45 * r4);
            double heat = Math.Clamp(Math.Pow(pSnapT, 2.2) * 0.85, 0.0, 1.0);
            ColorRgba col = WithAlpha(LerpColor(baseCol, new ColorRgba(1.0, 0.99, 0.95, 1.0), heat), alpha);

            double radius = (1.05 + 2.35 * Math.Pow(r4, 1.5)) * scale * (0.72 + 0.48 * Math.Sin(birthT * Math.PI * 0.5) + 0.35 * heat);
            dots.Add(new Dot(new Point2(curX, curY), Math.Max(0.6, radius), col));

            // High-speed converging motion streaks during the magnetic snap!
            if (data.StreakStrength > 0.01 && snapS > 0.02 && pSnapT > 0.08 && pSnapT < 0.98 && (k % 2 == 0))
            {
                double lagT = Math.Max(0.0, pSnapT - 0.16);
                double lagPull = preTighten + (1.0 - preTighten) * Math.Pow(lagT, 3.8);
                double lagVortex = Math.Sin(lagPull * Math.PI) * 0.55 * (r4 > 0.5 ? 1.0 : -1.0);
                double lRemX = (dx + swirlX) * (1.0 - lagPull);
                double lRemY = (dy + swirlY) * (1.0 - lagPull);
                double prevX = targetPos.X + (lRemX * Math.Cos(lagVortex) - lRemY * Math.Sin(lagVortex));
                double prevY = targetPos.Y + (lRemX * Math.Sin(lagVortex) + lRemY * Math.Cos(lagVortex));

                double segLenSq = (curX - prevX) * (curX - prevX) + (curY - prevY) * (curY - prevY);
                if (segLenSq > 4.0)
                {
                    double streakAlpha = Math.Clamp(alpha * 0.72 * data.StreakStrength, 0.0, 0.95);
                    streaks.Add(new Segment(
                        new Point2(prevX, prevY),
                        new Point2(curX, curY),
                        Math.Max(0.8, radius * 0.95),
                        WithAlpha(col, streakAlpha)));
                }
            }

            // Star-flare hero glints on select bright particles
            if (data.FlareIntensity > 0.02 && k % 15 == 0)
            {
                double fSize = (14.0 + 18.0 * r4 + 14.0 * heat) * scale * Math.Min(1.3, data.FlareIntensity);
                double fAlpha = Math.Clamp(alpha * 0.72 * data.FlareIntensity, 0.0, 1.0);
                flares.Add(new AtlasSprite(
                    data.FlareSmall,
                    CenteredSpriteTransform(new Point2(curX, curY), fSize, fSize, r2 * 0.6 + snapS * 1.2),
                    WithAlpha(col, fAlpha)));
            }
        }

        // Condensation Impact Flare: crisp radiant starlight flash right as the glyph locks solid!
        if (data.FlareIntensity > 0.02 && snapS > 0.45 && snapS < 0.99)
        {
            double burstEnv = Math.Exp(-Math.Pow((snapS - 0.70) / 0.13, 2.0));
            if (burstEnv > 0.02)
            {
                double baseSize = Math.Max(ink.Width, ink.Height) * (1.05 + 0.65 * burstEnv) * Math.Min(1.35, data.FlareIntensity);
                double flareA = Math.Clamp(burstEnv * 0.92 * data.FlareIntensity, 0.0, 1.0);
                ColorRgba flareTint = WithAlpha(LerpColor(data.PrimaryColor, data.AccentColor, 0.35), flareA);
                flares.Add(new AtlasSprite(
                    data.FlareLarge,
                    CenteredSpriteTransform(tokenCenter, baseSize * 1.45, baseSize * 0.85, 0.0),
                    flareTint));

                // Sharp horizontal anamorphic flash gleam across the condensing character
                double gleamHalfW = Math.Max(ink.Width, 54.0 * scale) * (0.95 + 0.90 * burstEnv);
                double gleamAlpha = Math.Clamp(burstEnv * 0.80 * data.FlareIntensity, 0.0, 1.0);
                streaks.Add(new Segment(
                    new Point2(tokenCenter.X - gleamHalfW, tokenCenter.Y),
                    new Point2(tokenCenter.X + gleamHalfW, tokenCenter.Y),
                    Math.Max(1.4, 3.6 * scale * burstEnv),
                    WithAlpha(new ColorRgba(1.0, 0.99, 0.96, 1.0), gleamAlpha)));
            }
        }
    }

    private static void EmitExitParticles(
        in VisualFrame frame,
        ParticleCondenseTransitionData data,
        GeometrySample baseGeom,
        Rect2 ink,
        Point2 tokenCenter,
        ulong seedBase,
        double exitU,
        double timeSec,
        double scale,
        double spread,
        int pCount,
        ImmutableArray<Segment>.Builder streaks,
        ImmutableArray<Dot>.Builder dots,
        ImmutableArray<AtlasSprite>.Builder flares)
    {
        // Mirror of entrance: instant explosive shatter over first 34%, then lingering cloud fade over 34%..100%
        const double burstEnd = 0.34;
        double burstT = Math.Clamp(exitU / burstEnd, 0.0, 1.0);
        double lingerT = exitU <= burstEnd ? 0.0 : Math.Clamp((exitU - burstEnd) / (1.0 - burstEnd), 0.0, 1.0);

        // Instantaneous fracture impact flare at exitU ~ 0.06
        if (data.FlareIntensity > 0.02 && exitU < 0.30)
        {
            double fEnv = Math.Exp(-Math.Pow((exitU - 0.07) / 0.075, 2.0));
            if (fEnv > 0.02)
            {
                double sz = Math.Max(ink.Width, ink.Height) * (0.95 + 0.70 * fEnv) * Math.Min(1.35, data.FlareIntensity);
                flares.Add(new AtlasSprite(
                    data.FlareLarge,
                    CenteredSpriteTransform(tokenCenter, sz * 1.35, sz * 0.80, 0.0),
                    WithAlpha(LerpColor(data.AccentColor, data.PrimaryColor, 0.45), Math.Clamp(fEnv * 0.88 * data.FlareIntensity, 0.0, 1.0))));
            }
        }

        for (int k = 0; k < pCount; k++)
        {
            ulong idx = seedBase ^ ((ulong)(k + 1) * 0xBF58476D1CE4E5B9UL);
            double r0 = frame.Random.GetUnitDouble("homeX", idx);
            double r1 = frame.Random.GetUnitDouble("homeY", idx);
            double r2 = frame.Random.GetUnitDouble("ang", idx);
            double r3 = frame.Random.GetUnitDouble("rad", idx);
            double r4 = frame.Random.GetUnitDouble("tier", idx);
            double r5 = frame.Random.GetUnitDouble("delay", idx);

            Point2 homeLocal = new(
                ink.Left + (0.08 + 0.84 * r0) * ink.Width,
                ink.Top + (0.08 + 0.84 * r1) * ink.Height);
            Point2 originPos = baseGeom.MapPoint(homeLocal);

            double angle = r2 * Math.PI * 2.0;
            double radNorm = Math.Pow(r3, 0.56);
            double dx = Math.Cos(angle) * spread * 1.24 * radNorm;
            double dy = Math.Sin(angle) * spread * 0.84 * radNorm;

            // Rapid explosive outward push followed by gentle decelerated hover & upward stardust drift
            double pBurst = Math.Clamp((exitU - r5 * 0.05) / 0.32, 0.0, 1.0);
            double push = 1.0 - Math.Pow(1.0 - pBurst, 3.4);

            double driftAmp = (10.0 + 18.0 * radNorm) * scale * lingerT;
            double driftAng = timeSec * (1.6 + 2.2 * r4) + r5 * 6.28318;
            double floatX = Math.Cos(driftAng) * driftAmp * 0.75;
            double floatY = Math.Sin(driftAng) * driftAmp * 0.55 - 16.0 * scale * lingerT * (0.4 + 0.6 * r4);

            double vortex = Math.Sin(push * Math.PI) * 0.42 * (r4 > 0.5 ? -1.0 : 1.0);
            double cosV = Math.Cos(vortex);
            double sinV = Math.Sin(vortex);
            double outX = dx * push;
            double outY = dy * push;
            double curX = originPos.X + (outX * cosV - outY * sinV) + floatX;
            double curY = originPos.Y + (outX * sinV + outY * cosV) + floatY;

            // Fade-in right as glyph fractures, then staggered twinkle fade-out during linger cloud
            double spawnIn = Math.Clamp(pBurst / 0.14, 0.0, 1.0);
            double fadeStart = 0.25 + 0.45 * r5;
            double fadeOut = 1.0 - Math.Clamp((lingerT - fadeStart) / Math.Max(0.15, 1.0 - fadeStart), 0.0, 1.0);
            double twinkle = 0.65 + 0.35 * Math.Sin(timeSec * (12.0 + 14.0 * r4) + r2 * 23.0);
            double alpha = Math.Clamp(spawnIn * fadeOut * fadeOut * twinkle, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            ColorRgba baseCol = r4 > 0.62
                ? LerpColor(data.AccentColor, data.PrimaryColor, 0.25 + 0.35 * r5)
                : LerpColor(data.PrimaryColor, new ColorRgba(1.0, 1.0, 1.0, 1.0), 0.25 + 0.40 * r4);
            double burstHeat = Math.Clamp((1.0 - pBurst) * 0.85, 0.0, 1.0);
            ColorRgba col = WithAlpha(LerpColor(baseCol, new ColorRgba(1.0, 0.99, 0.94, 1.0), burstHeat), alpha);

            double radius = (1.0 + 2.35 * Math.Pow(r4, 1.5)) * scale * (0.55 + 0.55 * fadeOut + 0.35 * burstHeat);
            dots.Add(new Dot(new Point2(curX, curY), Math.Max(0.55, radius), col));

            // Outward explosive motion streaks during initial burst
            if (data.StreakStrength > 0.01 && pBurst > 0.05 && pBurst < 0.88 && (k % 2 == 0))
            {
                double lagB = Math.Max(0.0, pBurst - 0.18);
                double lagPush = 1.0 - Math.Pow(1.0 - lagB, 3.4);
                double lagVortex = Math.Sin(lagPush * Math.PI) * 0.42 * (r4 > 0.5 ? -1.0 : 1.0);
                double lOutX = dx * lagPush;
                double lOutY = dy * lagPush;
                double prevX = originPos.X + (lOutX * Math.Cos(lagVortex) - lOutY * Math.Sin(lagVortex));
                double prevY = originPos.Y + (lOutX * Math.Sin(lagVortex) + lOutY * Math.Cos(lagVortex));

                double segLenSq = (curX - prevX) * (curX - prevX) + (curY - prevY) * (curY - prevY);
                if (segLenSq > 4.0)
                {
                    double streakA = Math.Clamp(alpha * 0.72 * (1.0 - pBurst * 0.5) * data.StreakStrength, 0.0, 0.95);
                    streaks.Add(new Segment(
                        new Point2(prevX, prevY),
                        new Point2(curX, curY),
                        Math.Max(0.8, radius * 0.95),
                        WithAlpha(col, streakA)));
                }
            }

            if (data.FlareIntensity > 0.02 && k % 16 == 0)
            {
                double fSize = (12.0 + 18.0 * r4 + 10.0 * burstHeat) * scale * fadeOut * Math.Min(1.3, data.FlareIntensity);
                if (fSize > 2.0)
                {
                    flares.Add(new AtlasSprite(
                        data.FlareSmall,
                        CenteredSpriteTransform(new Point2(curX, curY), fSize, fSize, r2 * 0.8 - exitU * 1.4),
                        WithAlpha(col, Math.Clamp(alpha * 0.70 * data.FlareIntensity, 0.0, 1.0))));
                }
            }
        }
    }

    private static Affine2 ScaleAbout(Point2 center, double sx, double sy)
    {
        double a = Math.Max(0.05, sx);
        double d = Math.Max(0.05, sy);
        return new Affine2(a, 0.0, 0.0, d, center.X - a * center.X, center.Y - d * center.Y);
    }

    private static Affine2 CenteredSpriteTransform(Point2 center, double width, double height, double angleRad)
    {
        double w = Math.Max(1.0, width);
        double h = Math.Max(1.0, height);
        double c = Math.Cos(angleRad);
        double s = Math.Sin(angleRad);
        double a = c * w;
        double b = s * w;
        double cc = -s * h;
        double d = c * h;
        double tx = center.X - 0.5 * (a + cc);
        double ty = center.Y - 0.5 * (b + d);
        return new Affine2(a, b, cc, d, tx, ty);
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
        => ColorRgba.Lerp(a, b, Math.Clamp(t, 0.0, 1.0));

    private static ColorRgba WithAlpha(ColorRgba c, double alpha)
        => c.WithAlpha(Math.Clamp(alpha, 0.0, 1.0));
}
