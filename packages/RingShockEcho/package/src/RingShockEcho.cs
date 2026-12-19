using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record RingShockEchoData(
    double RingRadiusPx,
    double RingThicknessPx,
    int SparkCount,
    double PunchScale,
    long PulseDurationUs,
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor,
    ImmutableDictionary<TokenId, ImmutableArray<GraphBindingValue>> TokenGraphTables) : PreparedEffect;

public sealed class RingShockEcho : IPureKaraokeEffect<RingShockEchoData>, IPureVisualEffect<RingShockEchoData>
{
    private const int GraphSteps = 48;
    private const int OuterRingSegs = 32;
    private const int InnerRingSegs = 24;
    private const int BurstRayCount = 8;

    private static readonly OutputId RingsOut = new("rings");
    private static readonly OutputId SparksOut = new("sparks");

    public RingShockEchoData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double echoScale = Math.Clamp(p.GetNumber("echoScale"), 1.15, 1.75);
        double echoOpacity = Math.Clamp(p.GetNumber("echoOpacity"), 0.15, 1.0);
        double ringRadiusPx = Math.Clamp(p.GetNumber("ringRadiusPx"), 48.0, 160.0);
        double ringThicknessPx = Math.Clamp(p.GetNumber("ringThicknessPx"), 1.0, 6.0);
        int sparkCount = (int)Math.Clamp(p.GetInteger("sparkCount"), 0L, 24L);
        double punchScale = Math.Clamp(p.GetNumber("punchScale"), 1.0, 1.25);
        long pulseDurationUs = Math.Clamp(p.GetDuration("pulseDuration"), 220_000L, 1_000_000L);
        ColorRgba primaryColor = p.GetColor("primaryColor");
        ColorRgba secondaryColor = p.GetColor("secondaryColor");

        double canvasScale = Math.Max(0.45, Math.Min(source.CanvasSize.X, source.CanvasSize.Y) / 720.0);
        double scaledRingRadius = ringRadiusPx * canvasScale;
        double scaledRingThickness = Math.Max(1.0, ringThicknessPx * canvasScale);

        GraphHandle graph = source.Resources.GetGraph("ring-shock-echo-graph");
        var fitTransform = new GraphTransformValues([
            new("fit", new GraphTransformValue(
                Affine2.Identity,
                new Rect2(0.0, 0.0, Math.Max(1.0, source.CanvasSize.X), Math.Max(1.0, source.CanvasSize.Y))))
        ]);

        var tableBuilder = ImmutableDictionary.CreateBuilder<TokenId, ImmutableArray<GraphBindingValue>>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TimeRange is not { } ltr)
                continue;

            long sampleUs = ltr.StartUs + (ltr.EndUs - ltr.StartUs) / 2;
            var lineFilter = new SourceFilter.Lines(ImmutableArray.Create(line.Id));
            BaseSceneGeometry layout = source.Indexes.Layout.GetBaseAt(sampleUs, lineFilter);
            var layoutTokens = layout.Tokens;

            for (int t = 0; t < layoutTokens.Length; t++)
            {
                var g = layoutTokens[t];
                TokenId tokenId = g.WithRuby.TokenId;
                if (tableBuilder.ContainsKey(tokenId))
                    continue;

                Point2 center = g.BaseGeometry.MapPoint(g.BaseGeometry.AdvanceBounds.Center);
                var stepsBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(GraphSteps + 1);
                for (int s = 0; s <= GraphSteps; s++)
                {
                    double prog = s / (double)GraphSteps;
                    var uniforms = new GraphUniformValues([
                        new(("echo", "center"), UniformValue.Float2(center.X, center.Y)),
                        new(("echo", "progress"), UniformValue.Float(prog)),
                        new(("echo", "echoScale"), UniformValue.Float(echoScale)),
                        new(("echo", "echoOpacity"), UniformValue.Float(echoOpacity)),
                        new(("echo", "primaryColor"), UniformValue.Color(primaryColor)),
                        new(("echo", "secondaryColor"), UniformValue.Color(secondaryColor)),
                    ]);
                    stepsBuilder.Add(new GraphBindingValue(graph, ParameterValues.Empty, uniforms, fitTransform));
                }
                tableBuilder[tokenId] = stepsBuilder.MoveToImmutable();
            }
        }

        return new RingShockEchoData(
            scaledRingRadius,
            scaledRingThickness,
            sparkCount,
            punchScale,
            pulseDurationUs,
            primaryColor,
            secondaryColor,
            tableBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RingsOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(SparksOut, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, RingShockEchoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Performance.TimeRange is not { } tr)
                continue;

            long elapsedUs = frame.TimeUs - tr.StartUs;
            if (elapsedUs < 0L || elapsedUs >= data.PulseDurationUs)
                continue;

            double u = Math.Clamp(elapsedUs / (double)data.PulseDurationUs, 0.0, 1.0);

            TokenGeometrySample? geometry = null;
            for (int g = 0; g < geometries.Length; g++)
            {
                if (geometries[g].WithRuby == token.WithRuby)
                {
                    geometry = geometries[g];
                    break;
                }
            }

            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            // 起唱轻微冲击缩放并回弹归位
            if (data.PunchScale > 1.001)
            {
                double attack = Curves.EaseOut(Math.Clamp(u / 0.14, 0.0, 1.0));
                double decay = 1.0 - Curves.EaseOut(Math.Clamp((u - 0.10) / 0.65, 0.0, 1.0));
                double punchEnv = attack * decay;
                if (punchEnv > 0.004)
                {
                    double scale = 1.0 + (data.PunchScale - 1.0) * punchEnv;
                    Point2 pivot = geometry.BaseGeometry.AdvanceBounds.Center;
                    output.AppendTransform(token.WithRuby, Affine2.ScaleAt(scale, pivot));
                }
            }

            // 绑定预建的字心径向放大双重重影图
            if (u > 0.005 && u < 0.995 && data.TokenGraphTables.ContainsKey(token.TokenId))
            {
                int step = Math.Clamp((int)Math.Round(u * GraphSteps), 0, GraphSteps);
                output.BindGraph(token.WithRuby, data.TokenGraphTables[token.TokenId][step]);
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, RingShockEchoData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        var rings = ImmutableArray.CreateBuilder<Segment>();
        var sparks = ImmutableArray.CreateBuilder<Dot>();

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Performance.TimeRange is not { } tr)
                continue;

            long elapsedUs = frame.TimeUs - tr.StartUs;
            if (elapsedUs < 0L || elapsedUs >= data.PulseDurationUs)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            double hideFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
            {
                hideFade = Math.Clamp(1.0 - (frame.TimeUs - hideUs) / 220_000.0, 0.0, 1.0);
                if (hideFade <= 0.01)
                    continue;
            }

            double u = Math.Clamp(elapsedUs / (double)data.PulseDurationUs, 0.0, 1.0);

            Point2 center = new(0.0, 0.0);
            bool foundGeom = false;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    center = geoms[g].BaseGeometry.MapPoint(geoms[g].BaseGeometry.AdvanceBounds.Center);
                    foundGeom = true;
                    break;
                }
            }
            if (!foundGeom)
                continue;

            // 外层主震波圆环
            double outerEase = Curves.EaseOut(u);
            double outerR = 18.0 + (data.RingRadiusPx - 18.0) * outerEase;
            double outerAlpha = Math.Clamp((1.0 - u) * Math.Min(1.0, u / 0.08) * 0.92 * hideFade, 0.0, 1.0);
            if (outerAlpha > 0.01)
            {
                double outerW = Math.Max(1.0, data.RingThicknessPx * (1.15 - 0.65 * outerEase));
                ColorRgba outerCol = data.PrimaryColor.ScaleAlpha(outerAlpha);

                for (int s = 0; s < OuterRingSegs; s++)
                {
                    double a0 = s * (Math.PI * 2.0 / OuterRingSegs);
                    double a1 = (s + 1) * (Math.PI * 2.0 / OuterRingSegs);
                    rings.Add(new Segment(
                        new Point2(center.X + Math.Cos(a0) * outerR, center.Y + Math.Sin(a0) * outerR),
                        new Point2(center.X + Math.Cos(a1) * outerR, center.Y + Math.Sin(a1) * outerR),
                        outerW,
                        outerCol));
                }

                // 8 道放射震波短射线
                double rayAngleShift = (i % 5) * 0.23;
                double rayInner = outerR * 0.88;
                double rayOuter = outerR + (14.0 * (1.0 - 0.6 * u));
                ColorRgba rayCol = data.SecondaryColor.ScaleAlpha(Math.Clamp(outerAlpha * 0.78, 0.0, 1.0));
                for (int rIdx = 0; rIdx < BurstRayCount; rIdx++)
                {
                    double ang = rayAngleShift + rIdx * (Math.PI * 2.0 / BurstRayCount);
                    double cs = Math.Cos(ang);
                    double sn = Math.Sin(ang);
                    rings.Add(new Segment(
                        new Point2(center.X + cs * rayInner, center.Y + sn * rayInner),
                        new Point2(center.X + cs * rayOuter, center.Y + sn * rayOuter),
                        Math.Max(1.0, outerW * 0.72),
                        rayCol));
                }
            }

            // 内层延迟震波副环
            double innerU = Math.Clamp((u - 0.14) / 0.86, 0.0, 1.0);
            if (innerU > 0.005)
            {
                double innerEase = Curves.EaseOut(innerU);
                double innerR = 14.0 + (data.RingRadiusPx * 0.78 - 14.0) * innerEase;
                double innerAlpha = Math.Clamp((1.0 - innerU) * Math.Min(1.0, innerU / 0.12) * 0.76 * hideFade, 0.0, 1.0);
                if (innerAlpha > 0.01)
                {
                    double innerW = Math.Max(1.0, data.RingThicknessPx * 0.68 * (1.0 - 0.45 * innerEase));
                    ColorRgba innerCol = data.SecondaryColor.ScaleAlpha(innerAlpha);

                    for (int s = 0; s < InnerRingSegs; s++)
                    {
                        double a0 = s * (Math.PI * 2.0 / InnerRingSegs);
                        double a1 = (s + 1) * (Math.PI * 2.0 / InnerRingSegs);
                        rings.Add(new Segment(
                            new Point2(center.X + Math.Cos(a0) * innerR, center.Y + Math.Sin(a0) * innerR),
                            new Point2(center.X + Math.Cos(a1) * innerR, center.Y + Math.Sin(a1) * innerR),
                            innerW,
                            innerCol));
                    }
                }
            }

            // 飞散微星火花
            if (data.SparkCount > 0)
            {
                ulong seedBase = (ulong)(i + 1) * 97UL;
                for (int k = 0; k < data.SparkCount; k++)
                {
                    ulong idx = seedBase + (ulong)k * 13UL;
                    double randA = frame.Random.GetUnitDouble("ring-shock-ang", idx);
                    double randS = frame.Random.GetUnitDouble("ring-shock-spd", idx);
                    double randL = frame.Random.GetUnitDouble("ring-shock-life", idx);

                    double life = 0.60 + 0.40 * randL;
                    double spU = u / life;
                    if (spU >= 1.0)
                        continue;

                    double spEase = Curves.EaseOut(spU);
                    double angle = (k * (Math.PI * 2.0 / data.SparkCount)) + (randA - 0.5) * 0.48;
                    double dist = 22.0 + data.RingRadiusPx * (0.68 + 0.44 * randS) * spEase;
                    double dotR = (2.2 + 2.4 * (1.0 - randS)) * (1.0 - 0.55 * spEase);
                    double dotA = Math.Clamp((1.0 - spU * spU) * Math.Min(1.0, spU / 0.10) * 0.95 * hideFade, 0.0, 1.0);
                    if (dotA <= 0.01)
                        continue;

                    bool usePrimary = (k & 1) == 0;
                    ColorRgba srcCol = usePrimary ? data.PrimaryColor : data.SecondaryColor;
                    sparks.Add(new Dot(
                        new Point2(center.X + Math.Cos(angle) * dist, center.Y + Math.Sin(angle) * dist),
                        dotR,
                        srcCol.ScaleAlpha(dotA)));
                }
            }
        }

        output.DrawSegments(RingsOut, rings.Count == 0 ? ImmutableArray<Segment>.Empty : rings.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(SparksOut, sparks.Count == 0 ? ImmutableArray<Dot>.Empty : sparks.ToImmutable(), OverlayLayer.BehindText);
    }
}
