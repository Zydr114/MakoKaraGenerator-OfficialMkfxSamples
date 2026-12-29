using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record OutlineCalligraphyRevealData(
    long EnterDurationUs,
    double StrokeWidthPx,
    double NibSparkSizePx,
    ColorRgba InkColor,
    ColorRgba NibColor,
    GlowValue? NibGlow,
    ImmutableArray<GraphBindingValue> EnterTable,
    ImmutableArray<GraphBindingValue> ExitTable) : PreparedEffect;

public sealed class OutlineCalligraphyReveal
    : IPureKaraokeEffect<OutlineCalligraphyRevealData>,
      IPureVisualEffect<OutlineCalligraphyRevealData>
{
    private const int GraphSteps = 48;
    private static readonly OutputId NibSegmentsOut = new("nibSegments");
    private static readonly OutputId NibDotsOut = new("nibDots");
    private static readonly EmitterId OutlineEmitter = new("outlineMotes");
    private static readonly EmitterId SweepEmitter = new("sweepMotes");

    public OutlineCalligraphyRevealData Declare(DeclareContext source)
    {
        long enterDurationUs = source.Parameters.GetDuration("enterDurationMs");
        double strokeWidthPx = source.Parameters.GetNumber("strokeWidthPx");
        double nibSparkSizePx = source.Parameters.GetNumber("nibSparkSizePx");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        ColorRgba inkColor = source.Parameters.GetColor("inkColor");
        ColorRgba nibColor = source.Parameters.GetColor("nibColor");

        ParameterValues graphParams = new([
            new("inkColor", new ParameterValue.Color(inkColor)),
            new("nibColor", new ParameterValue.Color(nibColor)),
            new("strokeWidthPx", new ParameterValue.Number(strokeWidthPx)),
        ]);

        GraphHandle graph = source.Resources.GetGraph("calligraphy-reveal-graph");
        Rect2 canvasBounds = new(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y));
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        for (int s = 0; s <= GraphSteps; s++)
        {
            double u = s / (double)GraphSteps;
            double enterGlint = Math.Sin(u * Math.PI);
            var enterUniforms = new GraphUniformValues([
                new(("trace", "revealU"), UniformValue.Float(u)),
                new(("trace", "eraseU"), UniformValue.Float(0.0)),
                new(("trace", "isExit"), UniformValue.Float(0.0)),
                new(("trace", "glintBoost"), UniformValue.Float(enterGlint)),
            ]);
            enterBuilder.Add(new GraphBindingValue(graph, graphParams, enterUniforms, fitTransform));

            double exitGlint = Math.Sin(u * Math.PI);
            var exitUniforms = new GraphUniformValues([
                new(("trace", "revealU"), UniformValue.Float(1.0)),
                new(("trace", "eraseU"), UniformValue.Float(u)),
                new(("trace", "isExit"), UniformValue.Float(1.0)),
                new(("trace", "glintBoost"), UniformValue.Float(exitGlint)),
            ]);
            exitBuilder.Add(new GraphBindingValue(graph, graphParams, exitUniforms, fitTransform));
        }

        GlowValue? nibGlow = glowBlurPx > 0.0
            ? new GlowValue(inkColor, 0.80, glowBlurPx, spreadPx: 1.1)
            : null;

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        RateTrack outlineRate = new([new RateSegment(fullRange, 36.0, 36.0)], [fullRange]);
        RateTrack sweepRate = new([new RateSegment(fullRange, 44.0, 44.0)], [fullRange]);

        ParticleSpec outlineSpec = new()
        {
            LifetimeUs = 360_000L,
            SizePx = Math.Max(1.5, nibSparkSizePx * 0.9),
            Color = inkColor,
            SeedStreamKey = "outlineMotes",
            SpreadPx = 1.5,
            Velocity = new Vector2(0.0, -14.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -12.0),
                Opacity = new ParticleAgeCurve(0.85, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        ParticleSpec sweepSpec = new()
        {
            LifetimeUs = 320_000L,
            SizePx = Math.Max(1.8, nibSparkSizePx * 1.1),
            Color = nibColor,
            SeedStreamKey = "sweepMotes",
            SpreadPx = 1.0,
            Velocity = new Vector2(0.0, -22.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -18.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.1, 0.2, Curves.LinearCurve),
            },
        };

        CursorEmissionPlan outlinePlan = new(OutlineEmitter, outlineRate, outlineSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        CursorEmissionPlan sweepPlan = new(SweepEmitter, sweepRate, sweepSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.DetachAtBirth,
        };

        ParticleSchedule particles = new([outlinePlan, sweepPlan], []);

        return new OutlineCalligraphyRevealData(
            enterDurationUs,
            strokeWidthPx,
            nibSparkSizePx,
            inkColor,
            nibColor,
            nibGlow,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable())
        {
            Particles = particles,
            VisualOutputs =
            [
                new VisualOutputDeclaration(NibSegmentsOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(NibDotsOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, OutlineCalligraphyRevealData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;
            var units = frame.Text.Select().InLoad(bindingId).IndependentOnly().InVisualOrder();

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                double exitU = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                if (exitU >= 1.0)
                {
                    for (int i = 0; i < tokens.Length; i++)
                    {
                        if (tokens[i].BindingId == bindingId)
                            output.MultiplyOpacity(tokens[i].WithRuby, 0.0);
                    }
                    continue;
                }

                double fillAlpha = exitU < 0.45 ? Math.Clamp(1.0 - Curves.EaseOut(exitU / 0.45), 0.0, 1.0) : 0.0;
                double eraseU = Math.Clamp((exitU - 0.10) / 0.90, 0.0, 1.0);
                int exitStep = Math.Clamp((int)Math.Round(eraseU * GraphSteps), 0, GraphSteps);

                for (int uIdx = 0; uIdx < units.Length; uIdx++)
                {
                    output.MultiplyOpacity(units[uIdx].Target, fillAlpha);
                }

                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    output.BindGraph(token.WithRuby, data.ExitTable[exitStep]);
                    if (data.NibGlow is not null && eraseU > 0.02 && eraseU < 0.95)
                    {
                        output.AddGlow(token.WithRuby, TextState.Both, data.NibGlow, Math.Sin(eraseU * Math.PI));
                    }
                }
                continue;
            }

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            long revealUs = pres?.RevealTimeUs ?? load.RevealTimeUs;
            long? firstSingUs = null;
            int lineTokenCount = 0;

            for (int j = 0; j < tokens.Length; j++)
            {
                if (tokens[j].BindingId != bindingId)
                    continue;
                lineTokenCount++;
                if (tokens[j].Performance.TimeRange is { } tr)
                {
                    if (firstSingUs is null || tr.StartUs < firstSingUs.Value)
                        firstSingUs = tr.StartUs;
                }
            }

            long availableWindowUs = firstSingUs is { } fs && fs > revealUs
                ? fs - revealUs
                : data.EnterDurationUs;
            long effectiveEnterUs = Math.Max(140_000L, Math.Min(data.EnterDurationUs, (long)(availableWindowUs * 0.88)));

            int rankInLine = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                double staggerFrac = lineTokenCount > 1 ? 0.35 * (rankInLine / (double)(lineTokenCount - 1)) : 0.0;
                rankInLine++;
                long tokenStartUs = revealUs + (long)(effectiveEnterUs * staggerFrac);
                long tokenDurUs = Math.Max(100_000L, (long)(effectiveEnterUs * 0.65));

                double tokenRevealU = frame.TimeUs <= tokenStartUs
                    ? 0.0
                    : Math.Clamp((frame.TimeUs - tokenStartUs) / (double)tokenDurUs, 0.0, 1.0);

                // During singing dwell, skip BindGraph & glow so original text style is 100% pass-through!
                if (tokenRevealU >= 1.0)
                {
                    for (int uIdx = 0; uIdx < units.Length; uIdx++)
                    {
                        var unit = units[uIdx];
                        if (!BelongsToToken(unit, token.TokenId))
                            continue;
                        var sweep = frame.Sweep.Get(unit.Target);
                        if (sweep.IsAvailable)
                        {
                            _ = sweep.GetInkSpans(unit);
                        }
                    }
                    continue;
                }

                if (tokenRevealU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double maxUnitLenScale = 1.0;
                for (int uIdx = 0; uIdx < units.Length; uIdx++)
                {
                    var unit = units[uIdx];
                    if (!BelongsToToken(unit, token.TokenId))
                        continue;

                    double unitLenFactor = 1.0;
                    if (frame.Shapes.TryGetOutline(unit, out var outline) && outline is not null && outline.TotalLength > 0.0)
                    {
                        unitLenFactor = Math.Clamp(0.84 + outline.TotalLength / 2600.0, 0.84, 1.0);
                    }
                    if (unitLenFactor < maxUnitLenScale)
                        maxUnitLenScale = unitLenFactor;

                    double unitRevealU = Math.Clamp(tokenRevealU / unitLenFactor, 0.0, 1.0);
                    double fillAlpha = unitRevealU < 0.45
                        ? 0.0
                        : Math.Clamp(Curves.EaseOut((unitRevealU - 0.45) / 0.55), 0.0, 1.0);

                    output.MultiplyOpacity(unit.Target, fillAlpha);
                }

                int enterStep = Math.Clamp((int)Math.Round(tokenRevealU * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.EnterTable[enterStep]);

                if (data.NibGlow is not null && tokenRevealU > 0.05)
                {
                    output.AddGlow(token.WithRuby, TextState.Both, data.NibGlow, Math.Sin(tokenRevealU * Math.PI) * 0.85);
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, OutlineCalligraphyRevealData data, VisualOutput output)
    {
        var segs = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();

        // 1. Render real GlyphOutline & SweepInk contour particles spawned during entrance/exit
        var alive = frame.Particles.Alive;
        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(p.Source.BindingId);
            if (pres is not null)
            {
                bool inEnter = p.BirthUs >= pres.RevealTimeUs && p.BirthUs <= pres.RevealTimeUs + data.EnterDurationUs;
                bool inExit = pres.HideTimeUs is { } hUs && p.BirthUs >= hUs;
                if (!inEnter && !inExit)
                    continue;
            }

            double age = p.DeathUs > p.BirthUs
                ? Math.Clamp((frame.TimeUs - p.BirthUs) / (double)(p.DeathUs - p.BirthUs), 0.0, 1.0)
                : 0.0;
            double fade = Math.Sin(age * Math.PI);
            if (fade <= 0.02)
                continue;

            bool isSweep = p.Id.EmitterId == SweepEmitter;
            ColorRgba baseCol = isSweep ? data.NibColor : data.InkColor;
            ColorRgba col = new(baseCol.Red, baseCol.Green, baseCol.Blue, Math.Clamp(fade * baseCol.Alpha, 0.0, 1.0));
            double rad = Math.Max(0.8, p.SizePx * 0.5 * (1.0 - 0.5 * age));

            dots.Add(new Dot(p.Position, rad, col));
            if (isSweep)
            {
                double len = 5.0 + 7.0 * fade;
                ulong seq = p.Id.Origin is ParticleOrigin.Continuous c ? (ulong)c.SequenceStartingAt1 : (ulong)i;
                double ang = frame.Random.GetUnitDouble("nibAng", seq ^ (ulong)p.BirthUs) * Math.PI * 2.0;
                Vector2 dir = new(Math.Cos(ang) * len, Math.Sin(ang) * len - 6.0 * age);
                segs.Add(new Segment(
                    new Point2(p.Position.X - dir.X * 0.4, p.Position.Y - dir.Y * 0.4),
                    new Point2(p.Position.X + dir.X * 0.6, p.Position.Y + dir.Y * 0.6),
                    1.6 * fade,
                    new ColorRgba(data.NibColor.Red, data.NibColor.Green, data.NibColor.Blue, Math.Clamp(fade * 0.8, 0.0, 1.0))));
            }
        }

        // 2. Render luminous pen-nib spark flares during line entrance reveal & exit erase
        if (data.NibSparkSizePx > 0.1)
        {
            var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
            var geoms = frame.FinalGeometry.Tokens;

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
                if (pres is null)
                    continue;

                bool isExiting = pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs;
                double nibPhase = -1.0;

                if (isExiting)
                {
                    long hideTime = pres.HideTimeUs!.Value;
                    double exitU = Math.Clamp((frame.TimeUs - hideTime) / 1_100_000.0, 0.0, 1.0);
                    if (exitU > 0.12 && exitU < 0.96)
                        nibPhase = Math.Clamp((exitU - 0.10) / 0.90, 0.0, 1.0);
                }
                else
                {
                    long revealUs = pres.RevealTimeUs;
                    int rankInLine = 0;
                    int lineCount = 0;
                    long? firstSingUs = null;
                    for (int j = 0; j < tokens.Length; j++)
                    {
                        if (tokens[j].BindingId != token.BindingId)
                            continue;
                        if (j < i)
                            rankInLine++;
                        lineCount++;
                        if (tokens[j].Performance.TimeRange is { } tr)
                        {
                            if (firstSingUs is null || tr.StartUs < firstSingUs.Value)
                                firstSingUs = tr.StartUs;
                        }
                    }

                    long availUs = firstSingUs is { } fs && fs > revealUs ? fs - revealUs : data.EnterDurationUs;
                    long effEnterUs = Math.Max(140_000L, Math.Min(data.EnterDurationUs, (long)(availUs * 0.88)));
                    double staggerFrac = lineCount > 1 ? 0.35 * (rankInLine / (double)(lineCount - 1)) : 0.0;
                    long startUs = revealUs + (long)(effEnterUs * staggerFrac);
                    long durUs = Math.Max(100_000L, (long)(effEnterUs * 0.65));

                    if (frame.TimeUs > startUs && frame.TimeUs < startUs + durUs)
                        nibPhase = Math.Clamp((frame.TimeUs - startUs) / (double)durUs, 0.0, 1.0);
                }

                if (nibPhase < 0.0)
                    continue;

                for (int g = 0; g < geoms.Length; g++)
                {
                    if (geoms[g].WithRuby != token.WithRuby)
                        continue;

                    if (geoms[g].BaseGeometry.InkBounds is not { } ink || ink.Width <= 0.0 || ink.Height <= 0.0)
                        break;

                    Point2 localPt = new(
                        ink.Left + ink.Width * Math.Clamp(nibPhase * 0.9 + 0.05, 0.0, 1.0),
                        ink.Top + ink.Height * (0.25 + 0.5 * Math.Sin(nibPhase * Math.PI * 1.5) * 0.5 + 0.25));
                    Point2 worldPt = geoms[g].BaseGeometry.MapPoint(localPt);

                    double flareAlpha = Math.Clamp(Math.Sin(nibPhase * Math.PI), 0.0, 1.0);
                    ColorRgba coreCol = new(data.NibColor.Red, data.NibColor.Green, data.NibColor.Blue, flareAlpha);
                    ColorRgba armCol = new(data.InkColor.Red, data.InkColor.Green, data.InkColor.Blue, flareAlpha * 0.85);

                    dots.Add(new Dot(worldPt, data.NibSparkSizePx * (0.55 + 0.45 * flareAlpha), coreCol));
                    double arm = data.NibSparkSizePx * 2.4 * flareAlpha;
                    segs.Add(new Segment(new Point2(worldPt.X - arm, worldPt.Y), new Point2(worldPt.X + arm, worldPt.Y), 1.5, armCol));
                    segs.Add(new Segment(new Point2(worldPt.X, worldPt.Y - arm), new Point2(worldPt.X, worldPt.Y + arm), 1.5, armCol));
                    break;
                }
            }
        }

        output.DrawSegments(NibSegmentsOut, segs.Count == 0 ? ImmutableArray<Segment>.Empty : segs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawDots(NibDotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static bool BelongsToToken(TextClusterGeometrySample unit, TokenId tokenId)
    {
        var owners = unit.OwnerTokens;
        for (int i = 0; i < owners.Length; i++)
        {
            if (owners[i] == tokenId)
                return true;
        }
        return false;
    }
}
