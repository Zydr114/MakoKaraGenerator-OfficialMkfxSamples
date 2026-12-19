using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct CageRubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public sealed record BloodCageChoreoData(
    ColorRgba CageColor,
    ColorRgba SlashColor,
    double LineOpacity,
    double EnterOffsetPx,
    double SlashCos,
    double SlashSin,
    double ExitBlurPx,
    bool EnableGlow,
    bool EnableWipe,
    bool EnableAudioPulse,
    WipeValue SoftWipe,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableDictionary<RubyId, ImmutableArray<CageRubySegmentSpan>> RubySegments,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class BloodCageChoreo : IPureKaraokeEffect<BloodCageChoreoData>, IPureVisualEffect<BloodCageChoreoData>
{
    private const int TableSteps = 32;
    private const double EnterCharUs = 260_000.0;
    private const double EnterStaggerUs = 34_000.0;
    private const double DefaultExitDurationUs = 720_000.0;
    private const double ExitCharUs = 340_000.0;
    private const double ExitStaggerUs = 24_000.0;

    private static readonly OutputId CageLinesOut = new("cage_lines");
    private static readonly OutputId SlashTracesOut = new("slash_traces");
    private static readonly OutputId SparkNodesOut = new("spark_nodes");

    private readonly record struct LineOrder(int Rank, int Count);
    private readonly record struct EnterTiming(double StartOffsetUs, double CharDurationUs);
    private readonly record struct ExitTiming(double StartOffsetUs, double CharDurationUs);
    private readonly record struct SliceTiming(bool HasTiming, long StartUs, long EndUs);

    public BloodCageChoreoData Declare(DeclareContext source)
    {
        ColorRgba cageColor = source.Parameters.GetColor("cageColor");
        ColorRgba slashColor = source.Parameters.GetColor("slashColor");
        double lineOpacity = Math.Clamp(source.Parameters.GetNumber("lineOpacity"), 0.0, 1.0);
        double enterOffsetPx = Math.Clamp(source.Parameters.GetNumber("enterOffsetPx"), 0.0, 48.0);
        double slashAngleDeg = Math.Clamp(source.Parameters.GetNumber("slashAngleDeg"), -45.0, 45.0);
        double slashRad = slashAngleDeg * (Math.PI / 180.0);
        double exitBlurPx = Math.Clamp(source.Parameters.GetNumber("exitBlurPx"), 0.0, 14.0);
        bool enableGlow = source.Parameters.GetBoolean("enableGlow");
        bool enableWipe = source.Parameters.GetBoolean("enableWipe");
        bool enableAudioPulse = source.Parameters.GetBoolean("enableAudioPulse");

        // 1. Deterministic per-token seed lookup
        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var srcTokens = source.Content.Tokens;
        for (int i = 0; i < srcTokens.Length; i++)
        {
            var tokenId = srcTokens[i].Id;
            if (!seedBuilder.ContainsKey(tokenId))
            {
                seedBuilder.Add(tokenId, (ulong)(i + 1));
            }
        }

        // 2. Ruby segment lookup table (supports segmented & unsegmented Ruby)
        var rubyBuilder = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<CageRubySegmentSpan>>();
        var srcRubies = source.Content.Ruby;
        for (int i = 0; i < srcRubies.Length; i++)
        {
            var ruby = srcRubies[i];
            if (rubyBuilder.ContainsKey(ruby.Id))
                continue;

            var segs = ruby.Segments;
            var spanBuilder = ImmutableArray.CreateBuilder<CageRubySegmentSpan>(segs.Length);
            int utf16Pos = 0;
            for (int s = 0; s < segs.Length; s++)
            {
                int len = segs[s].Text.Length;
                spanBuilder.Add(new CageRubySegmentSpan(utf16Pos, utf16Pos + len, segs[s].TimeRange));
                utf16Pos += len;
            }
            rubyBuilder.Add(ruby.Id, spanBuilder.ToImmutable());
        }

        // 3. Prebuilt zero-allocation restrained glow table (soft crimson-ivory bloom, non-blinding)
        ColorRgba glowColor = BlendColor(cageColor, slashColor, 0.35, 1.0);
        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double norm = i / (double)TableSteps;
            double op = Math.Clamp(0.42 * norm, 0.0, 0.45);
            double blur = 4.0 + 6.0 * norm;
            double spread = 0.5 * norm;
            glowBuilder.Add(new GlowValue(glowColor, op, blur, spread));
        }

        // 4. Restrained feathered wipe
        var wipeHighlight = new WipeHighlightValue(
            slashColor,
            widthRatio: 0.20,
            opacity: 0.30,
            blend: WipeHighlightBlend.Screen);
        var softWipe = new WipeValue(featherRatio: 0.22, highlight: wipeHighlight);

        // 5. Prebuilt zero-allocation local blur table with full-canvas fit transform (anti-clipping)
        GraphHandle blurGraph = source.Resources.GetGraph("token-blur");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var blurBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double sigma = exitBlurPx * (i / (double)TableSteps);
            var paramValues = new ParameterValues([new("blurSigmaPx", new ParameterValue.Number(sigma))]);
            blurBuilder.Add(new GraphBindingValue(blurGraph, paramValues, GraphUniformValues.Empty, fitTransform));
        }

        return new BloodCageChoreoData(
            cageColor,
            slashColor,
            lineOpacity,
            enterOffsetPx,
            Math.Cos(slashRad),
            Math.Sin(slashRad),
            exitBlurPx,
            enableGlow,
            enableWipe,
            enableAudioPulse,
            softWipe,
            seedBuilder.ToImmutable(),
            rubyBuilder.ToImmutable(),
            glowBuilder.ToImmutable(),
            blurBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(CageLinesOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SlashTracesOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(SparkNodesOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, BloodCageChoreoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        // Read audio pulse once per frame (zero-allocation)
        double audioPulse = 0.0;
        if (data.EnableAudioPulse)
        {
            var sample = frame.Audio.GetAt(frame.TimeUs);
            if (sample.Availability == AudioAvailability.Available && sample.Values is { } vals)
            {
                audioPulse = Math.Clamp(vals.Pulse * 0.65 + vals.BassLevel * 0.35, 0.0, 1.0);
            }
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int geomIndex = FindGeometryIndex(geometries, token.WithRuby);
            if (geomIndex < 0)
                continue;

            var geom = geometries[geomIndex];
            if (!geom.BaseGeometry.CanTransformIndependently)
                continue;

            // Find matching TextLineLoad (Active vs ExitReplica)
            TextLineLoad? load = FindLineLoad(loads, token.BindingId);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long? hideUs = load?.HideTimeUs ?? pres?.HideTimeUs;

            LineOrder order = ComputeLineOrder(tokens, geometries, i, token.BindingId, geom.BaseGeometry.AdvanceBounds.Center.X);
            ulong seed = data.TokenSeeds.ContainsKey(token.TokenId) ? data.TokenSeeds[token.TokenId] : (ulong)(i + 1);
            double rJitter = frame.Random.GetUnitDouble("cage-jitter", seed);
            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;

            // === PHASE A: ExitReplica (Diagonal slash-cleave dissolve exit) ===
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long exitStartBaseUs = load.HideTimeUs ?? pres?.HideTimeUs ?? frame.TimeUs;
                double exitDurUs = load.ExitDurationUs > 0 ? load.ExitDurationUs : DefaultExitDurationUs;
                ExitTiming timing = ComputeExitTiming(order.Rank, order.Count, exitDurUs);

                double elapsedSinceHide = frame.TimeUs - exitStartBaseUs;
                double exitU = Math.Clamp((elapsedSinceHide - timing.StartOffsetUs) / timing.CharDurationUs, 0.0, 1.0);

                if (exitU >= 1.0)
                {
                    // Must keep writing 0 opacity after exit finishes to prevent re-flashing!
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (exitU > 0.0)
                {
                    double easeOut = Curves.EaseOut(exitU);
                    double easeIn = exitU * exitU;
                    double dirSign = (order.Rank % 2 == 0) ? 1.0 : -1.0;

                    // Crisp diagonal cleave drift with gentle vertical clearance so back-to-back lines never muddy each other
                    double slideDist = (22.0 + 12.0 * rJitter) * easeOut * dirSign;
                    double dx = data.SlashCos * slideDist;
                    double dy = data.SlashSin * slideDist + dirSign * (14.0 * easeOut) - 10.0 * easeIn;
                    double rotRad = dirSign * (0.075 + 0.03 * rJitter) * easeIn;
                    double scaleX = Math.Clamp(1.0 + 0.035 * easeOut, 0.08, 1.4);
                    double scaleY = Math.Clamp(1.0 - 0.16 * easeIn, 0.08, 1.2);

                    Affine2 exitMat = BuildLocalTransform(pivot, dx, dy, scaleX, scaleY, rotRad);
                    output.AppendTransform(token.WithRuby, exitMat);

                    // Swift readable fade so the exiting line clears the centerline cleanly
                    double invFade = Math.Clamp(1.0 - exitU, 0.0, 1.0);
                    double opacity = Math.Clamp(invFade * Math.Sqrt(invFade), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, opacity);

                    if (data.ExitBlurPx > 0.05 && exitU > 0.04)
                    {
                        double blurFrac = Math.Clamp(easeOut * 1.05, 0.0, 1.0);
                        int idx = Math.Clamp((int)Math.Round(blurFrac * TableSteps), 1, TableSteps);
                        output.BindGraph(token.WithRuby, data.BlurTable[idx]);
                    }
                }
                continue;
            }

            // === PHASE B: Active Line Entry (Adaptive narrow-slit convergence) ===
            long visibleSpanUs = (hideUs is { } h && h > revealUs) ? (h - revealUs) : 3_000_000L;
            EnterTiming enterTiming = ComputeEnterTiming(order.Rank, order.Count, visibleSpanUs);
            double elapsedReveal = frame.TimeUs - revealUs;

            if (elapsedReveal < enterTiming.StartOffsetUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterU = Math.Clamp((elapsedReveal - enterTiming.StartOffsetUs) / enterTiming.CharDurationUs, 0.0, 1.0);
            double enterDx = 0.0;
            double enterDy = 0.0;
            double enterScaleX = 1.0;
            double enterScaleY = 1.0;

            if (enterU < 1.0)
            {
                double ease = Curves.EaseOut(enterU);
                double inv = 1.0 - ease;
                double sign = (order.Rank % 2 == 0) ? 1.0 : -1.0;

                // Subtle narrow-slit vertical & diagonal convergence ("狭い / 無条件牢獄")
                enterDx = data.SlashCos * (data.EnterOffsetPx * 0.42 * sign) * inv;
                enterDy = data.EnterOffsetPx * 0.65 * (order.Rank % 2 == 0 ? 1.0 : -0.75) * inv;
                enterScaleX = Math.Clamp(1.0 + 0.045 * inv, 0.1, 1.3);
                enterScaleY = Math.Clamp(1.0 - 0.12 * inv, 0.1, 1.2);

                double enterOpacity = Math.Clamp(Curves.EaseOut(Math.Clamp(enterU * 1.15, 0.0, 1.0)), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, enterOpacity);

                // Subtle entry focus-in blur (max 42% of exitBlurPx, clears quickly so short lines stay crisp)
                if (data.ExitBlurPx > 0.1 && enterU < 0.72)
                {
                    double focusInv = 1.0 - Math.Clamp(enterU / 0.72, 0.0, 1.0);
                    double blurFrac = focusInv * focusInv * 0.42;
                    int idx = Math.Clamp((int)Math.Round(blurFrac * TableSteps), 0, TableSteps);
                    if (idx > 0)
                    {
                        output.BindGraph(token.WithRuby, data.BlurTable[idx]);
                    }
                }
            }

            // === PHASE C: Active Performance (Restrained heartbeat focus + soft wipe + gentle glow) ===
            if (data.EnableWipe)
            {
                output.SetWipe(token.WithRuby, data.SoftWipe);
            }

            double perfScale = 1.0;
            double perfDy = 0.0;
            double perfRot = 0.0;

            if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
            {
                double p = Math.Clamp(prog, 0.0, 1.0);
                // Smooth rise and settle bell curve across the sung token
                double bell = Math.Sin(p * Math.PI);
                double attack = Curves.EaseOut(Math.Clamp(p / 0.28, 0.0, 1.0));
                double env = Math.Clamp(bell * 0.75 + attack * (1.0 - p) * 0.55, 0.0, 1.0);

                double beatBoost = audioPulse * 0.014;
                perfScale = 1.0 + 0.042 * env + beatBoost;
                perfDy = -4.2 * env - audioPulse * 1.2;
                perfRot = (rJitter - 0.5) * 0.016 * env;

                if (data.EnableGlow)
                {
                    double glowNorm = Math.Clamp(env * 0.85 + audioPulse * 0.22, 0.0, 1.0);
                    int gIdx = Math.Clamp((int)Math.Round(glowNorm * TableSteps), 1, TableSteps);
                    output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[gIdx]);
                }
            }
            else if (token.Performance.IsSung && data.EnableGlow)
            {
                // Very faint residual warmth on sung tokens after passing
                output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[4]);
            }

            double finalScaleX = Math.Clamp(enterScaleX * perfScale, 0.08, 1.35);
            double finalScaleY = Math.Clamp(enterScaleY * perfScale, 0.08, 1.35);
            double finalDx = enterDx;
            double finalDy = enterDy + perfDy;

            if (Math.Abs(finalDx) > 0.001 || Math.Abs(finalDy) > 0.001 ||
                Math.Abs(finalScaleX - 1.0) > 0.0005 || Math.Abs(finalScaleY - 1.0) > 0.0005 ||
                Math.Abs(perfRot) > 0.0005)
            {
                Affine2 mat = BuildLocalTransform(pivot, finalDx, finalDy, finalScaleX, finalScaleY, perfRot);
                output.AppendTransform(token.WithRuby, mat);
            }

            // === Ruby cluster fine-grained synchronization ===
            EvaluateRubyClusters(in frame, data, token, geom, output);
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, BloodCageChoreoData data, VisualOutput output)
    {
        var cageSegments = ImmutableArray.CreateBuilder<Segment>();
        var slashSegments = ImmutableArray.CreateBuilder<Segment>();
        var sparkDots = ImmutableArray.CreateBuilder<Dot>();

        if (data.LineOpacity > 0.01)
        {
            var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
            var geoms = frame.FinalGeometry.Tokens;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                int geomIndex = FindGeometryIndex(geoms, token.WithRuby);
                if (geomIndex < 0)
                    continue;

                var geom = geoms[geomIndex];
                if (!geom.BaseGeometry.CanTransformIndependently)
                    continue;

                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
                long revealUs = pres?.RevealTimeUs ?? 0L;
                long? hideUs = pres?.HideTimeUs;

                Rect2 localBox = geom.BaseGeometry.AdvanceBounds;
                Point2 localCenter = localBox.Center;
                double halfW = Math.Max(localBox.Width * 0.5, 10.0);
                double halfH = Math.Max(localBox.Height * 0.5, 16.0);
                LineOrder order = ComputeLineOrder(tokens, geoms, i, token.BindingId, localCenter.X);

                // 1. Entry transient cage bracket lines (BehindText, outside glyph ink box)
                bool isExiting = hideUs is { } hTime && frame.TimeUs >= hTime;
                if (!isExiting)
                {
                    long visibleSpanUs = (hideUs is { } h && h > revealUs) ? (h - revealUs) : 3_000_000L;
                    EnterTiming enterTiming = ComputeEnterTiming(order.Rank, order.Count, visibleSpanUs);
                    double enterU = (frame.TimeUs - revealUs - enterTiming.StartOffsetUs) / enterTiming.CharDurationUs;

                    if (enterU > 0.03 && enterU < 0.92)
                    {
                        double env = Math.Sin(Math.Clamp((enterU - 0.03) / 0.89, 0.0, 1.0) * Math.PI);
                        double alpha = Math.Clamp(data.LineOpacity * 0.62 * env, 0.0, 0.72);
                        double spread = 1.0 + 0.35 * (1.0 - Curves.EaseOut(Math.Clamp(enterU, 0.0, 1.0)));

                        // Crisp horizontal crimson cage bars framing top & bottom edge of the glyph
                        Point2 topL = geom.BaseGeometry.MapPoint(new Point2(localCenter.X - halfW * 0.65 * spread, localBox.Top - 5.0));
                        Point2 topR = geom.BaseGeometry.MapPoint(new Point2(localCenter.X + halfW * 0.65 * spread, localBox.Top - 5.0));
                        Point2 botL = geom.BaseGeometry.MapPoint(new Point2(localCenter.X - halfW * 0.65 * spread, localBox.Bottom + 5.0));
                        Point2 botR = geom.BaseGeometry.MapPoint(new Point2(localCenter.X + halfW * 0.65 * spread, localBox.Bottom + 5.0));

                        ColorRgba barCol = WithAlpha(data.CageColor, alpha);
                        cageSegments.Add(new Segment(topL, topR, 1.4, barCol));
                        cageSegments.Add(new Segment(botL, botR, 1.4, barCol));

                        // Faint diagonal guide whisker on first/last/alternating tokens
                        if (order.Rank % 2 == 0)
                        {
                            double diagSpan = halfH * 0.62 * env;
                            Point2 wCenter = geom.BaseGeometry.MapPoint(localCenter);
                            Point2 d0 = new(wCenter.X - data.SlashCos * diagSpan, wCenter.Y - data.SlashSin * diagSpan);
                            Point2 d1 = new(wCenter.X + data.SlashCos * diagSpan, wCenter.Y + data.SlashSin * diagSpan);
                            cageSegments.Add(new Segment(d0, d1, 1.0, WithAlpha(data.CageColor, alpha * 0.55)));
                        }
                    }

                    // Subtle accent pin dot under the active sung token
                    if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                    {
                        double p = Math.Clamp(prog, 0.0, 1.0);
                        double env = Math.Sin(p * Math.PI);
                        Point2 underL = geom.BaseGeometry.MapPoint(new Point2(localBox.Left + 4.0, localBox.Bottom + 7.0));
                        Point2 underR = geom.BaseGeometry.MapPoint(new Point2(localBox.Left + 4.0 + Math.Max(localBox.Width - 8.0, 4.0) * p, localBox.Bottom + 7.0));
                        double uAlpha = Math.Clamp(data.LineOpacity * 0.55 * (0.35 + 0.65 * env), 0.0, 0.65);
                        cageSegments.Add(new Segment(underL, underR, 1.5, WithAlpha(data.CageColor, uAlpha)));
                        sparkDots.Add(new Dot(underR, 1.8 + 0.9 * env, WithAlpha(data.SlashColor, uAlpha * 0.95)));
                    }
                }
                else if (hideUs is { } exitBaseUs)
                {
                    // 2. ExitReplica transient diagonal slash cleave hairlines (AboveText)
                    double elapsedHide = frame.TimeUs - exitBaseUs;
                    if (elapsedHide >= 0.0 && elapsedHide <= DefaultExitDurationUs)
                    {
                        ExitTiming timing = ComputeExitTiming(order.Rank, order.Count, DefaultExitDurationUs);
                        double exitU = (elapsedHide - timing.StartOffsetUs) / timing.CharDurationUs;

                        if (exitU > 0.03 && exitU < 0.68)
                        {
                            double tNorm = Math.Clamp((exitU - 0.03) / 0.65, 0.0, 1.0);
                            double flashEnv = Math.Sin(tNorm * Math.PI);
                            double grow = Curves.EaseOut(Math.Clamp(tNorm * 1.4, 0.0, 1.0));
                            double slashLen = (halfW + halfH) * (0.48 + 0.34 * grow);

                            Point2 wCenter = geom.BaseGeometry.MapPoint(localCenter);
                            Point2 s0 = new(wCenter.X - data.SlashCos * slashLen, wCenter.Y - data.SlashSin * slashLen);
                            Point2 s1 = new(wCenter.X + data.SlashCos * slashLen, wCenter.Y + data.SlashSin * slashLen);

                            double outerA = Math.Clamp(data.LineOpacity * 0.58 * flashEnv, 0.0, 0.65);
                            double coreA = Math.Clamp(data.LineOpacity * 0.78 * flashEnv * (1.0 - tNorm * 0.35), 0.0, 0.80);

                            cageSegments.Add(new Segment(s0, s1, 3.2 * (1.0 - 0.45 * tNorm), WithAlpha(data.CageColor, outerA * 0.55)));
                            slashSegments.Add(new Segment(s0, s1, Math.Max(0.8, 1.6 * (1.0 - 0.5 * tNorm)), WithAlpha(data.SlashColor, coreA)));

                            // Tiny pinpoint spark at leading tip of slash
                            Point2 tip = new(
                                wCenter.X + data.SlashCos * slashLen * (0.3 + 0.7 * grow),
                                wCenter.Y + data.SlashSin * slashLen * (0.3 + 0.7 * grow));
                            sparkDots.Add(new Dot(tip, Math.Max(1.1, 2.2 * flashEnv), WithAlpha(data.SlashColor, coreA)));
                        }
                    }
                }
            }
        }

        output.DrawSegments(CageLinesOut, cageSegments.Count == 0 ? ImmutableArray<Segment>.Empty : cageSegments.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(SlashTracesOut, slashSegments.Count == 0 ? ImmutableArray<Segment>.Empty : slashSegments.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(SparkNodesOut, sparkDots.Count == 0 ? ImmutableArray<Dot>.Empty : sparkDots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void EvaluateRubyClusters(
        in TextFrame frame,
        BloodCageChoreoData data,
        FrameToken token,
        TokenGeometrySample geom,
        TextOutput output)
    {
        var clusters = geom.Clusters;
        if (clusters.Length == 0 || geom.Ruby.Length == 0)
            return;

        TimeRange? tokenRange = token.Performance.TimeRange;

        for (int c = 0; c < clusters.Length; c++)
        {
            var cluster = clusters[c];
            if (cluster.Target.RubyId is not { } rubyId || !cluster.Geometry.CanTransformIndependently)
                continue;

            SliceTiming timing = ResolveRubyClusterTiming(data, rubyId, clusters, c, tokenRange);
            if (!timing.HasTiming || frame.TimeUs < timing.StartUs || frame.TimeUs >= timing.EndUs)
                continue;

            double dur = Math.Max(1.0, (double)(timing.EndUs - timing.StartUs));
            double p = Math.Clamp((frame.TimeUs - timing.StartUs) / dur, 0.0, 1.0);
            double bell = Math.Sin(p * Math.PI);

            double scale = 1.0 + 0.055 * bell;
            double dy = -2.8 * bell;
            Point2 cPivot = cluster.Geometry.AdvanceBounds.Center;
            output.AppendTransform(cluster.Target, BuildLocalTransform(cPivot, 0.0, dy, scale, scale, 0.0));
        }
    }

    private static SliceTiming ResolveRubyClusterTiming(
        BloodCageChoreoData data,
        RubyId rubyId,
        ImmutableArray<TextClusterGeometrySample> clusters,
        int clusterIndex,
        TimeRange? tokenRange)
    {
        var current = clusters[clusterIndex];
        TimeRange? segmentRange = null;
        int segStartUtf16 = 0;
        int segEndUtf16 = int.MaxValue;

        if (data.RubySegments.ContainsKey(rubyId))
        {
            var spans = data.RubySegments[rubyId];
            for (int s = 0; s < spans.Length; s++)
            {
                if (current.Utf16Start >= spans[s].Utf16Start && current.Utf16Start < spans[s].Utf16End)
                {
                    segStartUtf16 = spans[s].Utf16Start;
                    segEndUtf16 = spans[s].Utf16End;
                    segmentRange = spans[s].TimeRange;
                    break;
                }
            }
        }

        TimeRange? effectiveRange = segmentRange ?? tokenRange;
        if (effectiveRange is not { IsValid: true } range)
            return new SliceTiming(false, 0L, 0L);

        // Proportional width slicing across clusters belonging to the same Ruby segment
        double totalWidth = 0.0;
        double beforeWidth = 0.0;
        double myWidth = Math.Max(0.0, current.Geometry.AdvanceBounds.Width);
        int groupCount = 0;
        int myOrdinal = 0;

        for (int k = 0; k < clusters.Length; k++)
        {
            var other = clusters[k];
            if (other.Target.RubyId != rubyId)
                continue;
            if (other.Utf16Start < segStartUtf16 || other.Utf16Start >= segEndUtf16)
                continue;

            double w = Math.Max(0.0, other.Geometry.AdvanceBounds.Width);
            if (k < clusterIndex)
            {
                beforeWidth += w;
                myOrdinal++;
            }
            totalWidth += w;
            groupCount++;
        }

        if (groupCount <= 1)
            return new SliceTiming(true, range.StartUs, range.EndUs);

        double startRatio = totalWidth > 0.01 ? (beforeWidth / totalWidth) : (myOrdinal / (double)groupCount);
        double endRatio = totalWidth > 0.01 ? ((beforeWidth + myWidth) / totalWidth) : ((myOrdinal + 1) / (double)groupCount);
        long sUs = range.StartUs + (long)Math.Round(range.DurationUs * startRatio);
        long eUs = range.StartUs + (long)Math.Round(range.DurationUs * endRatio);
        if (eUs <= sUs)
            eUs = sUs + 1L;
        return new SliceTiming(true, sUs, eUs);
    }

    private static EnterTiming ComputeEnterTiming(int rank, int count, long visibleSpanUs)
    {
        double rawTotal = Math.Max(0, count - 1) * EnterStaggerUs + EnterCharUs;
        // Never consume more than 36% of a line's visible lifetime (handles 0.3s rapid C-section phrases cleanly!)
        double maxBudget = Math.Max(65_000.0, visibleSpanUs * 0.36);
        double scale = rawTotal > maxBudget ? (maxBudget / rawTotal) : 1.0;
        double charUs = Math.Max(45_000.0, EnterCharUs * scale);
        double staggerUs = EnterStaggerUs * scale;
        return new EnterTiming(rank * staggerUs, charUs);
    }

    private static ExitTiming ComputeExitTiming(int rank, int count, double exitDurationUs)
    {
        double rawTotal = Math.Max(0, count - 1) * ExitStaggerUs + ExitCharUs;
        double budget = Math.Max(120_000.0, exitDurationUs * 0.96);
        double scale = rawTotal > budget ? (budget / rawTotal) : 1.0;
        double charUs = Math.Max(80_000.0, ExitCharUs * scale);
        double staggerUs = ExitStaggerUs * scale;
        return new ExitTiming(rank * staggerUs, charUs);
    }

    private static TextLineLoad? FindLineLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int i = 0; i < loads.Length; i++)
        {
            if (loads[i].Line.BindingId == bindingId)
                return loads[i];
        }
        return null;
    }

    private static int FindGeometryIndex(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static LineOrder ComputeLineOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int currentIndex,
        BindingId bindingId,
        double currentCenterX)
    {
        int rank = 0;
        int count = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;

            int gIdx = FindGeometryIndex(geometries, tokens[j].WithRuby);
            if (gIdx < 0)
                continue;

            count++;
            if (j == currentIndex)
                continue;

            double otherX = geometries[gIdx].BaseGeometry.AdvanceBounds.Center.X;
            if (otherX < currentCenterX - 0.5 || (Math.Abs(otherX - currentCenterX) <= 0.5 && j < currentIndex))
            {
                rank++;
            }
        }
        return new LineOrder(rank, Math.Max(1, count));
    }

    private static Affine2 BuildLocalTransform(Point2 pivot, double dx, double dy, double sx, double sy, double rotRad)
    {
        double safeSx = Math.Max(0.05, sx);
        double safeSy = Math.Max(0.05, sy);
        double c = Math.Cos(rotRad);
        double s = Math.Sin(rotRad);

        // Matrix: Translate(pivot + (dx, dy)) * Rotate(rotRad) * Scale(sx, sy) * Translate(-pivot)
        double a = c * safeSx;
        double b = s * safeSx;
        double mC = -s * safeSy;
        double d = c * safeSy;
        double tx = pivot.X + dx - (a * pivot.X + mC * pivot.Y);
        double ty = pivot.Y + dy - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, mC, d, tx, ty);
    }

    private static ColorRgba WithAlpha(ColorRgba c, double alpha)
        => new(c.Red, c.Green, c.Blue, Math.Clamp(alpha, 0.0, 1.0));

    private static ColorRgba BlendColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * u, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * u, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * u, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }
}
