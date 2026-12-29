using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record MintStrokeRecallData(
    long EnterStrokeUs,
    long FillTransitionUs,
    long ExitDurationUs,
    ColorRgba MintColor,
    ColorRgba DeepMintColor,
    MaterialValue UnsungFill,
    MaterialValue SungFill,
    WipeValue Wipe,
    GlowValue? SungGlow,
    ImmutableArray<GraphBindingValue> EnterGraphTable,
    ImmutableArray<GraphBindingValue> ExitGraphTable) : PreparedEffect;

public sealed class MintStrokeRecall
    : IPureKaraokeEffect<MintStrokeRecallData>,
      IPureVisualEffect<MintStrokeRecallData>
{
    private const int GraphSteps = 48;
    private const long StaggerUs = 55_000L;
    private static readonly OutputId NibDotsOut = new("nibDots");
    private static readonly EmitterId OutlineEmitter = new("outlineMotes");
    private static readonly EmitterId SweepEmitter = new("sweepMotes");

    public MintStrokeRecallData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        ColorRgba mintColor = p.GetColor("mintColor");
        ColorRgba deepMintColor = p.GetColor("deepMintColor");
        ColorRgba unsungColor = p.GetColor("unsungColor");
        double outlineWidthPx = Math.Clamp(p.GetNumber("outlineWidthPx"), 1.0, 6.0);
        long enterStrokeUs = (long)Math.Round(Math.Clamp(p.GetNumber("enterStrokeMs"), 180.0, 1400.0) * 1000.0);
        long fillTransitionUs = (long)Math.Round(Math.Clamp(p.GetNumber("fillTransitionMs"), 120.0, 900.0) * 1000.0);
        long exitDurationUs = (long)Math.Round(Math.Clamp(p.GetNumber("exitDurationMs"), 300.0, 1100.0) * 1000.0);

        double canvasW = Math.Max(1.0, source.CanvasSize.X);
        double canvasH = Math.Max(1.0, source.CanvasSize.Y);

        MaterialValue unsungFill = MaterialValue.Solid(unsungColor);
        MaterialValue sungFill = MaterialValue.Gradient(new GradientValue(
            [
                new GradientStop(0.0, mintColor),
                new GradientStop(1.0, deepMintColor)
            ],
            angleDegrees: 105.0,
            coordinateSpace: GradientCoordinateSpace.Line,
            colorSpace: GradientColorSpace.Oklch));

        WipeValue wipe = new(
            featherRatio: 0.14,
            highlight: new WipeHighlightValue(
                ColorRgba.Lerp(mintColor, ColorRgba.White, 0.58),
                widthRatio: 0.22,
                opacity: 0.72,
                blend: WipeHighlightBlend.Screen));

        GlowValue sungGlow = new(mintColor, opacity: 0.26, blurRadiusPx: 6.0);

        GraphHandle graph = source.Resources.GetGraph("mint-stroke-graph");
        var graphParams = new ParameterValues([
            new("outlineWidthPx", new ParameterValue.Number(outlineWidthPx)),
            new("mintColor", new ParameterValue.Color(mintColor)),
            new("deepMintColor", new ParameterValue.Color(deepMintColor)),
        ]);

        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(Affine2.Identity, new Rect2(0.0, 0.0, canvasW, canvasH)))
        ]);

        var enterBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
        var exitBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);

        double totalEnterSec = Math.Max(1.0, (double)(enterStrokeUs + fillTransitionUs));
        double strokeEnd = Math.Clamp((enterStrokeUs + fillTransitionUs * 0.25) / totalEnterSec, 0.35, 0.88);
        double fillStart = Math.Clamp(enterStrokeUs * 0.78 / totalEnterSec, 0.20, 0.75);

        for (int s = 0; s <= GraphSteps; s++)
        {
            double u = s / (double)GraphSteps;

            // Entrance: hollow mint stroke draw -> white fill reveal
            double enterStrokeP = Ease.OutCubic(Math.Clamp(u / strokeEnd, 0.0, 1.0));
            double enterFillP = Ease.OutCubic(Math.Clamp((u - fillStart) / Math.Max(0.12, 1.0 - fillStart), 0.0, 1.0));
            var enterUniforms = new GraphUniformValues([
                new(("recall", "isExit"), UniformValue.Float(0.0)),
                new(("recall", "strokeP"), UniformValue.Float(enterStrokeP)),
                new(("recall", "fillP"), UniformValue.Float(enterFillP)),
            ]);
            enterBuilder.Add(new GraphBindingValue(graph, graphParams, enterUniforms, fitTransform));

            // Exit: 0..0.34 fade interior fill leaving hollow mint outline -> 0.26..1.0 reverse outline erase
            double exitFillP = 1.0 - Ease.OutCubic(Math.Clamp(u / 0.34, 0.0, 1.0));
            double exitStrokeP = 1.0 - Ease.InQuad(Math.Clamp((u - 0.26) / 0.74, 0.0, 1.0));
            var exitUniforms = new GraphUniformValues([
                new(("recall", "isExit"), UniformValue.Float(1.0)),
                new(("recall", "strokeP"), UniformValue.Float(exitStrokeP)),
                new(("recall", "fillP"), UniformValue.Float(exitFillP)),
            ]);
            exitBuilder.Add(new GraphBindingValue(graph, graphParams, exitUniforms, fitTransform));
        }

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        RateTrack outlineRate = new([new RateSegment(fullRange, 28.0, 28.0)], [fullRange]);
        RateTrack sweepRate = new([new RateSegment(fullRange, 36.0, 36.0)], [fullRange]);

        ParticleSpec outlineSpec = new()
        {
            LifetimeUs = 340_000L,
            SizePx = 3.2,
            Color = mintColor,
            SeedStreamKey = "mintOutlineMotes",
            SpreadPx = 1.4,
            Velocity = new Vector2(0.0, -12.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -8.0),
                Opacity = new ParticleAgeCurve(0.82, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.2, Curves.LinearCurve),
            },
        };

        ParticleSpec sweepSpec = new()
        {
            LifetimeUs = 340_000L,
            SizePx = 3.6,
            Color = ColorRgba.Lerp(mintColor, ColorRgba.White, 0.45),
            SeedStreamKey = "mintSweepMotes",
            SpreadPx = 1.2,
            Velocity = new Vector2(0.0, -18.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -12.0),
                Opacity = new ParticleAgeCurve(0.90, 0.0, Curves.EaseOutCurve),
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

        return new MintStrokeRecallData(
            enterStrokeUs,
            fillTransitionUs,
            exitDurationUs,
            mintColor,
            deepMintColor,
            unsungFill,
            sungFill,
            wipe,
            sungGlow,
            enterBuilder.MoveToImmutable(),
            exitBuilder.MoveToImmutable())
        {
            Particles = new ParticleSchedule([outlinePlan, sweepPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(NibDotsOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, MintStrokeRecallData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;
            var units = frame.Text.Select().InLoad(bindingId).IndependentOnly().InVisualOrder();

            int lineTokenCount = CountLineTokens(tokens, bindingId);
            if (lineTokenCount == 0)
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                long hideUs = load.HideTimeUs ?? frame.Indexes.Presentations.Get(bindingId)?.HideTimeUs ?? frame.TimeUs;
                long maxExitUs = load.ExitDurationUs > 0L ? Math.Min(load.ExitDurationUs, data.ExitDurationUs) : data.ExitDurationUs;
                maxExitUs = Math.Max(220_000L, maxExitUs);

                long charExitUs = Math.Max(160_000L, (long)Math.Round(maxExitUs * 0.68));
                long staggerUs = Math.Min(StaggerUs, maxExitUs / Math.Max(1, lineTokenCount + 1));
                var ranks = Stagger.Reverse(lineTokenCount);
                var windows = new Window(hideUs, maxExitUs).Fit(ranks, charExitUs, staggerUs);

                int rankIdx = 0;
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != bindingId)
                        continue;

                    ApplyMintTheme(token, data, output);
                    double lenScale = MeasureTokenOutlineScale(in frame, units, token.TokenId);
                    double rawU = windows[rankIdx].Normalize(frame.TimeUs);
                    rankIdx++;

                    if (rawU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }

                    double u = Math.Clamp(rawU / lenScale, 0.0, 1.0);
                    if (u >= 0.999)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }

                    if (u > 0.001)
                    {
                        int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                        output.BindGraph(token.WithRuby, data.ExitGraphTable[step]);
                    }
                }
                continue;
            }

            // Entrance + clean singing state
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
            long revealUs = pres?.RevealTimeUs ?? load.RevealTimeUs;
            long? lineHideUs = load.HideTimeUs ?? pres?.HideTimeUs;
            long totalEnterUs = data.EnterStrokeUs + data.FillTransitionUs;
            long availEnterUs = lineHideUs is { } hUs && hUs > revealUs
                ? Math.Max(180_000L, (long)((hUs - revealUs) * 0.68))
                : totalEnterUs + lineTokenCount * StaggerUs;

            var enterRanks = Stagger.Forward(lineTokenCount);
            var enterWindows = new Window(revealUs, availEnterUs).Fit(enterRanks, totalEnterUs, StaggerUs);

            int enterIdx = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                ApplyMintTheme(token, data, output);

                // Query SweepInk span awareness on real glyph outline units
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

                double lenScale = MeasureTokenOutlineScale(in frame, units, token.TokenId);
                double rawU = enterWindows[enterIdx].Normalize(frame.TimeUs);
                enterIdx++;

                if (rawU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (rawU >= 1.0)
                {
                    // Singing dwell: skip BindGraph for crisp native white -> mint wipe!
                    continue;
                }

                double u = Math.Clamp(rawU / lenScale, 0.0, 1.0);
                if (u >= 0.999)
                {
                    continue;
                }

                int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.EnterGraphTable[step]);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, MintStrokeRecallData data, VisualOutput output)
    {
        var dots = ImmutableArray.CreateBuilder<Dot>();
        var alive = frame.Particles.Alive;

        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;

            double age = p.DeathUs > p.BirthUs
                ? Math.Clamp((frame.TimeUs - p.BirthUs) / (double)(p.DeathUs - p.BirthUs), 0.0, 1.0)
                : 0.0;
            double fade = Math.Sin(age * Math.PI);
            if (fade <= 0.02)
                continue;

            bool isSweep = p.Id.EmitterId == SweepEmitter;
            ColorRgba baseCol = isSweep ? ColorRgba.Lerp(data.MintColor, ColorRgba.White, 0.5) : data.MintColor;
            ColorRgba col = new(baseCol.Red, baseCol.Green, baseCol.Blue, Math.Clamp(fade * 0.85, 0.0, 1.0));
            double rad = Math.Max(0.8, p.SizePx * 0.48 * (1.0 - 0.5 * age));
            dots.Add(new Dot(p.Position, rad, col));
        }

        output.DrawDots(NibDotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static void ApplyMintTheme(FrameToken token, MintStrokeRecallData data, TextOutput output)
    {
        output.SetFill(token.WithRuby, TextState.Unsung, data.UnsungFill);
        output.SetFill(token.WithRuby, TextState.Sung, data.SungFill);
        output.SetWipe(token.WithRuby, data.Wipe);
        if (data.SungGlow is not null)
        {
            output.SetGlow(token.WithRuby, TextState.Sung, data.SungGlow);
        }
    }

    private static double MeasureTokenOutlineScale(
        in TextFrame frame,
        ImmutableArray<TextClusterGeometrySample> units,
        TokenId tokenId)
    {
        double totalLen = 0.0;
        for (int u = 0; u < units.Length; u++)
        {
            var unit = units[u];
            if (!BelongsToToken(unit, tokenId))
                continue;
            if (frame.Shapes.TryGetOutline(unit, out var outline) && outline is not null && outline.TotalLength > 0.0)
            {
                totalLen += outline.TotalLength;
            }
        }
        return totalLen > 0.0 ? Math.Clamp(0.84 + totalLen / 2800.0, 0.84, 1.0) : 1.0;
    }

    private static int CountLineTokens(ImmutableArray<FrameToken> tokens, BindingId bindingId)
    {
        int count = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId == bindingId)
                count++;
        }
        return count;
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
