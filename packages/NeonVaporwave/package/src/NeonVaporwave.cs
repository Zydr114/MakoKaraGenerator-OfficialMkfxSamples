using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LineBoundsBox(
    bool Valid,
    double Left,
    double Top,
    double Right,
    double Bottom);

public sealed record NeonVaporwaveData(
    bool DualMode,
    ColorRgba NeonColorA,
    ColorRgba NeonColorB,
    bool ShowSweepBeam,
    bool ShowBrackets,
    long EnterDurationUs,
    long ExitDurationUs,
    double CanvasHeight,
    WipeValue WipeStyle,
    ImmutableArray<GraphBindingValue> GraphTable,
    ImmutableArray<GraphBindingValue> FadeGraphTable) : PreparedEffect;

public sealed class NeonVaporwave : IPureKaraokeEffect<NeonVaporwaveData>, IPureVisualEffect<NeonVaporwaveData>
{
    private const int TopSteps = 60;
    private const int HeightSteps = 16;
    private const int FadeTopSteps = 24;
    private const int FadeHeightSteps = 6;
    private const int OpacitySteps = 16;
    private const double MinLineHeight = 16.0;
    private const double HeightStepPx = 12.0;
    private const double FadeHeightStepPx = 32.0;

    private static readonly OutputId BeamOutput = new("beam");
    private static readonly OutputId BeamFlareOutput = new("beamFlare");
    private static readonly OutputId BracketsOutput = new("brackets");

    public NeonVaporwaveData Declare(DeclareContext source)
    {
        bool dualMode = source.Parameters.GetEnum("neonMode") == "dual";
        ColorRgba neonColorA = source.Parameters.GetColor("neonColorA");
        ColorRgba neonColorB = source.Parameters.GetColor("neonColorB");
        double strokeW = Math.Clamp(source.Parameters.GetNumber("neonStrokeWidthPx"), 1.0, 8.0);
        double glowBlur = Math.Clamp(source.Parameters.GetNumber("neonGlowBlurPx"), 0.0, 36.0);

        double stripeCount = source.Parameters.GetNumber("stripeCount");
        double scanlineStrength = source.Parameters.GetNumber("scanlineStrength");
        double scanlineDensity = source.Parameters.GetNumber("scanlineDensity");
        ColorRgba sungStrokeColor = source.Parameters.GetColor("sungStrokeColor");
        double wipeFeather = Math.Clamp(source.Parameters.GetNumber("wipeFeather"), 0.0, 0.4);

        bool showSweepBeam = source.Parameters.GetBoolean("showSweepBeam");
        bool showBrackets = source.Parameters.GetBoolean("showBrackets");
        long enterDurationUs = Math.Max(0L, source.Parameters.GetDuration("enterDuration"));
        long exitDurationUs = Math.Max(1L, source.Parameters.GetDuration("exitDuration"));

        WipeValue wipeStyle = new WipeValue(
            wipeFeather,
            new WipeHighlightValue(
                new ColorRgba(0.78, 1.0, 1.0, 1.0),
                widthRatio: 0.14,
                opacity: 0.95,
                blend: WipeHighlightBlend.Screen));

        GraphHandle graphHandle = source.Resources.GetGraph("neon-vaporwave-graph");
        ParameterValues graphParams = new ParameterValues([
            new("neonStrokeWidthPx", new ParameterValue.Number(strokeW)),
            new("neonGlowBlurPx", new ParameterValue.Number(glowBlur)),
            new("stripeCount", new ParameterValue.Number(stripeCount)),
            new("scanlineStrength", new ParameterValue.Number(scanlineStrength)),
            new("scanlineDensity", new ParameterValue.Number(scanlineDensity)),
            new("sungStrokeColor", new ParameterValue.Color(sungStrokeColor)),
        ]);

        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        GraphTransformValues fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        UniformValue colorUniformA = UniformValue.Color(neonColorA);
        UniformValue colorUniformB = UniformValue.Color(neonColorB);
        double canvasHeight = Math.Max(120.0, source.CanvasSize.Y);

        UniformValue fullOpacityUniform = UniformValue.Float(1.0);
        int perColor = (TopSteps + 1) * (HeightSteps + 1);
        var builder = ImmutableArray.CreateBuilder<GraphBindingValue>(perColor * 2);
        for (int c = 0; c < 2; c++)
        {
            UniformValue colorUniform = c == 0 ? colorUniformA : colorUniformB;
            for (int ty = 0; ty <= TopSteps; ty++)
            {
                double topY = (ty / (double)TopSteps) * canvasHeight;
                for (int hy = 0; hy <= HeightSteps; hy++)
                {
                    double h = MinLineHeight + hy * HeightStepPx;
                    GraphUniformValues uniforms = new GraphUniformValues([
                        new(("glowSrc", "neonColor"), colorUniform),
                        new(("crisp", "neonColor"), colorUniform),
                        new(("crisp", "lineYRange"), UniformValue.Float2(topY, h)),
                        new(("fade", "opacity"), fullOpacityUniform),
                    ]);
                    builder.Add(new GraphBindingValue(graphHandle, graphParams, uniforms, fitTransform));
                }
            }
        }

        int fadePerColor = (FadeTopSteps + 1) * (FadeHeightSteps + 1) * (OpacitySteps + 1);
        var fadeBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(fadePerColor * 2);
        var opacityUniforms = new UniformValue[OpacitySteps + 1];
        for (int op = 0; op <= OpacitySteps; op++)
            opacityUniforms[op] = UniformValue.Float(op / (double)OpacitySteps);

        for (int c = 0; c < 2; c++)
        {
            UniformValue colorUniform = c == 0 ? colorUniformA : colorUniformB;
            for (int ty = 0; ty <= FadeTopSteps; ty++)
            {
                double topY = (ty / (double)FadeTopSteps) * canvasHeight;
                for (int hy = 0; hy <= FadeHeightSteps; hy++)
                {
                    double h = MinLineHeight + hy * FadeHeightStepPx;
                    UniformValue rangeUniform = UniformValue.Float2(topY, h);
                    for (int op = 0; op <= OpacitySteps; op++)
                    {
                        GraphUniformValues uniforms = new GraphUniformValues([
                            new(("glowSrc", "neonColor"), colorUniform),
                            new(("crisp", "neonColor"), colorUniform),
                            new(("crisp", "lineYRange"), rangeUniform),
                            new(("fade", "opacity"), opacityUniforms[op]),
                        ]);
                        fadeBuilder.Add(new GraphBindingValue(graphHandle, graphParams, uniforms, fitTransform));
                    }
                }
            }
        }

        return new NeonVaporwaveData(
            dualMode,
            neonColorA,
            neonColorB,
            showSweepBeam,
            showBrackets,
            enterDurationUs,
            exitDurationUs,
            canvasHeight,
            wipeStyle,
            builder.MoveToImmutable(),
            fadeBuilder.MoveToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(BeamOutput, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(BeamFlareOutput, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(BracketsOutput, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, NeonVaporwaveData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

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
            int loadOrdinal = pres?.LoadOrdinal ?? 0;
            bool useSecondaryColor = data.DualMode && (loadOrdinal & 1) == 1;

            // 1. 先计算入场/退场透明度，再决定是否绑定图（完全透明时直接跳过图绑定并写零透明度）
            double tokenOpacity = 1.0;
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long exitDur = Math.Min(data.ExitDurationUs, Math.Max(1L, load.ExitDurationUs));
                long exitElapsed = load.HideTimeUs is { } hideUs
                    ? Math.Max(0L, frame.TimeUs - hideUs)
                    : (long)Math.Round(load.ExitProgress * load.ExitDurationUs);
                double exitU = Math.Clamp(exitElapsed / (double)exitDur, 0.0, 1.0);
                if (exitU >= 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double exitEase = Curves.EaseOut(exitU);
                tokenOpacity = Math.Clamp(1.0 - exitEase, 0.0, 1.0);
                if (tokenOpacity <= 0.01)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                output.MultiplyOpacity(token.WithRuby, tokenOpacity);
                TokenGeometrySample? tokenGeom = FindTokenGeometry(geometries, token.WithRuby);
                if (tokenGeom is not null && tokenGeom.BaseGeometry.CanTransformIndependently)
                {
                    double scale = Math.Max(0.05, 1.0 - 0.04 * exitEase);
                    output.AppendTransform(
                        token.WithRuby,
                        Affine2.Translation(0.0, -8.0 * exitEase).Compose(
                            Affine2.ScaleAt(scale, tokenGeom.BaseGeometry.AdvanceBounds.Center)));
                }
            }
            else
            {
                long revealUs = pres?.RevealTimeUs ?? 0L;
                long enterElapsed = frame.TimeUs - revealUs;
                if (enterElapsed < 0L)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (data.EnterDurationUs > 0L && enterElapsed < data.EnterDurationUs)
                {
                    double enterU = Math.Clamp(enterElapsed / (double)data.EnterDurationUs, 0.0, 1.0);
                    tokenOpacity = ComputeNeonPowerOnOpacity(enterU, loadOrdinal);
                    if (tokenOpacity <= 0.01)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }
                    output.MultiplyOpacity(token.WithRuby, tokenOpacity);
                }
            }

            // 2. 写入扫字参数与零分配图绑定（未唱镂空霓虹发光，已唱蒸汽波色带+扫描线）
            output.SetWipe(token.WithRuby, data.WipeStyle);

            LineBoundsBox lineBox = ComputeLineBounds(geometries, token.BindingId);
            double topY = lineBox.Valid ? lineBox.Top : data.CanvasHeight * 0.4;
            double lineH = lineBox.Valid ? Math.Max(MinLineHeight, lineBox.Bottom - lineBox.Top) : 96.0;
            output.BindGraph(token.WithRuby, LookupGraphBinding(data, useSecondaryColor, topY, lineH, tokenOpacity));
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, NeonVaporwaveData data, VisualOutput output)
    {
        var beamSegments = ImmutableArray.CreateBuilder<Segment>();
        var flareDots = ImmutableArray.CreateBuilder<Dot>();
        var bracketSegments = ImmutableArray.CreateBuilder<Segment>();

        var lines = frame.FinalGeometry.Lines;
        var tokens = frame.FinalGeometry.Tokens;

        // 1. 扫字垂直霓虹激光束（跟随最终 Playback 光标）
        if (data.ShowSweepBeam && frame.FinalGeometry.Playback.IsAvailable)
        {
            var cursors = frame.FinalGeometry.Playback.GetCursors(CursorAnchorMode.AdvanceCenter);
            for (int c = 0; c < cursors.Length; c++)
            {
                PlaybackCursor cursor = cursors[c];
                LineBoundsBox span = ComputeLineBounds(tokens, cursor.BindingId);
                double topY;
                double bottomY;
                if (span.Valid)
                {
                    topY = span.Top;
                    bottomY = span.Bottom;
                }
                else
                {
                    topY = cursor.Position.Y - 46.0;
                    bottomY = cursor.Position.Y + 46.0;
                }

                double height = Math.Max(24.0, bottomY - topY);
                double centerY = 0.5 * (topY + bottomY);
                double halfH = 0.5 * height;
                double x = cursor.Position.X;

                // 渐缩分层激光束：外层短宽柔和青光 -> 中层过渡光柱 -> 内核长锐白金丝线，避免平头硬边
                beamSegments.Add(new Segment(
                    new Point2(x, centerY - halfH * 0.72),
                    new Point2(x, centerY + halfH * 0.72),
                    9.5,
                    new ColorRgba(0.26, 0.94, 1.0, 0.14)));
                beamSegments.Add(new Segment(
                    new Point2(x, centerY - halfH * 0.96),
                    new Point2(x, centerY + halfH * 0.96),
                    5.2,
                    new ColorRgba(0.55, 0.98, 1.0, 0.30)));
                beamSegments.Add(new Segment(
                    new Point2(x, centerY - halfH * 1.14),
                    new Point2(x, centerY + halfH * 1.14),
                    2.6,
                    new ColorRgba(0.84, 1.0, 1.0, 0.65)));
                beamSegments.Add(new Segment(
                    new Point2(x, centerY - halfH * 1.28),
                    new Point2(x, centerY + halfH * 1.28),
                    1.2,
                    new ColorRgba(1.0, 0.98, 0.90, 0.95)));

                flareDots.Add(new Dot(cursor.Position, 6.5, new ColorRgba(0.32, 0.96, 1.0, 0.24)));
                flareDots.Add(new Dot(cursor.Position, 2.2, new ColorRgba(1.0, 0.98, 0.92, 0.75)));
            }
        }

        // 2. 行首尾霓虹方括号 [  ]
        if (data.ShowBrackets)
        {
            for (int l = 0; l < lines.Length; l++)
            {
                LineGeometrySample line = lines[l];
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(line.Target.BindingId);
                int loadOrdinal = pres?.LoadOrdinal ?? l;

                double lineAlpha = ComputeLineBracketOpacity(frame.TimeUs, pres, data, loadOrdinal);
                if (lineAlpha <= 0.01)
                    continue;

                LineBoundsBox box = ComputeLineBounds(tokens, line.Target.BindingId);
                if (!box.Valid)
                    box = ComputeGeometryBounds(line.BaseGeometry);
                if (!box.Valid)
                    continue;

                double h = Math.Max(24.0, box.Bottom - box.Top);
                double padX = Math.Max(14.0, h * 0.24);
                double padY = Math.Max(6.0, h * 0.10);
                double arm = Math.Max(10.0, h * 0.18);

                double lx = box.Left - padX;
                double rx = box.Right + padX;
                double ty = box.Top - padY;
                double by = box.Bottom + padY;

                ColorRgba leftColor;
                ColorRgba rightColor;
                if (data.DualMode)
                {
                    bool oddLine = (loadOrdinal & 1) == 0;
                    leftColor = oddLine ? data.NeonColorB : data.NeonColorA;
                    rightColor = oddLine ? data.NeonColorA : data.NeonColorB;
                }
                else
                {
                    leftColor = data.NeonColorA;
                    rightColor = data.NeonColorA;
                }

                AddNeonBracket(bracketSegments, lx, ty, by, arm, isLeft: true, leftColor, lineAlpha);
                AddNeonBracket(bracketSegments, rx, ty, by, arm, isLeft: false, rightColor, lineAlpha);
            }
        }

        output.DrawSegments(
            BeamOutput,
            beamSegments.Count == 0 ? ImmutableArray<Segment>.Empty : beamSegments.ToImmutable(),
            OverlayLayer.AboveText);
        output.DrawDots(
            BeamFlareOutput,
            flareDots.Count == 0 ? ImmutableArray<Dot>.Empty : flareDots.ToImmutable(),
            OverlayLayer.AboveText);
        output.DrawSegments(
            BracketsOutput,
            bracketSegments.Count == 0 ? ImmutableArray<Segment>.Empty : bracketSegments.ToImmutable(),
            OverlayLayer.AboveText);
    }

    private static GraphBindingValue LookupGraphBinding(
        NeonVaporwaveData data,
        bool useSecondaryColor,
        double topY,
        double height,
        double opacity)
    {
        double clampedTop = Math.Clamp(topY, 0.0, data.CanvasHeight);
        if (opacity >= 0.995)
        {
            int perColor = (TopSteps + 1) * (HeightSteps + 1);
            int colorOffset = useSecondaryColor ? perColor : 0;
            int ty = Math.Clamp((int)Math.Round((clampedTop / data.CanvasHeight) * TopSteps), 0, TopSteps);
            int hy = Math.Clamp((int)Math.Round((height - MinLineHeight) / HeightStepPx), 0, HeightSteps);
            return data.GraphTable[colorOffset + ty * (HeightSteps + 1) + hy];
        }

        int opBucket = Math.Clamp((int)Math.Round(opacity * OpacitySteps), 0, OpacitySteps);
        int fadePerColor = (FadeTopSteps + 1) * (FadeHeightSteps + 1) * (OpacitySteps + 1);
        int fadeColorOffset = useSecondaryColor ? fadePerColor : 0;
        int fty = Math.Clamp((int)Math.Round((clampedTop / data.CanvasHeight) * FadeTopSteps), 0, FadeTopSteps);
        int fhy = Math.Clamp((int)Math.Round((height - MinLineHeight) / FadeHeightStepPx), 0, FadeHeightSteps);
        int strideY = (FadeHeightSteps + 1) * (OpacitySteps + 1);
        return data.FadeGraphTable[fadeColorOffset + fty * strideY + fhy * (OpacitySteps + 1) + opBucket];
    }

    private static double ComputeNeonPowerOnOpacity(double u, int loadOrdinal)
    {
        if (u < 0.14)
        {
            return Math.Clamp((u / 0.14) * 0.85, 0.0, 1.0);
        }
        if (u < 0.24)
        {
            return (loadOrdinal & 1) == 0 ? 0.42 : 0.56;
        }
        if (u < 0.36)
        {
            return 0.94;
        }
        if (u < 0.46)
        {
            return (loadOrdinal & 1) == 0 ? 0.68 : 0.60;
        }
        double settle = Math.Clamp((u - 0.46) / 0.24, 0.0, 1.0);
        return Math.Clamp(0.68 + 0.32 * Curves.EaseOut(settle), 0.0, 1.0);
    }

    private static double ComputeLineBracketOpacity(
        long timeUs,
        SourcePresentationLoad? pres,
        NeonVaporwaveData data,
        int loadOrdinal)
    {
        if (pres is null)
            return 0.88;

        if (timeUs < pres.RevealTimeUs)
            return 0.0;

        if (pres.HideTimeUs is { } hideUs && timeUs >= hideUs)
        {
            long exitElapsed = timeUs - hideUs;
            double exitU = Math.Clamp(exitElapsed / (double)data.ExitDurationUs, 0.0, 1.0);
            return Math.Clamp(1.0 - Curves.EaseOut(exitU), 0.0, 1.0) * 0.88;
        }

        long enterElapsed = timeUs - pres.RevealTimeUs;
        if (data.EnterDurationUs > 0L && enterElapsed < data.EnterDurationUs)
        {
            double enterU = Math.Clamp(enterElapsed / (double)data.EnterDurationUs, 0.0, 1.0);
            return ComputeNeonPowerOnOpacity(enterU, loadOrdinal) * 0.88;
        }

        return 0.88;
    }

    private static void AddNeonBracket(
        ImmutableArray<Segment>.Builder builder,
        double x,
        double topY,
        double bottomY,
        double armPx,
        bool isLeft,
        ColorRgba color,
        double alpha)
    {
        double dir = isLeft ? 1.0 : -1.0;
        double armX = x + dir * armPx;

        ColorRgba halo = new(color.Red, color.Green, color.Blue, Math.Clamp(0.24 * alpha, 0.0, 1.0));
        ColorRgba core = new(
            Math.Clamp(color.Red + (1.0 - color.Red) * 0.35, 0.0, 1.0),
            Math.Clamp(color.Green + (1.0 - color.Green) * 0.35, 0.0, 1.0),
            Math.Clamp(color.Blue + (1.0 - color.Blue) * 0.35, 0.0, 1.0),
            Math.Clamp(0.92 * alpha, 0.0, 1.0));

        builder.Add(new Segment(new Point2(x, topY), new Point2(x, bottomY), 6.0, halo));
        builder.Add(new Segment(new Point2(x, topY), new Point2(armX, topY), 6.0, halo));
        builder.Add(new Segment(new Point2(x, bottomY), new Point2(armX, bottomY), 6.0, halo));

        builder.Add(new Segment(new Point2(x, topY), new Point2(x, bottomY), 1.8, core));
        builder.Add(new Segment(new Point2(x, topY), new Point2(armX, topY), 1.8, core));
        builder.Add(new Segment(new Point2(x, bottomY), new Point2(armX, bottomY), 1.8, core));
    }

    private static TokenGeometrySample? FindTokenGeometry(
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

    private static LineBoundsBox ComputeLineBounds(
        ImmutableArray<TokenGeometrySample> geometries,
        BindingId bindingId)
    {
        bool any = false;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        for (int i = 0; i < geometries.Length; i++)
        {
            var g = geometries[i];
            if (g.WithRuby.BindingId != bindingId)
                continue;

            LineBoundsBox b = ComputeGeometryBounds(g.BaseGeometry);
            if (!b.Valid)
                continue;

            if (!any)
            {
                any = true;
                minX = b.Left;
                minY = b.Top;
                maxX = b.Right;
                maxY = b.Bottom;
            }
            else
            {
                if (b.Left < minX) minX = b.Left;
                if (b.Top < minY) minY = b.Top;
                if (b.Right > maxX) maxX = b.Right;
                if (b.Bottom > maxY) maxY = b.Bottom;
            }
        }

        return any ? new LineBoundsBox(true, minX, minY, maxX, maxY) : new LineBoundsBox(false, 0, 0, 0, 0);
    }

    private static LineBoundsBox ComputeGeometryBounds(GeometrySample geom)
    {
        var corners = geom.WorldInkCorners;
        if (corners.Length > 0)
        {
            double minX = corners[0].X;
            double minY = corners[0].Y;
            double maxX = corners[0].X;
            double maxY = corners[0].Y;
            for (int i = 1; i < corners.Length; i++)
            {
                Point2 pt = corners[i];
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
            }
            return new LineBoundsBox(true, minX, minY, maxX, maxY);
        }

        Rect2 ab = geom.AdvanceBounds;
        if (ab.Width <= 0.0 && ab.Height <= 0.0)
            return new LineBoundsBox(false, 0, 0, 0, 0);

        Point2 tl = geom.MapPoint(new Point2(ab.Left, ab.Top));
        Point2 br = geom.MapPoint(new Point2(ab.Right, ab.Bottom));
        return new LineBoundsBox(
            true,
            Math.Min(tl.X, br.X),
            Math.Min(tl.Y, br.Y),
            Math.Max(tl.X, br.X),
            Math.Max(tl.Y, br.Y));
    }
}
