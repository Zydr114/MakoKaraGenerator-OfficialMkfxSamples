using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct AudioBeatState(double Pulse, double Bass, double BeatPhase);

public readonly record struct ProjectedVertex(double X, double Y, double DepthW, double DepthZ);

public sealed record HyperdimensionalOverdriveData(
    double OverdriveIntensity,
    double TesseractScale,
    double LightningDensity,
    double WarpStrength,
    double FallbackBpm,
    double CanvasScale,
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor,
    ColorRgba GoldColor,
    SpriteHandle MandalaMed,
    SpriteHandle MandalaLarge,
    SpriteHandle SigilMed,
    SpriteHandle SigilLarge,
    SpriteHandle FlareSmall,
    SpriteHandle FlareLarge,
    ImmutableArray<GraphBindingValue> RiftGraphTable,
    ImmutableArray<GridWarp> WarpFrames,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableArray<long> TokenStartTimesUs) : PreparedEffect;

public sealed class HyperdimensionalOverdrive
    : IPureKaraokeEffect<HyperdimensionalOverdriveData>,
      IPureVisualEffect<HyperdimensionalOverdriveData>
{
    private const double Tau = Math.PI * 2.0;
    private const int GraphSteps = 32;
    private const int WarpFrameCount = 32;
    private const int GlowSteps = 32;

    private static readonly EmitterId RiftStreamId = new("rift_stream");
    private static readonly EmitterId NovaBurstId = new("nova_burst");

    private static readonly OutputId BackRingsOut = new("back_rings");
    private static readonly OutputId BackGeoOut = new("back_geo");
    private static readonly OutputId LightningOut = new("lightning");
    private static readonly OutputId PlasmaDotsOut = new("plasma_dots");
    private static readonly OutputId FrontFlaresOut = new("front_flares");

    private static readonly TimelineSelector TokenStartSelector = new(TimelineEventKind.TokenStarted);

    // All 32 edges of the 4D hypercube (Tesseract): two 4-bit vertices differing in exactly 1 bit
    private static readonly ImmutableArray<int> TesseractEdgeA = BuildTesseractEdges(true);
    private static readonly ImmutableArray<int> TesseractEdgeB = BuildTesseractEdges(false);

    private static ImmutableArray<int> BuildTesseractEdges(bool isA)
    {
        var b = ImmutableArray.CreateBuilder<int>(32);
        for (int v = 0; v < 16; v++)
        {
            for (int bit = 0; bit < 4; bit++)
            {
                int u = v ^ (1 << bit);
                if (u > v)
                {
                    b.Add(isA ? v : u);
                }
            }
        }
        return b.MoveToImmutable();
    }

    public HyperdimensionalOverdriveData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double overdrive = Math.Clamp(p.GetNumber("overdriveIntensity"), 0.4, 2.0);
        double tesseractScale = Math.Clamp(p.GetNumber("tesseractScale"), 0.5, 1.8);
        double chromaticPx = Math.Clamp(p.GetNumber("chromaticPx"), 0.0, 22.0);
        double lightningDensity = Math.Clamp(p.GetNumber("lightningDensity"), 0.0, 2.0);
        double warpStrength = Math.Clamp(p.GetNumber("warpStrength"), 0.0, 1.6);
        double fallbackBpm = Math.Clamp(p.GetNumber("fallbackBpm"), 60.0, 220.0);
        ColorRgba primaryColor = p.GetColor("primaryColor");
        ColorRgba secondaryColor = p.GetColor("secondaryColor");
        ColorRgba goldColor = p.GetColor("goldColor");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);

        SpriteHandle mandalaMed = source.Resources.GetSprite("arcane-mandala", "med");
        SpriteHandle mandalaLarge = source.Resources.GetSprite("arcane-mandala", "large");
        SpriteHandle sigilMed = source.Resources.GetSprite("hyper-sigil", "med");
        SpriteHandle sigilLarge = source.Resources.GetSprite("hyper-sigil", "large");
        SpriteHandle flareSmall = source.Resources.GetSprite("nova-flare", "small");
        SpriteHandle flareLarge = source.Resources.GetSprite("nova-flare", "large");

        // 1. Prebuild 32-level quantized multi-pass SkSL rift GraphBindingValue table (zero heap alloc in Evaluate)
        GraphHandle riftGraph = source.Resources.GetGraph("hyper-rift");
        var graphBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        for (int i = 0; i <= GraphSteps; i++)
        {
            double k = i / (double)GraphSteps;
            double odVal = overdrive * (0.65 + 0.85 * k);
            double bpVal = Math.Clamp(k * 1.35, 0.0, 1.5);
            double caVal = chromaticPx * (0.55 + 0.85 * k);
            double energyVal = overdrive * (0.78 + 0.65 * k);
            var uniforms = new GraphUniformValues([
                new(("rift", "overdrive"), UniformValue.Float(odVal)),
                new(("rift", "beatPulse"), UniformValue.Float(bpVal)),
                new(("rift", "chromaticPx"), UniformValue.Float(caVal)),
                new(("rift", "riftEnergy"), UniformValue.Float(energyVal)),
                new(("rift", "primaryColor"), UniformValue.Color(primaryColor)),
                new(("rift", "secondaryColor"), UniformValue.Color(secondaryColor)),
                new(("rift", "goldColor"), UniformValue.Color(goldColor)),
            ]);
            graphBuilder.Add(new GraphBindingValue(riftGraph, ParameterValues.Empty, uniforms, GraphTransformValues.Empty));
        }

        // 2. Prebuild 32 animated GridWarp frames covering generous canvas-centered domain (guaranteed non-inverting)
        var warpBuilder = ImmutableArray.CreateBuilder<GridWarp>(WarpFrameCount);
        double domW = source.CanvasSize.X + 560.0;
        double domH = source.CanvasSize.Y + 560.0;
        Rect2 warpDomain = new(-domW, -domH, domW, domH);
        double warpAmpY = Math.Min(24.0, source.CanvasSize.Y * 0.026) * warpStrength;
        double warpAmpX = Math.Min(16.0, source.CanvasSize.X * 0.014) * warpStrength;
        const int warpCols = 32;
        const int warpRows = 10;

        for (int f = 0; f < WarpFrameCount; f++)
        {
            double phase = Tau * f / WarpFrameCount;
            var verts = ImmutableArray.CreateBuilder<Point2>((warpCols + 1) * (warpRows + 1));
            for (int r = 0; r <= warpRows; r++)
            {
                double vNorm = r / (double)warpRows;
                double y = -domH + 2.0 * domH * vNorm;
                for (int c = 0; c <= warpCols; c++)
                {
                    double uNorm = c / (double)warpCols;
                    double x = -domW + 2.0 * domW * uNorm;
                    double dx = warpAmpX * Math.Sin(r * 1.45 - phase);
                    double dy = warpAmpY * Math.Sin(c * 1.55 + phase) * Math.Cos(r * 0.72 + phase * 0.5);
                    verts.Add(new Point2(x + dx, y + dy));
                }
            }
            warpBuilder.Add(new GridWarp(warpDomain, warpCols, warpRows, verts.MoveToImmutable()));
        }

        // 3. Prebuild 32-level chromatic GlowValue table
        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double k = i / (double)GlowSteps;
            ColorRgba gc = k > 0.65
                ? ColorRgba.Lerp(secondaryColor, goldColor, (k - 0.65) / 0.35)
                : ColorRgba.Lerp(primaryColor, secondaryColor, k / 0.65);
            glowBuilder.Add(new GlowValue(
                gc,
                Math.Clamp(0.18 + 0.52 * k, 0.0, 0.78),
                (5.0 + 13.0 * k) * canvasScale,
                (0.2 + 1.1 * k) * canvasScale));
        }

        // 4. Token seeds & Timeline event burst schedule
        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var allTokens = source.Content.Tokens;
        for (int i = 0; i < allTokens.Length; i++)
        {
            seedBuilder[allTokens[i].Id] = (ulong)(i + 1) * 0x9E3779B97F4A7C15UL ^ 0xD6E8FEB86659FD93UL;
        }

        // Dual native particle emitters:
        // (a) Continuous cursor plasma comet stream with trail + smooth bridge
        long projDurUs = Math.Max(2_000_000L, source.ProjectDurationUs ?? 30_000_000L);
        TimeRange fullRange = new(0L, projDurUs);
        double streamRate = Math.Clamp(95.0 * overdrive, 45.0, 180.0);
        var streamSpec = new ParticleSpec
        {
            LifetimeUs = 950_000L,
            SizePx = 7.0 * canvasScale,
            Color = primaryColor,
            SeedStreamKey = "rift_stream",
            SpreadPx = 24.0 * canvasScale,
            Velocity = new Vector2(18.0 * canvasScale, -58.0 * canvasScale),
            TrailDurationUs = 240_000L,
            Layer = OverlayLayer.AboveText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -32.0 * canvasScale),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.25, 0.12, Curves.LinearCurve),
            },
        };
        var cursorPlan = new CursorEmissionPlan(
            RiftStreamId,
            new RateTrack([new RateSegment(fullRange, streamRate, streamRate)], [fullRange]),
            streamSpec,
            CursorAnchorMode.AdvanceCenter,
            new BridgePolicy(TransitionMode.Bridge, 220_000L, 1_500_000L, Curves.EaseInOutCurve));

        // (b) Event-driven supernova burst on every TokenStarted
        var burstSpec = new ParticleSpec
        {
            LifetimeUs = 1_250_000L,
            SizePx = 8.5 * canvasScale,
            Color = goldColor,
            SeedStreamKey = "nova_burst",
            SpreadPx = 30.0 * canvasScale,
            Velocity = new Vector2(0.0, -35.0 * canvasScale),
            TrailDurationUs = 180_000L,
            Layer = OverlayLayer.AboveText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, 48.0 * canvasScale),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.4, 0.08, Curves.EaseOutCurve),
            },
        };

        int burstCount = (int)Math.Clamp(Math.Round(24.0 * overdrive), 12.0, 42.0);
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();
        var startTimes = ImmutableArray.CreateBuilder<long>();
        var events = source.Timeline.Events;
        for (int i = 0; i < events.Length; i++)
        {
            if (events[i] is TokenStarted started)
            {
                startTimes.Add(started.TimeUs);
                burstRows.Add(new BurstEventRow(
                    started.EventId,
                    burstCount,
                    new BurstAnchor.SourceToken(started.TokenId),
                    burstSpec));
            }
        }

        var burstPlan = new EventBurstPlan(NovaBurstId, TokenStartSelector, burstRows.ToImmutable());

        return new HyperdimensionalOverdriveData(
            overdrive,
            tesseractScale,
            lightningDensity,
            warpStrength,
            fallbackBpm,
            canvasScale,
            primaryColor,
            secondaryColor,
            goldColor,
            mandalaMed,
            mandalaLarge,
            sigilMed,
            sigilLarge,
            flareSmall,
            flareLarge,
            graphBuilder.MoveToImmutable(),
            warpBuilder.MoveToImmutable(),
            glowBuilder.MoveToImmutable(),
            seedBuilder.ToImmutable(),
            startTimes.ToImmutable())
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(BackRingsOut, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(BackGeoOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(LightningOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(PlasmaDotsOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FrontFlaresOut, VisualPrimitiveKind.Sprites, OverlayLayer.AboveText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, HyperdimensionalOverdriveData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geoms = frame.Geometry;

        AudioBeatState beat = SampleAudioOrFallback(frame.Audio, frame.TimeUs, data.FallbackBpm);
        int sungCount = frame.Timeline.Count(TokenStartSelector, frame.TimeUs);
        double escalation = Math.Clamp(sungCount / 24.0, 0.0, 1.0);

        // Bind the 5-pass multi-stage SkSL hyper-rift graph to EVERY mounted line!
        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            double energyLevel = Math.Clamp(0.28 + 0.42 * beat.Pulse + 0.25 * beat.Bass + 0.22 * escalation, 0.0, 1.0);
            if (load.Phase == TextLinePhase.ExitReplica)
            {
                energyLevel = Math.Clamp(energyLevel + 0.45 * (1.0 - load.ExitProgress), 0.0, 1.0);
            }
            int gBucket = Math.Clamp((int)Math.Round(energyLevel * GraphSteps), 0, GraphSteps);
            output.BindGraph(load.Line.Target, data.RiftGraphTable[gBucket]);
        }

        double timeSec = frame.TimeUs / 1_000_000.0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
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

            // Locate token geometry
            int gIdx = -1;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    gIdx = g;
                    break;
                }
            }
            if (gIdx < 0)
                continue;

            var geom = geoms[gIdx];
            bool canXform = geom.BaseGeometry.CanTransformIndependently;
            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;

            // Compute rank within the same line (zero-allocation stack loop)
            int rank = 0;
            int lineCount = 0;
            for (int j = 0; j < tokens.Length; j++)
            {
                if (tokens[j].BindingId != token.BindingId) continue;
                lineCount++;
                if (j < i) rank++;
            }
            double centerFrac = lineCount > 1 ? (rank / (double)(lineCount - 1)) * 2.0 - 1.0 : 0.0;

            // --- EXIT REPLICA: Supernova 3D singularity implosion + violent GridWarp ---
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double fade = Math.Clamp(1.0 - Math.Pow(exitP, 1.45), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, fade);

                int glowIdx = Math.Clamp((int)Math.Round((1.0 - exitP * 0.5) * GlowSteps), 0, GlowSteps);
                output.SetGlow(token.WithRuby, TextState.Both, data.GlowTable[glowIdx]);

                if (canXform)
                {
                    double rx = exitP * 1.45 * (rank % 2 == 0 ? 1.0 : -1.0);
                    double ry = exitP * 2.1 * (centerFrac >= 0.0 ? 1.0 : -1.0);
                    double rz = exitP * 0.95 * centerFrac;
                    double sc = Math.Max(0.08, 1.0 + 0.35 * Math.Sin(exitP * Math.PI) - 0.72 * exitP * exitP);
                    double pullX = -centerFrac * 180.0 * data.CanvasScale * exitP * exitP;
                    double pullY = Math.Sin(rank * 1.7 + exitP * 5.0) * 65.0 * data.CanvasScale * exitP;
                    output.AppendTransform(token.WithRuby, Project3DAbout(pivot, sc, rx, ry, rz, pullX, pullY));

                    if (data.WarpStrength > 0.01)
                    {
                        int wf = ((int)Math.Floor((timeSec * 22.0 + rank * 3.0) % WarpFrameCount) + WarpFrameCount) % WarpFrameCount;
                        output.SetWarp(token.WithRuby, data.WarpFrames[wf]);
                    }
                }
                continue;
            }

            // --- ENTER: High-velocity 3D portal rift flip-in ---
            const long enterBaseUs = 420_000L;
            const long staggerUs = 45_000L;
            long tokStartUs = revealUs + rank * staggerUs;
            double enterU = Math.Clamp((frame.TimeUs - tokStartUs) / (double)enterBaseUs, 0.0, 1.0);

            if (enterU <= 0.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterEase = Curves.EaseOut(enterU);
            double enterAlpha = Math.Clamp(Math.Pow(enterU, 0.55), 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, enterAlpha);

            // Singing overdrive state
            bool isCurrent = token.Performance.IsCurrent;
            double singProg = token.Performance.Progress ?? 0.0;
            double singPunch = isCurrent ? Math.Sin(Math.Clamp(singProg, 0.0, 1.0) * Math.PI) : 0.0;
            double glowAmt = Math.Clamp(
                (1.0 - enterU) * 0.95 +
                (isCurrent ? 0.65 + 0.35 * singPunch : (token.Performance.IsSung ? 0.25 : 0.14)) +
                beat.Pulse * 0.28 +
                escalation * 0.18,
                0.0, 1.0);
            int gLevel = Math.Clamp((int)Math.Round(glowAmt * GlowSteps), 0, GlowSteps);
            output.SetGlow(token.WithRuby, TextState.Both, data.GlowTable[gLevel]);

            if (!canXform)
                continue;

            // Combine 3D portal enter + active singing beat slam + subtle dimensional levitation
            double rx3 = (1.0 - enterEase) * 1.15 * (rank % 2 == 0 ? 1.0 : -1.0) + singPunch * 0.24 * Math.Sin(timeSec * 9.0 + rank);
            double ry3 = (1.0 - enterEase) * 1.38 * (centerFrac >= 0.0 ? -1.0 : 1.0) + singPunch * 0.32 * Math.Cos(timeSec * 7.5 + rank);
            double rz3 = (1.0 - enterEase) * 0.42 * centerFrac + (isCurrent ? Math.Sin(timeSec * 14.0) * 0.09 * beat.Pulse : 0.0);

            double overshoot = Math.Sin(enterU * Math.PI) * 0.26;
            double beatScale = isCurrent ? (0.20 * singPunch + 0.16 * beat.Bass) : (0.04 * beat.Pulse);
            double sc3 = Math.Max(0.08, (0.35 + 0.65 * enterEase) + overshoot + beatScale);

            double dyFloat = -(1.0 - enterEase) * 48.0 * data.CanvasScale
                - singPunch * 18.0 * data.CanvasScale
                + Math.Sin(timeSec * 3.8 + rank * 0.9) * 5.0 * data.CanvasScale;
            double dxShift = (1.0 - enterEase) * centerFrac * 52.0 * data.CanvasScale;

            output.AppendTransform(token.WithRuby, Project3DAbout(pivot, sc3, rx3, ry3, rz3, dxShift, dyFloat));

            // Apply animated dimensional GridWarp on entering or currently singing characters!
            if (data.WarpStrength > 0.01 && (isCurrent || enterU < 0.95 || beat.Bass > 0.55))
            {
                int wf = ((int)Math.Floor((timeSec * (isCurrent ? 18.0 : 11.0) + rank * 2.0) % WarpFrameCount) + WarpFrameCount) % WarpFrameCount;
                output.SetWarp(token.WithRuby, data.WarpFrames[wf]);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, HyperdimensionalOverdriveData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;

        var backRings = ImmutableArray.CreateBuilder<AtlasSprite>();
        var backGeo = ImmutableArray.CreateBuilder<Segment>();
        var lightning = ImmutableArray.CreateBuilder<Segment>();
        var plasmaDots = ImmutableArray.CreateBuilder<Dot>();
        var frontFlares = ImmutableArray.CreateBuilder<AtlasSprite>();

        double timeSec = frame.TimeUs / 1_000_000.0;
        double scale = data.CanvasScale;
        double od = data.OverdriveIntensity;
        AudioBeatState beat = SampleAudioOrFallback(frame.Audio, frame.TimeUs, data.FallbackBpm);
        int sungCount = frame.Timeline.Count(TokenStartSelector, frame.TimeUs);
        double escalation = Math.Clamp(sungCount / 20.0, 0.0, 1.0);

        // Collect visible token centers & identify the active singing hero token
        bool hasAnyToken = false;
        Point2 activeCenter = new(frame.CanvasSize.X * 0.5, frame.CanvasSize.Y * 0.5);
        double activeIntensity = 0.45;
        double minX = frame.CanvasSize.X;
        double maxX = 0.0;
        double sumY = 0.0;
        int visibleCount = 0;

        // First pass: secondary portals per token + find hero focus + line span
        Point2 prevTokenCenter = default;
        bool hasPrevToken = false;
        BindingId prevBinding = default;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int gIdx = -1;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    gIdx = g;
                    break;
                }
            }
            if (gIdx < 0) continue;

            var bg = geoms[gIdx].BaseGeometry;
            Point2 center = bg.MapPoint(bg.AdvanceBounds.Center);
            hasAnyToken = true;
            visibleCount++;
            if (center.X < minX) minX = center.X;
            if (center.X > maxX) maxX = center.X;
            sumY += center.Y;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            bool isExiting = pres?.HideTimeUs is { } hUs && frame.TimeUs >= hUs;
            double exitP = isExiting ? Math.Clamp((frame.TimeUs - pres!.HideTimeUs!.Value) / 1_200_000.0, 0.0, 1.0) : 0.0;
            double tokenVis = isExiting ? Math.Clamp(1.0 - exitP, 0.0, 1.0) : 1.0;

            bool isCurrent = token.Performance.IsCurrent && !isExiting;
            double prog = token.Performance.Progress ?? 0.0;

            if (isCurrent)
            {
                activeCenter = center;
                activeIntensity = 0.85 + 0.45 * Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
            }
            else if (visibleCount == 1)
            {
                activeCenter = center;
            }

            // Secondary mini arcane sigils behind every character
            double ringSz = (86.0 + (isCurrent ? 64.0 : 0.0) + 22.0 * beat.Bass) * scale * tokenVis;
            if (ringSz > 8.0)
            {
                double spin = timeSec * (i % 2 == 0 ? 1.15 : -1.35) + i * 0.7;
                ColorRgba ringCol = isCurrent
                    ? data.PrimaryColor.WithAlpha(Math.Clamp(0.62 * tokenVis, 0.0, 1.0))
                    : ColorRgba.Lerp(data.PrimaryColor, data.SecondaryColor, 0.55).WithAlpha(Math.Clamp(0.24 * tokenVis, 0.0, 1.0));
                backRings.Add(new AtlasSprite(
                    data.SigilMed,
                    CenteredSpriteTransform(center, ringSz, ringSz, spin),
                    ringCol));
            }

            // High-voltage inter-character plasma lightning arcs along the lyric line!
            if (data.LightningDensity > 0.02 && hasPrevToken && prevBinding == token.BindingId && tokenVis > 0.12)
            {
                ulong arcSeed = (ulong)(i + 1) * 0x9E3779B97F4A7C15UL ^ ((ulong)Math.Floor(timeSec * 24.0) * 0xBF58476D1CE4E5B9UL);
                double arcGate = frame.Random.GetUnitDouble("arcGate", arcSeed);
                bool linkActive = isCurrent || arcGate < (0.38 + 0.35 * beat.Pulse) * Math.Min(1.5, data.LightningDensity);
                if (linkActive)
                {
                    ColorRgba boltCol = (i % 2 == 0) ? data.PrimaryColor : data.SecondaryColor;
                    double boltAlpha = Math.Clamp((isCurrent ? 0.95 : 0.62) * tokenVis, 0.0, 1.0);
                    EmitLightningBolt(
                        frame, prevTokenCenter, center,
                        arcSeed, 10, (16.0 + 16.0 * beat.Pulse) * scale,
                        (1.35 + 0.95 * beat.Bass) * scale,
                        boltCol, boltAlpha, lightning);
                }
            }

            // Ignition chromatic nova flare right when a character begins singing!
            if (isCurrent && prog < 0.45)
            {
                double ignEnv = Math.Exp(-Math.Pow((prog - 0.08) / 0.14, 2.0));
                double flareSz = (165.0 + 115.0 * ignEnv + 45.0 * beat.Bass) * scale * od;
                frontFlares.Add(new AtlasSprite(
                    data.FlareLarge,
                    CenteredSpriteTransform(center, flareSz * 1.55, flareSz * 0.82, Math.Sin(timeSec * 3.0) * 0.12),
                    ColorRgba.Lerp(data.GoldColor, data.PrimaryColor, 0.45).WithAlpha(Math.Clamp(ignEnv * 0.92, 0.0, 1.0))));
            }

            prevTokenCenter = center;
            prevBinding = token.BindingId;
            hasPrevToken = true;
        }

        if (hasAnyToken)
        {
            double lineMidX = 0.5 * (minX + maxX);
            double lineMidY = sumY / Math.Max(1, visibleCount);
            Point2 lineCenter = new(lineMidX, lineMidY);
            double lineHalfSpan = Math.Max(140.0 * scale, 0.5 * (maxX - minX) + 85.0 * scale);

            // =========================================================================
            // 1. MASSIVE COUNTER-ROTATING SACRED-GEOMETRY ARCANE PORTALS (BehindText)
            // =========================================================================
            double heroRadius = (235.0 + 55.0 * beat.Bass + 35.0 * escalation) * scale * data.TesseractScale;
            backRings.Add(new AtlasSprite(
                data.MandalaLarge,
                CenteredSpriteTransform(activeCenter, heroRadius * 2.0, heroRadius * 2.0, timeSec * 0.48),
                data.PrimaryColor.WithAlpha(Math.Clamp(0.68 + 0.24 * beat.Pulse, 0.0, 0.95))));
            backRings.Add(new AtlasSprite(
                data.SigilLarge,
                CenteredSpriteTransform(activeCenter, heroRadius * 1.56, heroRadius * 1.56, -timeSec * 0.85),
                data.SecondaryColor.WithAlpha(Math.Clamp(0.62 + 0.28 * beat.Bass, 0.0, 0.95))));
            backRings.Add(new AtlasSprite(
                data.MandalaMed,
                CenteredSpriteTransform(activeCenter, heroRadius * 1.02, heroRadius * 1.02, timeSec * 1.45),
                data.GoldColor.WithAlpha(Math.Clamp(0.55 + 0.30 * beat.Pulse, 0.0, 0.92))));

            // =========================================================================
            // 2. PERSPECTIVE HYPERBOLIC DIMENSION WEB & ORBITAL RINGS (BehindText)
            // =========================================================================
            EmitDimensionalWeb(lineCenter, lineHalfSpan, timeSec, beat, scale, data.PrimaryColor, data.SecondaryColor, data.GoldColor, backGeo);

            // =========================================================================
            // 3. REAL-TIME 4D TESSERACT (HYPERCUBE) PROJECTION + FLANKING POLYTOPES!
            // =========================================================================
            double tessSize = (132.0 + 36.0 * beat.Bass + 24.0 * activeIntensity) * scale * data.TesseractScale;
            Emit4DTesseract(
                frame, activeCenter, tessSize,
                timeSec * 0.92, timeSec * 0.67, timeSec * 1.18, timeSec * 0.41,
                scale, beat, data.PrimaryColor, data.SecondaryColor, data.GoldColor,
                data.FlareSmall, data.LightningDensity,
                backGeo, lightning, plasmaDots, frontFlares, emitLightningToCenter: true);

            // Two flanking counter-rotating mini 4D Tesseracts guarding the left & right rift gates
            Point2 leftGate = new(lineCenter.X - lineHalfSpan * 0.96, lineCenter.Y + Math.Sin(timeSec * 1.9) * 28.0 * scale);
            Point2 rightGate = new(lineCenter.X + lineHalfSpan * 0.96, lineCenter.Y - Math.Sin(timeSec * 1.9) * 28.0 * scale);
            double miniTessSize = (54.0 + 16.0 * beat.Pulse) * scale * data.TesseractScale;
            Emit4DTesseract(
                frame, leftGate, miniTessSize,
                -timeSec * 1.25, timeSec * 0.95, -timeSec * 0.80, timeSec * 0.55,
                scale * 0.72, beat, data.SecondaryColor, data.PrimaryColor, data.GoldColor,
                data.FlareSmall, 0.0,
                backGeo, lightning, plasmaDots, frontFlares, emitLightningToCenter: false);
            Emit4DTesseract(
                frame, rightGate, miniTessSize,
                timeSec * 1.15, -timeSec * 1.05, timeSec * 0.88, -timeSec * 0.60,
                scale * 0.72, beat, data.PrimaryColor, data.GoldColor, data.SecondaryColor,
                data.FlareSmall, 0.0,
                backGeo, lightning, plasmaDots, frontFlares, emitLightningToCenter: false);

            // =========================================================================
            // 4. AUDIO-REACTIVE & EVENT-DRIVEN DIMENSIONAL SHOCKWAVE RINGS
            // =========================================================================
            EmitShockwaveRings(activeCenter, timeSec, frame.TimeUs, data, beat, scale, backGeo);

            // =========================================================================
            // 5. RELATIVISTIC ORBITAL VORTEX STARDUST CLOUD (240+ swirling motes)
            // =========================================================================
            int moteCount = (int)Math.Clamp(Math.Round(220.0 * od), 90.0, 340.0);
            for (int m = 0; m < moteCount; m++)
            {
                ulong mid = (ulong)(m + 1) * 0x517CC1B727220A95UL;
                double rA = frame.Random.GetUnitDouble("mAng", mid);
                double rR = frame.Random.GetUnitDouble("mRad", mid);
                double rS = frame.Random.GetUnitDouble("mSpd", mid);
                double rT = frame.Random.GetUnitDouble("mTier", mid);

                double speed = (0.45 + 1.85 * rS) * (m % 2 == 0 ? 1.0 : -1.0);
                double ang = rA * Tau + timeSec * speed;
                double orbitRx = (68.0 + 250.0 * Math.Pow(rR, 0.72) + 34.0 * beat.Bass) * scale * data.TesseractScale;
                double orbitRy = orbitRx * (0.42 + 0.36 * rT);
                double tilt = (m % 3 - 1) * 0.34;
                double lx = Math.Cos(ang) * orbitRx;
                double ly = Math.Sin(ang) * orbitRy;
                double px = activeCenter.X + lx * Math.Cos(tilt) - ly * Math.Sin(tilt);
                double py = activeCenter.Y + lx * Math.Sin(tilt) + ly * Math.Cos(tilt);

                double twinkle = 0.45 + 0.55 * Math.Sin(timeSec * (8.0 + 12.0 * rS) + rA * 19.0);
                double mAlpha = Math.Clamp((0.35 + 0.65 * twinkle) * (0.68 + 0.32 * beat.Pulse), 0.0, 1.0);
                ColorRgba mCol = rT > 0.76
                    ? data.GoldColor
                    : (rT > 0.38 ? data.SecondaryColor : data.PrimaryColor);
                double mRad = (1.1 + 2.4 * Math.Pow(rT, 1.8)) * scale * (0.85 + 0.35 * beat.Bass);
                plasmaDots.Add(new Dot(new Point2(px, py), mRad, mCol.WithAlpha(mAlpha)));

                if (m % 24 == 0)
                {
                    double fSz = (16.0 + 20.0 * rT) * scale * twinkle;
                    frontFlares.Add(new AtlasSprite(
                        data.FlareSmall,
                        CenteredSpriteTransform(new Point2(px, py), fSz, fSz, ang),
                        mCol.WithAlpha(mAlpha * 0.78)));
                }
            }
        }

        // =========================================================================
        // 6. CUSTOM RENDERING OF DUAL NATIVE PARTICLE EMITTERS + COMET TRAILS!
        // =========================================================================
        var alive = frame.Particles.Alive;
        for (int i = 0; i < alive.Length; i++)
        {
            var pv = alive[i];
            long life = Math.Max(1L, pv.DeathUs - pv.BirthUs);
            double age = Math.Clamp((frame.TimeUs - pv.BirthUs) / (double)life, 0.0, 1.0);
            double fade = Math.Clamp(1.0 - age * age, 0.0, 1.0);
            if (fade <= 0.015) continue;

            bool isBurst = pv.Id.EmitterId == NovaBurstId;
            ColorRgba pCol = isBurst
                ? ColorRgba.Lerp(data.GoldColor, data.SecondaryColor, age)
                : ColorRgba.Lerp(data.PrimaryColor, data.SecondaryColor, age * 0.85);
            ColorRgba hotCore = ColorRgba.Lerp(pCol, ColorRgba.White, 0.55 * fade);

            double rPx = Math.Max(0.8, pv.SizePx * 0.5 * (0.35 + 0.85 * fade));
            plasmaDots.Add(new Dot(pv.Position, rPx, hotCore.WithAlpha(fade)));

            // Render smooth neon comet ribbon from native particle trail history!
            var trail = frame.Particles.GetTrail(pv.Id);
            if (trail.Length >= 2)
            {
                for (int t = 1; t < trail.Length; t++)
                {
                    double frac = t / (double)(trail.Length - 1);
                    double segW = Math.Max(0.7, rPx * 1.45 * frac);
                    double segA = Math.Clamp(fade * frac * 0.78, 0.0, 0.95);
                    lightning.Add(new Segment(trail[t - 1].Position, trail[t].Position, segW, pCol.WithAlpha(segA)));
                }
            }

            if (isBurst && age < 0.35 && (i % 5 == 0))
            {
                double fSz = (18.0 + 22.0 * (1.0 - age)) * scale;
                frontFlares.Add(new AtlasSprite(
                    data.FlareSmall,
                    CenteredSpriteTransform(pv.Position, fSz, fSz, age * 3.0 + i),
                    hotCore.WithAlpha(fade * 0.85)));
            }
        }

        output.DrawAtlasSprites(BackRingsOut, backRings.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : backRings.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(BackGeoOut, backGeo.Count == 0 ? ImmutableArray<Segment>.Empty : backGeo.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(LightningOut, lightning.Count == 0 ? ImmutableArray<Segment>.Empty : lightning.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(PlasmaDotsOut, plasmaDots.Count == 0 ? ImmutableArray<Dot>.Empty : plasmaDots.ToImmutable(), OverlayLayer.AboveText);
        output.DrawAtlasSprites(FrontFlaresOut, frontFlares.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : frontFlares.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void Emit4DTesseract(
        in VisualFrame frame,
        Point2 center,
        double radiusPx,
        double aXW,
        double aYW,
        double aZW,
        double aXY,
        double scale,
        AudioBeatState beat,
        ColorRgba outerCol,
        ColorRgba innerCol,
        ColorRgba goldCol,
        SpriteHandle flareSprite,
        double lightningDensity,
        ImmutableArray<Segment>.Builder backGeo,
        ImmutableArray<Segment>.Builder lightning,
        ImmutableArray<Dot>.Builder dots,
        ImmutableArray<AtlasSprite>.Builder flares,
        bool emitLightningToCenter)
    {
        double cXW = Math.Cos(aXW), sXW = Math.Sin(aXW);
        double cYW = Math.Cos(aYW), sYW = Math.Sin(aYW);
        double cZW = Math.Cos(aZW), sZW = Math.Sin(aZW);
        double cXY = Math.Cos(aXY), sXY = Math.Sin(aXY);

        // Project all 16 vertices of the 4D hypercube stack-allocated via span-like fixed helper calls
        // Note: store in a tiny local array? Wait - local fixed-size array triggers MKV2008? Let's avoid `new[]`!
        // Compute each edge's two endpoints inline via pure struct helper ProjectTesseractVertex (ZERO heap alloc!).
        double pulseBoost = 1.0 + 0.16 * beat.Pulse;
        double rScale = radiusPx * pulseBoost;

        // Draw all 32 edges with 4D perspective depth cueing (glow sheath + crisp inner wire)
        for (int e = 0; e < 32; e++)
        {
            int idxA = TesseractEdgeA[e];
            int idxB = TesseractEdgeB[e];
            ProjectedVertex vA = ProjectTesseractVertex(idxA, center, rScale, cXW, sXW, cYW, sYW, cZW, sZW, cXY, sXY);
            ProjectedVertex vB = ProjectTesseractVertex(idxB, center, rScale, cXW, sXW, cYW, sYW, cZW, sZW, cXY, sXY);

            double avgW = 0.5 * (vA.DepthW + vB.DepthW); // [-1..1]
            double wNorm = Math.Clamp((avgW + 1.0) * 0.5, 0.0, 1.0);
            int diffBit = idxA ^ idxB;
            ColorRgba edgeCol = diffBit == 8
                ? ColorRgba.Lerp(innerCol, goldCol, wNorm)   // 4th-dimension hyper-struts!
                : ColorRgba.Lerp(innerCol, outerCol, wNorm);

            double wBase = (1.35 + 2.15 * wNorm) * scale;
            double alpha = Math.Clamp(0.32 + 0.64 * wNorm, 0.0, 0.98);
            Point2 pA = new(vA.X, vA.Y);
            Point2 pB = new(vB.X, vB.Y);

            // Wide neon aura + crisp bright core wire
            backGeo.Add(new Segment(pA, pB, wBase * 2.5, edgeCol.WithAlpha(alpha * 0.34)));
            backGeo.Add(new Segment(pA, pB, wBase, ColorRgba.Lerp(edgeCol, ColorRgba.White, 0.45 * wNorm).WithAlpha(alpha)));
        }

        // Draw all 16 4D vertices as luminous star-nodes + optional lightning arcs to the center!
        ulong frameBucket = (ulong)Math.Floor((frame.TimeUs / 1_000_000.0) * 20.0);
        for (int v = 0; v < 16; v++)
        {
            ProjectedVertex pv = ProjectTesseractVertex(v, center, rScale, cXW, sXW, cYW, sYW, cZW, sZW, cXY, sXY);
            double wNorm = Math.Clamp((pv.DepthW + 1.0) * 0.5, 0.0, 1.0);
            Point2 pt = new(pv.X, pv.Y);
            ColorRgba vCol = ColorRgba.Lerp(innerCol, outerCol, wNorm);

            dots.Add(new Dot(pt, (2.0 + 3.2 * wNorm) * scale, ColorRgba.Lerp(vCol, ColorRgba.White, 0.55).WithAlpha(0.45 + 0.55 * wNorm)));
            if (wNorm > 0.48)
            {
                double fSz = (16.0 + 28.0 * wNorm + 14.0 * beat.Pulse) * scale;
                flares.Add(new AtlasSprite(
                    flareSprite,
                    CenteredSpriteTransform(pt, fSz, fSz, aXY + v * 0.4),
                    vCol.WithAlpha(Math.Clamp(0.45 + 0.50 * wNorm, 0.0, 0.95))));
            }

            if (emitLightningToCenter && lightningDensity > 0.05 && (v % 4 == (int)(frameBucket % 4)))
            {
                ulong lSeed = ((ulong)(v + 1) * 0xBF58476D1CE4E5B9UL) ^ (frameBucket * 0x9E3779B97F4A7C15UL);
                EmitLightningBolt(
                    frame, center, pt, lSeed, 8, (15.0 + 14.0 * beat.Bass) * scale,
                    (1.25 + 0.85 * beat.Pulse) * scale,
                    v % 2 == 0 ? outerCol : goldCol, 0.88, lightning);
            }
        }
    }

    private static ProjectedVertex ProjectTesseractVertex(
        int index,
        Point2 center,
        double radiusPx,
        double cXW, double sXW,
        double cYW, double sYW,
        double cZW, double sZW,
        double cXY, double sXY)
    {
        double x = (index & 1) != 0 ? 1.0 : -1.0;
        double y = (index & 2) != 0 ? 1.0 : -1.0;
        double z = (index & 4) != 0 ? 1.0 : -1.0;
        double w = (index & 8) != 0 ? 1.0 : -1.0;

        // 4D rotations across XW, YW, ZW, XY planes
        double nx = x * cXW - w * sXW;
        double nw = x * sXW + w * cXW;
        x = nx; w = nw;

        double ny = y * cYW - w * sYW;
        nw = y * sYW + w * cYW;
        y = ny; w = nw;

        double nz = z * cZW - w * sZW;
        nw = z * sZW + w * cZW;
        z = nz; w = nw;

        nx = x * cXY - y * sXY;
        ny = x * sXY + y * cXY;
        x = nx; y = ny;

        // 4D -> 3D stereographic perspective projection
        double wPersp = 1.0 / Math.Max(0.45, 2.75 - w);
        double x3 = x * wPersp;
        double y3 = y * wPersp;
        double z3 = z * wPersp;

        // 3D -> 2D camera perspective projection
        double zPersp = 2.65 / Math.Max(0.60, 3.10 - z3);
        return new ProjectedVertex(
            center.X + x3 * zPersp * radiusPx,
            center.Y + y3 * zPersp * radiusPx,
            w,
            z3);
    }

    private static void EmitDimensionalWeb(
        Point2 center,
        double halfSpan,
        double timeSec,
        AudioBeatState beat,
        double scale,
        ColorRgba primary,
        ColorRgba secondary,
        ColorRgba gold,
        ImmutableArray<Segment>.Builder backGeo)
    {
        // Dual sweeping hyperbolic energy ribbons framing the entire lyric stage
        const int steps = 40;
        for (int ribbon = 0; ribbon < 3; ribbon++)
        {
            double freq = 2.2 + ribbon * 0.9;
            double amp = (42.0 + ribbon * 26.0 + 24.0 * beat.Bass) * scale;
            double speed = (ribbon % 2 == 0 ? 2.4 : -2.9) * (1.0 + ribbon * 0.2);
            ColorRgba rCol = ribbon == 0 ? primary : (ribbon == 1 ? secondary : gold);
            double w = (2.2 - ribbon * 0.35 + 1.2 * beat.Pulse) * scale;

            Point2 prev = default;
            for (int s = 0; s <= steps; s++)
            {
                double u = s / (double)steps;
                double tNorm = u * 2.0 - 1.0;
                double env = Math.Sin(u * Math.PI);
                double x = center.X + tNorm * halfSpan * 1.18;
                double y = center.Y + Math.Sin(tNorm * Math.PI * freq + timeSec * speed + ribbon * 1.6) * amp * env;
                Point2 cur = new(x, y);
                if (s > 0)
                {
                    double segA = Math.Clamp(env * (0.48 + 0.36 * beat.Pulse), 0.0, 0.90);
                    backGeo.Add(new Segment(prev, cur, w * 2.4, rCol.WithAlpha(segA * 0.30)));
                    backGeo.Add(new Segment(prev, cur, w, ColorRgba.Lerp(rCol, ColorRgba.White, 0.35).WithAlpha(segA)));
                }
                prev = cur;
            }
        }

        // Precision cyber-arcane telemetry horizontal rail & diagonal perspective rays
        double railYTop = center.Y - (92.0 + 18.0 * beat.Bass) * scale;
        double railYBot = center.Y + (92.0 + 18.0 * beat.Bass) * scale;
        backGeo.Add(new Segment(new Point2(center.X - halfSpan * 1.12, railYTop), new Point2(center.X + halfSpan * 1.12, railYTop), 1.3 * scale, primary.WithAlpha(0.36)));
        backGeo.Add(new Segment(new Point2(center.X - halfSpan * 1.12, railYBot), new Point2(center.X + halfSpan * 1.12, railYBot), 1.3 * scale, secondary.WithAlpha(0.36)));

        const int rayCount = 12;
        for (int r = 0; r < rayCount; r++)
        {
            double ang = (r / (double)rayCount) * Tau + timeSec * 0.22;
            double rIn = (145.0 + 25.0 * beat.Pulse) * scale;
            double rOut = (275.0 + 75.0 * beat.Bass) * scale;
            ColorRgba rayCol = r % 2 == 0 ? primary : secondary;
            backGeo.Add(new Segment(
                new Point2(center.X + Math.Cos(ang) * rIn, center.Y + Math.Sin(ang) * rIn * 0.62),
                new Point2(center.X + Math.Cos(ang) * rOut, center.Y + Math.Sin(ang) * rOut * 0.62),
                (1.1 + 0.8 * beat.Pulse) * scale,
                rayCol.WithAlpha(0.28 + 0.26 * beat.Pulse)));
        }
    }

    private static void EmitShockwaveRings(
        Point2 center,
        double timeSec,
        long timeUs,
        HyperdimensionalOverdriveData data,
        AudioBeatState beat,
        double scale,
        ImmutableArray<Segment>.Builder backGeo)
    {
        // Beat-synced continuous expanding octagonal/polygonal energy shockwave
        double beatR = (65.0 + 250.0 * beat.BeatPhase) * scale * data.TesseractScale;
        double beatA = Math.Clamp(Math.Pow(1.0 - beat.BeatPhase, 1.6) * (0.65 + 0.35 * beat.Bass), 0.0, 0.95);
        if (beatA > 0.03)
        {
            DrawDistortedRing(center, beatR, 0.72, 36, timeSec * 2.5, (2.2 + 2.2 * (1.0 - beat.BeatPhase)) * scale, data.PrimaryColor.WithAlpha(beatA), backGeo);
        }

        // Token-ignition supernova shockwaves (scan recent TokenStarted timestamps within last 850ms)
        var starts = data.TokenStartTimesUs;
        for (int i = 0; i < starts.Length; i++)
        {
            long dt = timeUs - starts[i];
            if (dt < 0L || dt > 850_000L) continue;
            double u = dt / 850_000.0;
            double r = (42.0 + 290.0 * Curves.EaseOut(u)) * scale;
            double a = Math.Clamp(Math.Pow(1.0 - u, 1.8) * 0.88, 0.0, 0.95);
            ColorRgba col = i % 2 == 0 ? data.GoldColor : data.SecondaryColor;
            DrawDistortedRing(center, r, 0.68, 28, -timeSec * 3.2 + i, (2.6 * (1.0 - u) + 1.0) * scale, col.WithAlpha(a), backGeo);
        }
    }

    private static void DrawDistortedRing(
        Point2 center,
        double radius,
        double ySquash,
        int sides,
        double phase,
        double width,
        ColorRgba color,
        ImmutableArray<Segment>.Builder segs)
    {
        Point2 prev = default;
        for (int s = 0; s <= sides; s++)
        {
            double a = (s / (double)sides) * Tau + phase * 0.35;
            double wobble = 1.0 + 0.06 * Math.Sin(a * 6.0 + phase * 2.0);
            Point2 cur = new(center.X + Math.Cos(a) * radius * wobble, center.Y + Math.Sin(a) * radius * ySquash * wobble);
            if (s > 0)
            {
                segs.Add(new Segment(prev, cur, width * 2.1, color.WithAlpha(color.Alpha * 0.32)));
                segs.Add(new Segment(prev, cur, width, color));
            }
            prev = cur;
        }
    }

    private static void EmitLightningBolt(
        in VisualFrame frame,
        Point2 start,
        Point2 end,
        ulong seed,
        int steps,
        double jitterPx,
        double widthPx,
        ColorRgba glowColor,
        double alpha,
        ImmutableArray<Segment>.Builder lightning)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 2.0) return;

        double nx = -dy / len;
        double ny = dx / len;

        Point2 prev = start;
        ColorRgba outerCol = glowColor.WithAlpha(Math.Clamp(alpha * 0.48, 0.0, 0.95));
        ColorRgba coreCol = ColorRgba.Lerp(glowColor, ColorRgba.White, 0.78).WithAlpha(Math.Clamp(alpha, 0.0, 1.0));

        for (int s = 1; s <= steps; s++)
        {
            double u = s / (double)steps;
            double env = Math.Sin(u * Math.PI);
            double r = (frame.Random.GetUnitDouble("bolt", seed + (ulong)s * 37UL) * 2.0 - 1.0) * jitterPx * env;
            Point2 cur = s == steps
                ? end
                : new Point2(start.X + dx * u + nx * r, start.Y + dy * u + ny * r);

            lightning.Add(new Segment(prev, cur, Math.Max(1.0, widthPx * 2.5), outerCol));
            lightning.Add(new Segment(prev, cur, Math.Max(0.8, widthPx * 0.85), coreCol));

            // Occasional jagged fork sub-branch off the midpoint!
            if (s == steps / 2)
            {
                double bRnd = frame.Random.GetUnitDouble("fork", seed + 991UL);
                double bAng = Math.Atan2(dy, dx) + (bRnd > 0.5 ? 0.65 : -0.65);
                double bLen = len * (0.28 + 0.22 * bRnd);
                Point2 midFork = new(cur.X + Math.Cos(bAng) * bLen * 0.55 + nx * r * 0.4, cur.Y + Math.Sin(bAng) * bLen * 0.55 + ny * r * 0.4);
                Point2 endFork = new(cur.X + Math.Cos(bAng) * bLen, cur.Y + Math.Sin(bAng) * bLen);
                lightning.Add(new Segment(cur, midFork, Math.Max(0.9, widthPx * 1.6), outerCol));
                lightning.Add(new Segment(cur, midFork, Math.Max(0.6, widthPx * 0.55), coreCol));
                lightning.Add(new Segment(midFork, endFork, Math.Max(0.7, widthPx * 1.1), outerCol));
            }

            prev = cur;
        }
    }

    private static AudioBeatState SampleAudioOrFallback(AudioFeatures audio, long timeUs, double fallbackBpm)
    {
        var sample = audio.GetAt(timeUs);
        if (sample.Availability == AudioAvailability.Available && sample.Values is { } v)
        {
            double phase = v.BeatPhase ?? Fract((timeUs / 1_000_000.0) * (fallbackBpm / 60.0));
            return new AudioBeatState(Math.Clamp(v.Pulse, 0.0, 1.0), Math.Clamp(v.BassLevel, 0.0, 1.0), phase);
        }

        double beatPos = (timeUs / 1_000_000.0) * (Math.Max(40.0, fallbackBpm) / 60.0);
        double frac = Fract(beatPos);
        double pulse = Math.Exp(-frac * 4.8);
        double bass = Math.Exp(-frac * 3.2) * (0.72 + 0.28 * Math.Sin(beatPos * Math.PI));
        return new AudioBeatState(Math.Clamp(pulse, 0.0, 1.0), Math.Clamp(bass, 0.0, 1.0), frac);
    }

    private static double Fract(double x) => x - Math.Floor(x);

    // Safe 3D orthogonal projection Rx * Ry * Rz with non-zero determinant guard
    private static Affine2 Project3DAbout(
        Point2 pivot,
        double scale,
        double rx,
        double ry,
        double rz,
        double offsetX,
        double offsetY)
    {
        double s = Math.Max(0.06, scale);
        double cosX = Math.Cos(rx);
        double sinX = Math.Sin(rx);
        double cosY = Math.Cos(ry);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        if (Math.Abs(cosX) < 0.08) cosX = cosX >= 0.0 ? 0.08 : -0.08;
        if (Math.Abs(cosY) < 0.08) cosY = cosY >= 0.0 ? 0.08 : -0.08;

        double a = s * (cosY * cosZ);
        double c = s * (-cosY * sinZ);
        double b = s * (sinZ * cosX + cosZ * sinY * sinX);
        double d = s * (cosZ * cosX - sinZ * sinY * sinX);

        double tx = pivot.X + offsetX - (a * pivot.X + c * pivot.Y);
        double ty = pivot.Y + offsetY - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, tx, ty);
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
}
