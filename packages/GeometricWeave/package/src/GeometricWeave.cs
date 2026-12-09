using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct AudioAccentEvent(long TimeUs, long LifeUs, double Strength, bool IsHeavy);

public sealed record GeometricWeaveData(
    ColorRgba LineColor,
    ColorRgba GlowColor,
    double LineWidthPx,
    double GlowWidthScale,
    double GlowOpacity,
    double CircleScale,
    int RichnessLevel,
    ImmutableArray<AudioAccentEvent> Accents,
    ImmutableDictionary<TokenId, int> TokenOrderMap,
    ImmutableDictionary<LineId, int> LineOrderMap,
    ImmutableDictionary<LineId, TimeRange> LineRangeMap) : PreparedEffect;

public sealed class GeometricWeave : IPureKaraokeEffect<GeometricWeaveData>, IPureVisualEffect<GeometricWeaveData>
{
    private const int ArcSegmentsFullCircle = 84;

    private static readonly OutputId WeaveGlowOutput = new("weave_0_glow");
    private static readonly OutputId WeaveCoreOutput = new("weave_1_core");

    private readonly record struct TrimSpan(double Start, double End, double Alpha);
    private readonly record struct BoxMetrics(double MinX, double MinY, double MaxX, double MaxY, double CharSizePx)
    {
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public Point2 Center => new((MinX + MaxX) * 0.5, (MinY + MaxY) * 0.5);
        public bool IsValid => Width > 1.0 && Height > 1.0;
    }

    public GeometricWeaveData Declare(DeclareContext source)
    {
        ColorRgba lineColor = source.Parameters.GetColor("lineColor");
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");
        double lineWidthPx = Math.Clamp(source.Parameters.GetNumber("lineWidthPx"), 0.5, 8.0);
        double glowWidthScale = Math.Clamp(source.Parameters.GetNumber("glowWidthScale"), 1.2, 10.0);
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);
        double circleScale = Math.Clamp(source.Parameters.GetNumber("circleScale"), 0.4, 2.5);
        double accentThreshold = Math.Clamp(source.Parameters.GetNumber("accentThreshold"), 0.15, 0.9);
        int richnessLevel = (int)Math.Clamp(source.Parameters.GetInteger("maxActiveUnits"), 2L, 6L);

        var tokenOrderBuilder = ImmutableDictionary.CreateBuilder<TokenId, int>();
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            tokenOrderBuilder[tokens[i].Id] = i;
        }

        var lineOrderBuilder = ImmutableDictionary.CreateBuilder<LineId, int>();
        var lineRangeBuilder = ImmutableDictionary.CreateBuilder<LineId, TimeRange>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            lineOrderBuilder[line.Id] = i;
            if (line.TimeRange is { } tr)
            {
                lineRangeBuilder[line.Id] = tr;
            }
        }

        long minSpacingUs = richnessLevel switch
        {
            2 => 720_000L,
            3 => 580_000L,
            4 => 480_000L,
            5 => 390_000L,
            _ => 320_000L,
        };
        ImmutableArray<AudioAccentEvent> accents = DetectAudioAccents(source.Audio, accentThreshold, minSpacingUs);

        return new GeometricWeaveData(
            lineColor,
            glowColor,
            lineWidthPx,
            glowWidthScale,
            glowOpacity,
            circleScale,
            richnessLevel,
            accents,
            tokenOrderBuilder.ToImmutable(),
            lineOrderBuilder.ToImmutable(),
            lineRangeBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(WeaveGlowOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(WeaveCoreOutput, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, GeometricWeaveData data, TextOutput output)
    {
        // Pure behind-text geometric line overlay: text entrance/exit and text glow are intentionally left to host/other effects.
    }

    private static ImmutableArray<AudioAccentEvent> DetectAudioAccents(AudioFeatures audio, double threshold, long minSpacingUs)
    {
        if (audio.Availability != AudioAvailability.Available || audio.DurationUs is not { } durUs || durUs <= 0L)
            return ImmutableArray<AudioAccentEvent>.Empty;

        AudioFeatureRange range = audio.GetRange(new TimeRange(0L, durUs));
        var pts = range.Points;
        if (pts.Length < 3)
            return ImmutableArray<AudioAccentEvent>.Empty;

        var scores = new double[pts.Length];
        for (int i = 0; i < pts.Length; i++)
        {
            var v = pts[i].Values;
            scores[i] = 0.65 * Math.Clamp(v.Pulse, 0.0, 1.0) + 0.35 * Math.Clamp(v.BassLevel, 0.0, 1.0);
        }

        var rawTimes = ImmutableArray.CreateBuilder<long>();
        var rawStrengths = ImmutableArray.CreateBuilder<double>();
        var rawHeavy = ImmutableArray.CreateBuilder<bool>();

        long lastAccentUs = -minSpacingUs;
        double lastAccentScore = 0.0;

        int winLeft = 0;
        int winRight = 0;
        double winSum = 0.0;

        for (int i = 1; i < pts.Length - 1; i++)
        {
            long t = pts[i].TimeUs;
            while (winRight < pts.Length && pts[winRight].TimeUs <= t + 500_000L)
            {
                winSum += scores[winRight];
                winRight++;
            }
            while (winLeft < i && pts[winLeft].TimeUs < t - 500_000L)
            {
                winSum -= scores[winLeft];
                winLeft++;
            }

            int winCount = Math.Max(1, winRight - winLeft);
            double localMean = winSum / winCount;

            double prevScore = scores[i - 1];
            double curScore = scores[i];
            double nextScore = scores[i + 1];

            bool isPeak = curScore >= prevScore && curScore > nextScore;
            bool isBeatWrap = false;
            if (pts[i - 1].Values.BeatPhase is { } prevPh &&
                pts[i].Values.BeatPhase is { } curPh &&
                pts[i].Values.BeatConfidence >= 0.35 &&
                prevPh > 0.72 && curPh < 0.28)
            {
                isBeatWrap = true;
            }

            if (!isPeak && !isBeatWrap)
                continue;

            double dynamicGate = Math.Max(threshold * 0.65, localMean * (0.85 + threshold * 0.60));
            if (curScore < dynamicGate && !(isBeatWrap && curScore >= localMean * 0.90))
                continue;

            double prominence = Math.Max(0.0, curScore - localMean);
            double strength = Math.Clamp(0.40 + prominence * 1.45 + curScore * 0.35, 0.25, 1.0);
            bool isHeavy = isBeatWrap ? (curScore >= localMean * 1.08 || strength >= 0.72) : (strength >= 0.68);

            if (t - lastAccentUs < minSpacingUs)
            {
                if (rawTimes.Count > 0 && t - lastAccentUs < 180_000L && curScore > lastAccentScore * 1.08)
                {
                    int idx = rawTimes.Count - 1;
                    rawTimes[idx] = t;
                    rawStrengths[idx] = strength;
                    rawHeavy[idx] = isHeavy;
                    lastAccentUs = t;
                    lastAccentScore = curScore;
                }
                continue;
            }

            rawTimes.Add(t);
            rawStrengths.Add(strength);
            rawHeavy.Add(isHeavy);
            lastAccentUs = t;
            lastAccentScore = curScore;
        }

        if (rawTimes.Count == 0)
            return ImmutableArray<AudioAccentEvent>.Empty;

        var result = ImmutableArray.CreateBuilder<AudioAccentEvent>(rawTimes.Count);
        for (int i = 0; i < rawTimes.Count; i++)
        {
            long gapToNext = i + 1 < rawTimes.Count ? (rawTimes[i + 1] - rawTimes[i]) : 850_000L;
            long gapFromPrev = i > 0 ? (rawTimes[i] - rawTimes[i - 1]) : gapToNext;
            long localBeatUs = Math.Clamp((gapToNext + gapFromPrev) / 2L, 420_000L, 1_050_000L);
            long lifeUs = Math.Clamp((long)(localBeatUs * (rawHeavy[i] ? 2.25 : 1.85)), 900_000L, 1_750_000L);
            result.Add(new AudioAccentEvent(rawTimes[i], lifeUs, rawStrengths[i], rawHeavy[i]));
        }

        return result.MoveToImmutable();
    }

    public void EvaluateVisuals(in VisualFrame frame, GeometricWeaveData data, VisualOutput output)
    {
        var glowSegments = ImmutableArray.CreateBuilder<Segment>();
        var coreSegments = ImmutableArray.CreateBuilder<Segment>();

        var lines = frame.FinalGeometry.Presentations.LinesInBinding;
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var tokenGeoms = frame.FinalGeometry.Tokens;
        var lineGeoms = frame.FinalGeometry.Lines;

        for (int l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            BoxMetrics box = ComputeLineBox(line.BindingId, line.LineId, tokens, tokenGeoms, lineGeoms);
            if (!box.IsValid)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(line.BindingId);
            long lineStartUs = data.LineRangeMap.ContainsKey(line.LineId)
                ? data.LineRangeMap[line.LineId].StartUs
                : (pres?.RevealTimeUs ?? 0L);
            long lineEndUs = data.LineRangeMap.ContainsKey(line.LineId)
                ? data.LineRangeMap[line.LineId].EndUs
                : (pres?.HideTimeUs ?? (lineStartUs + 3_000_000L));
            long lineDurUs = Math.Max(600_000L, lineEndUs - lineStartUs);

            long elapsedLineUs = frame.TimeUs - lineStartUs;
            if (elapsedLineUs < 0L)
                continue;

            int lineOrder = data.LineOrderMap.ContainsKey(line.LineId) ? data.LineOrderMap[line.LineId] : l;
            ulong lineSeedBase = (ulong)lineOrder * 1009UL + 17UL;

            bool isVertical = box.Height > box.Width * 1.15;
            double majorSpan = Math.Max(box.Width, box.Height);
            double minorSpan = Math.Min(box.Width, box.Height);
            double baseRadius = Math.Max(box.CharSizePx * 1.38, Math.Min(majorSpan * 0.36, minorSpan * 1.50)) * data.CircleScale;

            double playheadP = Math.Clamp(elapsedLineUs / (double)lineDurUs, 0.0, 1.0);
            double lineU = playheadP;

            double sungFrac = Math.Clamp(playheadP + 0.05, 0.08, 1.0);
            double sungMaxX = isVertical ? box.MaxX : box.MinX + box.Width * sungFrac;
            double sungMaxY = isVertical ? box.MinY + box.Height * sungFrac : box.MaxY;

            int macroStyle = (int)(frame.Random.GetUnitDouble("macroStyle", lineSeedBase) * 3.0);
            double axialFracA = 0.25 + 0.22 * frame.Random.GetUnitDouble("macroCtrA", lineSeedBase);
            double axialFracB = 0.56 + 0.24 * frame.Random.GetUnitDouble("macroCtrB", lineSeedBase);

            Point2 circleCenterA = isVertical
                ? new Point2(box.Center.X, box.MinY + box.Height * axialFracA)
                : new Point2(box.MinX + box.Width * axialFracA, box.Center.Y);
            Point2 circleCenterB = isVertical
                ? new Point2(box.Center.X, box.MinY + box.Height * axialFracB)
                : new Point2(box.MinX + box.Width * axialFracB, box.Center.Y);

            EmitPhraseOpeningComposition(
                glowSegments,
                coreSegments,
                frame.Random,
                lineSeedBase,
                macroStyle,
                lineU,
                elapsedLineUs,
                lineDurUs,
                isVertical,
                box,
                circleCenterA,
                circleCenterB,
                baseRadius,
                data);

            if (!data.Accents.IsEmpty)
            {
                int firstIdx = LowerBoundAccent(data.Accents, frame.TimeUs - 1_850_000L);
                for (int a = firstIdx; a < data.Accents.Length; a++)
                {
                    AudioAccentEvent acc = data.Accents[a];
                    if (acc.TimeUs > frame.TimeUs)
                        break;
                    if (acc.TimeUs < lineStartUs || acc.TimeUs > lineEndUs)
                        continue;

                    long ageUs = frame.TimeUs - acc.TimeUs;
                    if (ageUs >= acc.LifeUs)
                        continue;

                    double beatU = Math.Clamp(ageUs / (double)acc.LifeUs, 0.0, 1.0);
                    Point2 anchor = ResolveSungAnchorAt(acc.TimeUs, line.BindingId, tokens, tokenGeoms, circleCenterA);
                    ulong beatSeed = lineSeedBase + (ulong)a * 97UL;

                    EmitDiverseBeatMotif(
                        glowSegments,
                        coreSegments,
                        frame.Random,
                        beatSeed,
                        beatIndex: a,
                        beatU,
                        acc.IsHeavy,
                        acc.Strength,
                        isVertical,
                        box,
                        circleCenterA,
                        circleCenterB,
                        baseRadius,
                        anchor,
                        sungMaxX,
                        sungMaxY,
                        data);
                }
            }
            else
            {
                int step = data.RichnessLevel >= 4 ? 2 : 3;
                int tokenInLine = 0;
                for (int i = 0; i < tokens.Length; i++)
                {
                    var token = tokens[i];
                    if (token.BindingId != line.BindingId || token.Performance.TimeRange is not { } tr)
                        continue;

                    if (tokenInLine % step == 0 && frame.TimeUs >= tr.StartUs)
                    {
                        long beatLifeUs = Math.Clamp((long)(tr.DurationUs * 2.5), 950_000L, 1_550_000L);
                        long ageUs = frame.TimeUs - tr.StartUs;
                        if (ageUs < beatLifeUs)
                        {
                            double beatU = Math.Clamp(ageUs / (double)beatLifeUs, 0.0, 1.0);
                            int gIdx = FindTokenGeometryIndex(tokenGeoms, token.WithRuby);
                            Point2 anchor = gIdx >= 0
                                ? tokenGeoms[gIdx].BaseGeometry.MapPoint(tokenGeoms[gIdx].BaseGeometry.AdvanceBounds.Center)
                                : circleCenterA;

                            int beatSeq = tokenInLine / step;
                            int tokenOrder = data.TokenOrderMap.ContainsKey(token.TokenId) ? data.TokenOrderMap[token.TokenId] : i;
                            EmitDiverseBeatMotif(
                                glowSegments,
                                coreSegments,
                                frame.Random,
                                (ulong)tokenOrder * 313UL + 41UL,
                                beatIndex: beatSeq,
                                beatU,
                                isHeavy: (beatSeq % 2 == 0),
                                strength: 0.78,
                                isVertical,
                                box,
                                circleCenterA,
                                circleCenterB,
                                baseRadius,
                                anchor,
                                sungMaxX,
                                sungMaxY,
                                data);
                        }
                    }
                    tokenInLine++;
                }
            }
        }

        output.DrawSegments(
            WeaveGlowOutput,
            glowSegments.Count == 0 ? ImmutableArray<Segment>.Empty : glowSegments.ToImmutable(),
            OverlayLayer.BehindText);
        output.DrawSegments(
            WeaveCoreOutput,
            coreSegments.Count == 0 ? ImmutableArray<Segment>.Empty : coreSegments.ToImmutable(),
            OverlayLayer.BehindText);
    }

    private static void EmitPhraseOpeningComposition(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        DeterministicRandom random,
        ulong seed,
        int macroStyle,
        double lineU,
        long elapsedLineUs,
        long lineDurUs,
        bool isVertical,
        in BoxMetrics box,
        Point2 centerA,
        Point2 centerB,
        double baseRadius,
        GeometricWeaveData data)
    {
        double railU = Math.Clamp(elapsedLineUs / Math.Min(1_600_000.0, lineDurUs * 0.72), 0.0, 1.0);
        if (railU > 0.0 && railU < 1.0)
        {
            double axisCoord = isVertical ? box.Center.X : box.Center.Y;
            double pad = box.CharSizePx * 0.80;
            double railSpan = Math.Max(Math.Min(box.Width, box.Height) * 1.5, (isVertical ? box.Height : box.Width) * 0.72);
            double spanA = (isVertical ? box.MinY : box.MinX) - pad;
            double spanB = (isVertical ? box.MinY : box.MinX) + railSpan + pad * 0.5;
            bool railFwd = random.GetUnitDouble("railFwd", seed) >= 0.35;
            EmitStraightTrimLine(
                glowSegments,
                coreSegments,
                railU,
                horizontal: !isVertical,
                axisCoord,
                spanA,
                spanB,
                railFwd,
                0.82,
                data);
        }

        if (lineU <= 0.0 || lineU >= 1.0)
            return;

        int card0 = (int)(random.GetUnitDouble("macCard0", seed) * 4.0) & 3;
        int card1 = (int)(random.GetUnitDouble("macCard1", seed) * 4.0) & 3;
        double dir0 = random.GetUnitDouble("macDir0", seed) >= 0.5 ? 1.0 : -1.0;

        if (macroStyle == 0)
        {
            double u0 = Math.Clamp(lineU / 0.84, 0.0, 1.0);
            if (u0 > 0.0 && u0 < 1.0)
            {
                double r0 = baseRadius * (0.96 + 0.16 * random.GetUnitDouble("macR0", seed));
                EmitSmoothArc(glowSegments, coreSegments, u0, centerA, r0, card0 * Math.PI * 0.5, dir0 * Math.PI * 1.45, 0.86, data);
                EmitSmoothArc(glowSegments, coreSegments, u0, centerA, r0 * 0.74, ((card0 + 1) & 3) * Math.PI * 0.5, -dir0 * Math.PI * 1.10, 0.56, data);
            }

            double u1 = Math.Clamp((lineU - 0.16) / 0.84, 0.0, 1.0);
            if (u1 > 0.0 && u1 < 1.0)
            {
                double r1 = baseRadius * (0.88 + 0.20 * random.GetUnitDouble("macR1", seed));
                EmitSmoothArc(glowSegments, coreSegments, u1, centerB, r1, card1 * Math.PI * 0.5, -dir0 * Math.PI * 1.35, 0.78, data);
            }
        }
        else if (macroStyle == 1)
        {
            double rBase = baseRadius * 1.02;
            for (int r = 0; r < 3; r++)
            {
                double ratio = r == 0 ? 0.72 : (r == 1 ? 0.98 : 1.24);
                double delay = 0.08 * r;
                double ringAlpha = r == 1 ? 0.88 : (r == 0 ? 0.64 : 0.54);
                double ur = Math.Clamp((lineU - delay) / (0.88 - delay * 0.35), 0.0, 1.0);
                if (ur <= 0.0 || ur >= 1.0)
                    continue;
                double ang = ((card0 + r) & 3) * (Math.PI * 0.5);
                double swp = (r % 2 == 0 ? dir0 : -dir0) * Math.PI * (1.22 + 0.22 * r);
                EmitSmoothArc(glowSegments, coreSegments, ur, centerA, rBase * ratio, ang, swp, ringAlpha, data);
            }
        }
        else
        {
            double u0 = Math.Clamp(lineU / 0.88, 0.0, 1.0);
            if (u0 > 0.0 && u0 < 1.0)
            {
                EmitSmoothArc(glowSegments, coreSegments, u0, centerA, baseRadius * 1.06, card0 * Math.PI * 0.5, dir0 * Math.PI * 1.50, 0.86, data);
                EmitSmoothArc(glowSegments, coreSegments, u0, centerA, baseRadius * 0.78, ((card0 + 2) & 3) * Math.PI * 0.5, -dir0 * Math.PI * 1.22, 0.62, data);
            }
            double u1 = Math.Clamp((lineU - 0.14) / 0.84, 0.0, 1.0);
            if (u1 > 0.0 && u1 < 1.0)
            {
                EmitSegmentedDashArc(glowSegments, coreSegments, u1, centerA, baseRadius * 1.28, card0 * Math.PI * 0.5 + 0.35, -dir0 * Math.PI * 0.95, dashCount: 4, 0.52, data);
            }
        }
    }

    private static void EmitDiverseBeatMotif(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        DeterministicRandom random,
        ulong seed,
        int beatIndex,
        double beatU,
        bool isHeavy,
        double strength,
        bool isVertical,
        in BoxMetrics box,
        Point2 centerA,
        Point2 centerB,
        double baseRadius,
        Point2 anchor,
        double sungMaxX,
        double sungMaxY,
        GeometricWeaveData data)
    {
        double baseAlpha = 0.68 + 0.28 * strength;
        if (baseAlpha <= 0.01)
            return;

        int lineEffect = (int)(random.GetUnitDouble("beatLineEff", seed) * 5.0);
        double ext = box.CharSizePx * 0.65;

        switch (lineEffect)
        {
            case 0:
            {
                bool horizontal = isVertical ? (random.GetUnitDouble("b0HV", seed) >= 0.35) : (random.GetUnitDouble("b0HV", seed) >= 0.65);
                double halfLen = baseRadius * (0.85 + 0.40 * random.GetUnitDouble("b0Len", seed));
                Point2 c = horizontal
                    ? new Point2(anchor.X, isVertical ? anchor.Y : box.Center.Y + (random.GetUnitDouble("b0Off", seed) >= 0.5 ? -baseRadius * 0.58 : baseRadius * 0.58))
                    : new Point2(anchor.X, box.Center.Y);
                EmitBilateralSplitLine(glowSegments, coreSegments, beatU, horizontal, c, halfLen, baseAlpha * 0.90, data);
                break;
            }
            case 1:
            {
                bool horizontal = !isVertical;
                double offset = baseRadius * (0.55 + 0.25 * random.GetUnitDouble("b1Off", seed));
                double halfSpan = baseRadius * 1.15;
                if (horizontal)
                {
                    double x0 = Math.Max(box.MinX - ext, anchor.X - halfSpan);
                    double x1 = Math.Min(sungMaxX + ext, anchor.X + halfSpan);
                    EmitStraightTrimLine(glowSegments, coreSegments, beatU, true, box.Center.Y - offset, x0, x1, forward: true, baseAlpha * 0.78, data);
                    double u2 = Math.Clamp((beatU - 0.08) / 0.92, 0.0, 1.0);
                    if (u2 > 0.0 && u2 < 1.0)
                        EmitStraightTrimLine(glowSegments, coreSegments, u2, true, box.Center.Y + offset, x0, x1, forward: false, baseAlpha * 0.72, data);
                }
                else
                {
                    double y0 = Math.Max(box.MinY - ext, anchor.Y - halfSpan);
                    double y1 = Math.Min(sungMaxY + ext, anchor.Y + halfSpan);
                    EmitStraightTrimLine(glowSegments, coreSegments, beatU, false, box.Center.X - offset, y0, y1, forward: true, baseAlpha * 0.78, data);
                    double u2 = Math.Clamp((beatU - 0.08) / 0.92, 0.0, 1.0);
                    if (u2 > 0.0 && u2 < 1.0)
                        EmitStraightTrimLine(glowSegments, coreSegments, u2, false, box.Center.X + offset, y0, y1, forward: false, baseAlpha * 0.72, data);
                }
                break;
            }
            case 2:
            {
                int corner = (int)(random.GetUnitDouble("b2Corner", seed) * 4.0) & 3;
                double legX = baseRadius * (0.85 + 0.45 * random.GetUnitDouble("b2Lx", seed));
                double legY = baseRadius * (0.75 + 0.35 * random.GetUnitDouble("b2Ly", seed));
                double sx = (corner == 0 || corner == 3) ? -1.0 : 1.0;
                double sy = (corner == 0 || corner == 1) ? -1.0 : 1.0;
                Point2 cornerPt = new(anchor.X + sx * baseRadius * 0.45, box.Center.Y + sy * baseRadius * 0.62);
                Point2 armA = new(cornerPt.X - sx * legX, cornerPt.Y);
                Point2 armB = new(cornerPt.X, cornerPt.Y - sy * legY);
                EmitCornerBracket(glowSegments, coreSegments, beatU, armA, cornerPt, armB, baseAlpha * 0.85, data);
                break;
            }
            case 3:
            {
                double halfH = baseRadius * 1.15;
                double halfV = baseRadius * 1.10;
                double x0 = Math.Max(box.MinX - ext, anchor.X - halfH);
                double x1 = Math.Min(sungMaxX + ext, anchor.X + halfH);
                double y0 = Math.Min(box.MinY - ext, box.Center.Y - halfV);
                double y1 = Math.Max(box.MaxY + ext, box.Center.Y + halfV);
                bool hFwd = random.GetUnitDouble("b3HFwd", seed) >= 0.5;
                bool vFwd = random.GetUnitDouble("b3VFwd", seed) >= 0.5;
                EmitStraightTrimLine(glowSegments, coreSegments, beatU, true, anchor.Y, x0, x1, hFwd, baseAlpha * 0.84, data);
                double uV = Math.Clamp((beatU - 0.10) / 0.90, 0.0, 1.0);
                if (uV > 0.0 && uV < 1.0)
                    EmitStraightTrimLine(glowSegments, coreSegments, uV, false, anchor.X, y0, y1, vFwd, baseAlpha * 0.82, data);
                break;
            }
            default:
            {
                double rDash = baseRadius * (0.85 + 0.40 * random.GetUnitDouble("b4R", seed));
                int card = (int)(random.GetUnitDouble("b4Card", seed) * 4.0) & 3;
                double dir = random.GetUnitDouble("b4Dir", seed) >= 0.5 ? 1.0 : -1.0;
                Point2 c = (beatIndex % 2 == 0) ? centerA : centerB;
                EmitSegmentedDashArc(glowSegments, coreSegments, beatU, c, rDash, card * Math.PI * 0.5, dir * Math.PI * 1.15, dashCount: 3, baseAlpha * 0.76, data);

                double tanY = c.Y + (dir > 0.0 ? -rDash * 0.70 : rDash * 0.70);
                EmitStraightTrimLine(glowSegments, coreSegments, beatU, true, tanY, c.X - rDash, c.X + rDash, dir > 0.0, baseAlpha * 0.82, data);
                break;
            }
        }

        if (isHeavy)
        {
            double orbU = Math.Clamp((beatU - 0.03) / 0.97, 0.0, 1.0);
            if (orbU > 0.0 && orbU < 1.0)
            {
                int rPick = (int)(random.GetUnitDouble("beatOrbR", seed) * 3.0);
                double orbR = rPick switch
                {
                    0 => box.CharSizePx * (0.76 + 0.18 * random.GetUnitDouble("beatOrbJit", seed)) * data.CircleScale,
                    1 => baseRadius * 0.82,
                    _ => baseRadius * 1.08,
                };
                Point2 orbCenter = rPick == 0
                    ? anchor
                    : new Point2(isVertical ? box.Center.X : anchor.X, isVertical ? anchor.Y : box.Center.Y);

                double startAng = random.GetUnitDouble("beatOrbAng", seed) * Math.PI * 2.0;
                double dir = random.GetUnitDouble("beatOrbDir", seed) >= 0.5 ? 1.0 : -1.0;
                double sweep = dir * Math.PI * (0.95 + 0.60 * random.GetUnitDouble("beatOrbSwp", seed));
                EmitSmoothArc(glowSegments, coreSegments, orbU, orbCenter, orbR, startAng, sweep, baseAlpha * 0.86, data);
                EmitSmoothArc(glowSegments, coreSegments, orbU, orbCenter, orbR * 0.74, startAng + Math.PI * 0.35, -sweep * 0.78, baseAlpha * 0.56, data);
            }
        }
    }

    private static void EmitStraightTrimLine(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        double u,
        bool horizontal,
        double axisCoord,
        double spanStart,
        double spanEnd,
        bool forward,
        double alpha,
        GeometricWeaveData data)
    {
        TrimSpan trim = EvaluateFluidTrim(u);
        double finalAlpha = trim.Alpha * alpha;
        if (finalAlpha <= 0.01)
            return;

        double minS = Math.Min(spanStart, spanEnd);
        double maxS = Math.Max(spanStart, spanEnd);
        Point2 fullA = horizontal ? new Point2(minS, axisCoord) : new Point2(axisCoord, minS);
        Point2 fullB = horizontal ? new Point2(maxS, axisCoord) : new Point2(axisCoord, maxS);
        Point2 s = forward ? fullA : fullB;
        Point2 e = forward ? fullB : fullA;

        EmitDualSegment(
            glowSegments,
            coreSegments,
            LerpPoint(s, e, trim.Start),
            LerpPoint(s, e, trim.End),
            finalAlpha,
            data);
    }

    private static void EmitBilateralSplitLine(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        double u,
        bool horizontal,
        Point2 center,
        double halfLength,
        double alpha,
        GeometricWeaveData data)
    {
        TrimSpan trim = EvaluateFluidTrim(u);
        double finalAlpha = trim.Alpha * alpha;
        if (finalAlpha <= 0.01)
            return;

        if (horizontal)
        {
            Point2 r0 = new(center.X + halfLength * trim.Start, center.Y);
            Point2 r1 = new(center.X + halfLength * trim.End, center.Y);
            Point2 l0 = new(center.X - halfLength * trim.Start, center.Y);
            Point2 l1 = new(center.X - halfLength * trim.End, center.Y);
            EmitDualSegment(glowSegments, coreSegments, r0, r1, finalAlpha, data);
            EmitDualSegment(glowSegments, coreSegments, l0, l1, finalAlpha, data);
        }
        else
        {
            Point2 d0 = new(center.X, center.Y + halfLength * trim.Start);
            Point2 d1 = new(center.X, center.Y + halfLength * trim.End);
            Point2 u0 = new(center.X, center.Y - halfLength * trim.Start);
            Point2 u1 = new(center.X, center.Y - halfLength * trim.End);
            EmitDualSegment(glowSegments, coreSegments, d0, d1, finalAlpha, data);
            EmitDualSegment(glowSegments, coreSegments, u0, u1, finalAlpha, data);
        }
    }

    private static void EmitCornerBracket(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        double u,
        Point2 pStart,
        Point2 pCorner,
        Point2 pEnd,
        double alpha,
        GeometricWeaveData data)
    {
        TrimSpan trim = EvaluateFluidTrim(u);
        double finalAlpha = trim.Alpha * alpha;
        if (finalAlpha <= 0.01)
            return;

        double len1 = Math.Sqrt((pCorner.X - pStart.X) * (pCorner.X - pStart.X) + (pCorner.Y - pStart.Y) * (pCorner.Y - pStart.Y));
        double len2 = Math.Sqrt((pEnd.X - pCorner.X) * (pEnd.X - pCorner.X) + (pEnd.Y - pCorner.Y) * (pEnd.Y - pCorner.Y));
        double total = len1 + len2;
        if (total <= 4.0)
            return;

        double bendT = len1 / total;
        double s1 = Math.Clamp(trim.Start / bendT, 0.0, 1.0);
        double e1 = Math.Clamp(trim.End / bendT, 0.0, 1.0);
        if (e1 > s1)
            EmitDualSegment(glowSegments, coreSegments, LerpPoint(pStart, pCorner, s1), LerpPoint(pStart, pCorner, e1), finalAlpha, data);

        double s2 = Math.Clamp((trim.Start - bendT) / (1.0 - bendT), 0.0, 1.0);
        double e2 = Math.Clamp((trim.End - bendT) / (1.0 - bendT), 0.0, 1.0);
        if (e2 > s2)
            EmitDualSegment(glowSegments, coreSegments, LerpPoint(pCorner, pEnd, s2), LerpPoint(pCorner, pEnd, e2), finalAlpha, data);
    }

    private static void EmitSmoothArc(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        double u,
        Point2 center,
        double radius,
        double startAngle,
        double sweepTotal,
        double alpha,
        GeometricWeaveData data)
    {
        TrimSpan trim = EvaluateFluidTrim(u);
        double finalAlpha = trim.Alpha * alpha;
        if (finalAlpha <= 0.01)
            return;

        double angularDrift = (sweepTotal >= 0.0 ? 1.0 : -1.0) * 0.28 * SmoothStep5(u);
        double a0 = startAngle + angularDrift + sweepTotal * trim.Start;
        double a1 = startAngle + angularDrift + sweepTotal * trim.End;
        EmitDualArc(glowSegments, coreSegments, center, radius, a0, a1, finalAlpha, data);
    }

    private static void EmitSegmentedDashArc(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        double u,
        Point2 center,
        double radius,
        double startAngle,
        double sweepTotal,
        int dashCount,
        double alpha,
        GeometricWeaveData data)
    {
        TrimSpan trim = EvaluateFluidTrim(u);
        double finalAlpha = trim.Alpha * alpha;
        if (finalAlpha <= 0.01 || dashCount <= 0)
            return;

        double drift = (sweepTotal >= 0.0 ? 1.0 : -1.0) * 0.34 * SmoothStep5(u);
        double slotStep = 1.0 / dashCount;
        double duty = 0.56;
        for (int d = 0; d < dashCount; d++)
        {
            double slotA = d * slotStep;
            double slotB = slotA + slotStep * duty;
            double visA = Math.Max(trim.Start, slotA);
            double visB = Math.Min(trim.End, slotB);
            if (visB <= visA + 0.015)
                continue;

            double a0 = startAngle + drift + sweepTotal * visA;
            double a1 = startAngle + drift + sweepTotal * visB;
            EmitDualArc(glowSegments, coreSegments, center, radius, a0, a1, finalAlpha, data);
        }
    }

    private static TrimSpan EvaluateFluidTrim(double u)
    {
        double clamped = Math.Clamp(u, 0.0, 1.0);

        double headT = Math.Clamp(clamped / 0.88, 0.0, 1.0);
        double trimEnd = Math.Sin(headT * (Math.PI * 0.5));

        double tailT = clamped <= 0.08 ? 0.0 : Math.Clamp((clamped - 0.08) / 0.92, 0.0, 1.0);
        double trimStart = SmoothStep5(tailT);

        double fadeIn = SmoothStep5(Math.Clamp(clamped / 0.16, 0.0, 1.0));
        double fadeOut = SmoothStep5(Math.Clamp((1.0 - clamped) / 0.38, 0.0, 1.0));
        double spanFade = SmoothStep5(Math.Clamp((trimEnd - trimStart) / 0.14, 0.0, 1.0));
        double alpha = Math.Clamp(fadeIn * fadeOut * spanFade, 0.0, 1.0);

        return new TrimSpan(trimStart, trimEnd, alpha);
    }

    private static double SmoothStep5(double t)
    {
        double x = Math.Clamp(t, 0.0, 1.0);
        return x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
    }

    private static Point2 ResolveSungAnchorAt(
        long targetUs,
        BindingId bindingId,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> tokenGeoms,
        Point2 fallbackCenter)
    {
        int bestIdx = -1;
        long bestDist = long.MaxValue;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId != bindingId || tokens[i].Performance.TimeRange is not { } tr)
                continue;

            if (tr.Contains(targetUs))
            {
                bestIdx = i;
                break;
            }
            long dist = targetUs < tr.StartUs ? (tr.StartUs - targetUs) : (targetUs - tr.EndUs);
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            int gIdx = FindTokenGeometryIndex(tokenGeoms, tokens[bestIdx].WithRuby);
            if (gIdx >= 0)
                return tokenGeoms[gIdx].BaseGeometry.MapPoint(tokenGeoms[gIdx].BaseGeometry.AdvanceBounds.Center);
        }
        return fallbackCenter;
    }

    private static int LowerBoundAccent(ImmutableArray<AudioAccentEvent> accents, long timeUs)
    {
        int lo = 0;
        int hi = accents.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (accents[mid].TimeUs < timeUs)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static void EmitDualArc(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        Point2 center,
        double radius,
        double angleStart,
        double angleEnd,
        double alpha,
        GeometricWeaveData data)
    {
        double delta = angleEnd - angleStart;
        double absDelta = Math.Abs(delta);
        if (absDelta <= 0.03 || radius <= 1.0)
            return;

        int steps = Math.Clamp((int)Math.Ceiling(absDelta / (Math.PI * 2.0) * ArcSegmentsFullCircle), 6, 96);
        double prevCos = Math.Cos(angleStart);
        double prevSin = Math.Sin(angleStart);

        for (int s = 1; s <= steps; s++)
        {
            double a = angleStart + delta * (s / (double)steps);
            double curCos = Math.Cos(a);
            double curSin = Math.Sin(a);

            Point2 p0 = new(center.X + prevCos * radius, center.Y + prevSin * radius);
            Point2 p1 = new(center.X + curCos * radius, center.Y + curSin * radius);
            EmitDualSegment(glowSegments, coreSegments, p0, p1, alpha, data);

            prevCos = curCos;
            prevSin = curSin;
        }
    }

    private static void EmitDualSegment(
        ImmutableArray<Segment>.Builder glowSegments,
        ImmutableArray<Segment>.Builder coreSegments,
        Point2 p0,
        Point2 p1,
        double alpha,
        GeometricWeaveData data)
    {
        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;
        if (dx * dx + dy * dy <= 2.25)
            return;

        double coreAlpha = Math.Clamp(alpha * data.LineColor.Alpha, 0.0, 1.0);
        if (coreAlpha <= 0.01)
            return;

        if (data.GlowOpacity > 0.01)
        {
            double glowAlpha = Math.Clamp(alpha * data.GlowOpacity * 0.28 * data.GlowColor.Alpha, 0.0, 1.0);
            if (glowAlpha > 0.005)
            {
                double glowWidth = Math.Max(1.0, data.LineWidthPx * data.GlowWidthScale);
                ColorRgba glowCol = new(data.GlowColor.Red, data.GlowColor.Green, data.GlowColor.Blue, glowAlpha);
                glowSegments.Add(new Segment(p0, p1, glowWidth, glowCol));
            }
        }

        ColorRgba coreCol = new(data.LineColor.Red, data.LineColor.Green, data.LineColor.Blue, coreAlpha);
        coreSegments.Add(new Segment(p0, p1, data.LineWidthPx, coreCol));
    }

    private static Point2 LerpPoint(Point2 a, Point2 b, double t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static int FindTokenGeometryIndex(ImmutableArray<TokenGeometrySample> geoms, TokenFamilyTarget target)
    {
        for (int g = 0; g < geoms.Length; g++)
        {
            if (geoms[g].WithRuby == target)
                return g;
        }
        return -1;
    }

    private static BoxMetrics ComputeLineBox(
        BindingId bindingId,
        LineId lineId,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> tokenGeoms,
        ImmutableArray<LineGeometrySample> lineGeoms)
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxCharSize = 0.0;
        bool any = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].BindingId != bindingId)
                continue;

            int g = FindTokenGeometryIndex(tokenGeoms, tokens[i].WithRuby);
            if (g < 0)
                continue;

            var bg = tokenGeoms[g].BaseGeometry;
            Rect2 adv = bg.AdvanceBounds;
            double cSize = Math.Max(adv.Width, adv.Height);
            if (cSize > maxCharSize)
                maxCharSize = cSize;

            Point2 p0 = bg.MapPoint(new Point2(adv.Left, adv.Top));
            Point2 p1 = bg.MapPoint(new Point2(adv.Right, adv.Top));
            Point2 p2 = bg.MapPoint(new Point2(adv.Right, adv.Bottom));
            Point2 p3 = bg.MapPoint(new Point2(adv.Left, adv.Bottom));

            minX = Math.Min(minX, Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)));
            minY = Math.Min(minY, Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)));
            maxX = Math.Max(maxX, Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)));
            maxY = Math.Max(maxY, Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
            any = true;
        }

        if (!any)
        {
            for (int l = 0; l < lineGeoms.Length; l++)
            {
                if (lineGeoms[l].Target.BindingId != bindingId && lineGeoms[l].Target.LineId != lineId)
                    continue;

                var bg = lineGeoms[l].BaseGeometry;
                Rect2 adv = bg.AdvanceBounds;
                Point2 p0 = bg.MapPoint(new Point2(adv.Left, adv.Top));
                Point2 p1 = bg.MapPoint(new Point2(adv.Right, adv.Bottom));
                minX = Math.Min(p0.X, p1.X);
                minY = Math.Min(p0.Y, p1.Y);
                maxX = Math.Max(p0.X, p1.X);
                maxY = Math.Max(p0.Y, p1.Y);
                maxCharSize = Math.Min(maxX - minX, maxY - minY);
                any = true;
                break;
            }
        }

        if (!any)
            return new BoxMetrics(0, 0, 0, 0, 0);

        return new BoxMetrics(minX, minY, maxX, maxY, Math.Max(24.0, maxCharSize));
    }
}
