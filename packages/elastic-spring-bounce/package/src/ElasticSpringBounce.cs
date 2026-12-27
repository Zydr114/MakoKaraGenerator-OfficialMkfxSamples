using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct RubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public sealed record ElasticSpringBounceData(
    double SpringAmplitude,
    double BounceLiftPx,
    double OmegaRadPerSec,
    double DampingRatio,
    long RubyDelayUs,
    ImmutableDictionary<RubyId, ImmutableArray<RubySegmentSpan>> RubySegments,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ElasticSpringBounce : IPureKaraokeEffect<ElasticSpringBounceData>
{
    private const int GlowSteps = 48;
    private const long EnterCharUs = 320_000;
    private const long EnterStaggerUs = 55_000;
    private const long EnterMaxWindowUs = 700_000;
    private const long ExitCharUs = 420_000;
    private const long ExitStaggerUs = 45_000;

    public ElasticSpringBounceData Declare(DeclareContext source)
    {
        double springAmplitude = source.Parameters.GetNumber("springAmplitude");
        double bounceLiftPx = source.Parameters.GetNumber("bounceLiftPx");
        double freqHz = source.Parameters.GetNumber("naturalFreqHz");
        double dampingRatio = source.Parameters.GetNumber("dampingRatio");
        double rubyDelayMs = source.Parameters.GetNumber("rubyDelayMs");
        double glowBlurPx = source.Parameters.GetNumber("glowBlurPx");
        double glowOpacity = source.Parameters.GetNumber("glowOpacity");
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");

        var rubyBuilder = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<RubySegmentSpan>>();
        var rubies = source.Content.Ruby;
        for (int i = 0; i < rubies.Length; i++)
        {
            var ruby = rubies[i];
            var segs = ruby.Segments;
            var spanBuilder = ImmutableArray.CreateBuilder<RubySegmentSpan>(segs.Length);
            int offset = 0;
            for (int s = 0; s < segs.Length; s++)
            {
                var seg = segs[s];
                int len = seg.Text.Length;
                spanBuilder.Add(new RubySegmentSpan(offset, offset + len, seg.TimeRange));
                offset += len;
            }
            rubyBuilder[ruby.Id] = spanBuilder.MoveToImmutable();
        }

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && glowOpacity > 0.0)
        {
            var gBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                double op = Math.Clamp(glowOpacity * t, 0.0, 1.0);
                gBuilder.Add(new GlowValue(glowColor, op, glowBlurPx, spreadPx: 1.6 * t));
            }
            glowTable = gBuilder.MoveToImmutable();
        }

        return new ElasticSpringBounceData(
            springAmplitude,
            bounceLiftPx,
            2.0 * Math.PI * freqHz,
            dampingRatio,
            (long)Math.Round(rubyDelayMs * 1000.0),
            rubyBuilder.ToImmutable(),
            glowTable);
    }

    public void Evaluate(in TextFrame frame, ElasticSpringBounceData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var bindingId = load.Line.BindingId;

            int lineTokenCount = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].BindingId == bindingId)
                    lineTokenCount++;
            }
            if (lineTokenCount == 0)
                continue;

            bool isExit = load.Phase == TextLinePhase.ExitReplica;
            var rubyClusters = frame.Text.Select()
                .InLoad(bindingId)
                .RubyOnly()
                .IndependentOnly()
                .InVisualOrder();

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                    continue;

                int rank = ComputeVisualRank(tokens, geometries, i, bindingId);
                Rect2 baseAdvance = geom.BaseGeometry.AdvanceBounds;
                Point2 baseCenter = baseAdvance.Center;
                double baselineY = geom.BaseGeometry.Baseline.Y;
                Point2 squashPivot = new Point2(baseCenter.X, Math.Max(baseCenter.Y, baselineY));

                if (isExit)
                {
                    long hideTimeUs = load.HideTimeUs ?? frame.TimeUs;
                    long exitDurUs = Math.Max(1L, load.ExitDurationUs);
                    double exitU = ComputeStaggeredProgress(
                        frame.TimeUs, hideTimeUs, exitDurUs, rank, lineTokenCount, ExitCharUs, ExitStaggerUs);

                    if (exitU >= 1.0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }
                    if (exitU > 0.0)
                    {
                        double fadeOut = Math.Clamp(1.0 - Ease.OutCubic(exitU), 0.0, 1.0);
                        output.MultiplyOpacity(token.WithRuby, fadeOut);
                        double dropCurve = Ease.InQuad(exitU);
                        double dropY = 38.0 * dropCurve;
                        double dropSy = Math.Clamp(1.0 - 0.14 * Math.Sin(exitU * Math.PI), 0.5, 1.5);
                        double dropSx = 1.0 / dropSy;
                        output.AppendTransform(
                            token.WithRuby,
                            Affine2.Translation(0.0, dropY).Compose(ScaleAtXY(dropSx, dropSy, squashPivot)));
                    }
                    continue;
                }

                // Staggered crisp elastic entrance
                long lineRevealUs = load.RevealTimeUs;
                long availEnterUs = EnterMaxWindowUs;
                if (load.HideTimeUs is { } hideUs && hideUs > lineRevealUs)
                    availEnterUs = Math.Min(EnterMaxWindowUs, Math.Max(200_000L, hideUs - lineRevealUs));

                double enterU = ComputeStaggeredProgress(
                    frame.TimeUs, lineRevealUs, availEnterUs, rank, lineTokenCount, EnterCharUs, EnterStaggerUs);

                if (enterU <= 0.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }
                if (enterU < 1.0)
                {
                    double op = Math.Clamp(Ease.OutCubic(enterU), 0.0, 1.0);
                    output.MultiplyOpacity(token.WithRuby, op);
                    double pop = Ease.OutBack(enterU);
                    double enterScale = Math.Max(0.05, 0.65 + 0.35 * pop);
                    double enterOffsetY = (1.0 - pop) * 24.0;
                    output.AppendTransform(
                        token.WithRuby,
                        Affine2.Translation(0.0, enterOffsetY).Compose(Affine2.ScaleAt(enterScale, squashPivot)));
                }

                // Base token underdamped harmonic oscillator triggered at singing onset
                TimeRange? tokenRange = token.Performance.TimeRange;
                if (tokenRange is { } range && frame.TimeUs >= range.StartUs)
                {
                    double tSec = (frame.TimeUs - range.StartUs) / 1_000_000.0;
                    double decay = Math.Exp(-data.DampingRatio * tSec);
                    if (decay > 1e-4)
                    {
                        double attack = Ease.OutCubic(Math.Clamp(tSec / 0.018, 0.0, 1.0));
                        double osc = attack * decay * Math.Cos(data.OmegaRadPerSec * tSec);

                        // Volume-preserving squash & stretch (sx * sy == 1)
                        double sy = Math.Clamp(1.0 - data.SpringAmplitude * osc, 0.55, 1.75);
                        double sx = Math.Clamp(1.0 / sy, 0.05, 4.0);

                        // Upward bounce on rebound halves (when osc < 0 or positive half-sine hop)
                        double hopFactor = Math.Max(0.0, -osc) + 0.45 * decay * Math.Abs(Math.Sin(data.OmegaRadPerSec * 0.5 * tSec));
                        double liftY = data.BounceLiftPx * Math.Min(1.25, hopFactor) * attack;

                        Affine2 baseXf = Affine2.Translation(0.0, -liftY)
                            .Compose(ScaleAtXY(sx, sy, squashPivot));
                        output.AppendTransform(token.BaseOnly, baseXf);

                        if (!data.GlowTable.IsEmpty)
                        {
                            double glowWeight = Math.Clamp(decay * (0.45 + 0.55 * Math.Abs(osc)), 0.0, 1.0);
                            int bucket = Math.Clamp((int)Math.Round(glowWeight * GlowSteps), 1, GlowSteps);
                            output.SetGlow(token.WithRuby, TextState.Sung, data.GlowTable[bucket]);
                        }
                    }
                }

                // Independent Ruby clusters with delayed secondary spring resonance
                ApplyRubySprings(frame.TimeUs, token, rubyClusters, data, output);
            }
        }
    }

    private static void ApplyRubySprings(
        long timeUs,
        FrameToken token,
        ImmutableArray<TextClusterGeometrySample> rubyClusters,
        ElasticSpringBounceData data,
        TextOutput output)
    {
        if (rubyClusters.IsEmpty)
            return;

        for (int c = 0; c < rubyClusters.Length; c++)
        {
            var cluster = rubyClusters[c];
            if (cluster.Target.TokenId != token.TokenId ||
                cluster.OwnerTokens.Length != 1 ||
                cluster.Target.RubyId is not { } rubyId ||
                !cluster.Geometry.CanTransformIndependently)
            {
                continue;
            }

            TimeRange? triggerRange = ResolveRubyClusterTimeRange(cluster, rubyId, rubyClusters, token.Performance.TimeRange, data);
            if (triggerRange is not { } range)
                continue;

            long onsetUs = range.StartUs + data.RubyDelayUs;
            if (timeUs < onsetUs)
                continue;

            double tSec = (timeUs - onsetUs) / 1_000_000.0;
            double secDamp = data.DampingRatio * 0.85;
            double secOmega = data.OmegaRadPerSec * 1.35;
            double decay = Math.Exp(-secDamp * tSec);
            if (decay <= 1e-4)
                continue;

            double attack = Ease.OutCubic(Math.Clamp(tSec / 0.015, 0.0, 1.0));
            double osc = attack * decay * Math.Cos(secOmega * tSec);

            double sy = Math.Clamp(1.0 - data.SpringAmplitude * 0.82 * osc, 0.62, 1.62);
            double sx = Math.Clamp(1.0 / sy, 0.05, 4.0);
            double hopY = data.BounceLiftPx * 0.72 * attack * decay * Math.Abs(Math.Sin(secOmega * 0.5 * tSec));

            Point2 rubyCenter = cluster.Geometry.AdvanceBounds.Center;
            Point2 rubyPivot = new Point2(rubyCenter.X, cluster.Geometry.AdvanceBounds.Bottom);

            Affine2 rubyXf = Affine2.Translation(0.0, -hopY)
                .Compose(ScaleAtXY(sx, sy, rubyPivot));
            output.AppendTransform(cluster.Target, rubyXf);
        }
    }

    private static TimeRange? ResolveRubyClusterTimeRange(
        TextClusterGeometrySample targetCluster,
        RubyId rubyId,
        ImmutableArray<TextClusterGeometrySample> allRubyClusters,
        TimeRange? fallbackTokenRange,
        ElasticSpringBounceData data)
    {
        if (data.RubySegments.ContainsKey(rubyId))
        {
            var spans = data.RubySegments[rubyId];
            for (int s = 0; s < spans.Length; s++)
            {
                var span = spans[s];
                if (targetCluster.Utf16Start >= span.Utf16Start && targetCluster.Utf16Start < span.Utf16End)
                {
                    if (span.TimeRange is { } segRange)
                    {
                        return SliceClusterRangeInSegment(
                            targetCluster, rubyId, span.Utf16Start, span.Utf16End, allRubyClusters, segRange);
                    }
                    break;
                }
            }
        }

        if (fallbackTokenRange is { } tokRange)
        {
            return SliceClusterRangeInSegment(
                targetCluster, rubyId, int.MinValue, int.MaxValue, allRubyClusters, tokRange);
        }

        return null;
    }

    private static TimeRange SliceClusterRangeInSegment(
        TextClusterGeometrySample targetCluster,
        RubyId rubyId,
        int segStart,
        int segEnd,
        ImmutableArray<TextClusterGeometrySample> allRubyClusters,
        TimeRange parentRange)
    {
        double totalWidth = 0.0;
        double beforeWidth = 0.0;
        double selfWidth = Math.Max(0.0, targetCluster.Geometry.AdvanceBounds.Width);
        int matchCount = 0;
        int selfOrder = 0;
        bool seenSelf = false;

        for (int i = 0; i < allRubyClusters.Length; i++)
        {
            var c = allRubyClusters[i];
            if (c.Target.RubyId != rubyId)
                continue;
            if (c.Utf16Start < segStart || c.Utf16Start >= segEnd)
                continue;

            double w = Math.Max(0.0, c.Geometry.AdvanceBounds.Width);
            if (c.Target == targetCluster.Target)
            {
                seenSelf = true;
                selfOrder = matchCount;
            }
            else if (!seenSelf)
            {
                beforeWidth += w;
            }
            totalWidth += w;
            matchCount++;
        }

        if (matchCount <= 1 || !parentRange.IsValid)
            return parentRange;

        double startRatio;
        double endRatio;
        if (totalWidth > 1e-4)
        {
            startRatio = beforeWidth / totalWidth;
            endRatio = (beforeWidth + selfWidth) / totalWidth;
        }
        else
        {
            startRatio = selfOrder / (double)matchCount;
            endRatio = (selfOrder + 1) / (double)matchCount;
        }

        long dur = parentRange.DurationUs;
        long startUs = parentRange.StartUs + (long)Math.Round(dur * startRatio);
        long endUs = parentRange.StartUs + (long)Math.Round(dur * endRatio);
        if (endUs <= startUs)
            endUs = startUs + 1L;
        return new TimeRange(startUs, endUs);
    }

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }

    private static int ComputeVisualRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int targetIndex,
        BindingId bindingId)
    {
        var targetGeom = FindTokenGeometry(geometries, tokens[targetIndex].WithRuby);
        double targetX = targetGeom is not null ? targetGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
        int rank = 0;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == targetIndex || tokens[j].BindingId != bindingId)
                continue;
            var otherGeom = FindTokenGeometry(geometries, tokens[j].WithRuby);
            double otherX = otherGeom is not null ? otherGeom.BaseGeometry.AdvanceBounds.Center.X : 0.0;
            if (otherX < targetX - 1e-3 || (Math.Abs(otherX - targetX) <= 1e-3 && j < targetIndex))
                rank++;
        }
        return rank;
    }

    private static double ComputeStaggeredProgress(
        long timeUs,
        long startUs,
        long windowUs,
        int rank,
        int count,
        long nominalCharUs,
        long nominalStaggerUs)
    {
        long totalNeeded = (long)Math.Max(0, count - 1) * nominalStaggerUs + nominalCharUs;
        double scale = (windowUs > 0 && totalNeeded > windowUs) ? windowUs / (double)totalNeeded : 1.0;
        long effCharUs = Math.Max(1L, (long)Math.Round(nominalCharUs * scale));
        long effStaggerUs = (long)Math.Round(nominalStaggerUs * scale);
        long itemStart = startUs + rank * effStaggerUs;
        return Animation.Progress(timeUs, itemStart, itemStart + effCharUs);
    }

    private static Affine2 ScaleAtXY(double sx, double sy, Point2 pivot)
    {
        double safeSx = Math.Max(0.05, sx);
        double safeSy = Math.Max(0.05, sy);
        return new Affine2(safeSx, 0.0, 0.0, safeSy, pivot.X * (1.0 - safeSx), pivot.Y * (1.0 - safeSy));
    }
}
