using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct BondTokenOrder(int Rank, int Count);

public readonly record struct BondSchedule(long CharUs, long StaggerUs);

public readonly record struct BondRubySpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public sealed record AmayuiBondSweepData(
    string PaletteMode,
    MaterialValue? UnsungFill,
    MaterialValue? SungFill,
    ShadowValue? TextShadow,
    WipeValue Wipe,
    double BreathScale,
    double BreathLiftPx,
    long BreathTailUs,
    bool RubyIndependentBreath,
    bool EnableGlow,
    ImmutableArray<GlowValue> GlowSteps,
    long EnterUs,
    long EnterStaggerUs,
    double EnterDriftPx,
    long ExitUs,
    double ExitDriftPx,
    ImmutableDictionary<LineId, long> LineStarts,
    ImmutableDictionary<RubyId, ImmutableArray<BondRubySpan>> RubySegments) : PreparedEffect;

/// <summary>天结微光扫字：保留卡拉OK基础扫字特性，融合《天结神缘》ED的苍绯双色光韵、柔羽扫字前沿、克制微呼吸与平缓出入场，支持主字与注音独立呼吸。</summary>
public sealed class AmayuiBondSweep : IPureKaraokeEffect<AmayuiBondSweepData>
{
    private const int GlowStepCount = 32;
    private const long MaxBreathAttackUs = 140_000L;

    public AmayuiBondSweepData Declare(DeclareContext source)
    {
        var p = source.Parameters;

        string paletteMode = p.GetEnum("paletteMode");
        MaterialValue? unsungFill = null;
        MaterialValue? sungFill = null;
        ShadowValue? textShadow = null;

        if (string.Equals(paletteMode, "celestial", StringComparison.Ordinal))
        {
            unsungFill = MaterialValue.Solid(new ColorRgba(0.76, 0.88, 1.00, 1.0));
            sungFill = MaterialValue.Solid(new ColorRgba(0.97, 0.99, 1.00, 1.0));
            textShadow = new ShadowValue(
                new ColorRgba(0.03, 0.08, 0.22, 1.0),
                opacity: 0.72,
                angleDegrees: 90,
                distancePx: 2.0,
                blurRadiusPx: 8.0);
        }
        else if (string.Equals(paletteMode, "twinBond", StringComparison.Ordinal))
        {
            unsungFill = MaterialValue.Solid(new ColorRgba(0.71, 0.84, 0.98, 1.0));
            var bondGradient = new GradientValue(
                [
                    new GradientStop(0.00, new ColorRgba(0.46, 0.82, 1.00, 1.0)),
                    new GradientStop(0.50, new ColorRgba(0.97, 0.99, 1.00, 1.0)),
                    new GradientStop(1.00, new ColorRgba(1.00, 0.60, 0.72, 1.0)),
                ],
                kind: GradientKind.Linear,
                angleDegrees: 0,
                coordinateSpace: GradientCoordinateSpace.Line,
                colorSpace: GradientColorSpace.LinearRgb);
            sungFill = MaterialValue.Gradient(bondGradient);
            textShadow = new ShadowValue(
                new ColorRgba(0.04, 0.09, 0.22, 1.0),
                opacity: 0.75,
                angleDegrees: 90,
                distancePx: 2.0,
                blurRadiusPx: 8.0);
        }

        double feather = Math.Clamp(p.GetNumber("wipeFeatherRatio"), 0.0, WipeValue.MaxFeatherRatio);
        ColorRgba hlColor = p.GetColor("wipeHighlightColor");
        double hlWidth = Math.Clamp(p.GetNumber("wipeHighlightWidth"), 0.0, WipeHighlightValue.MaxWidthRatio);
        double hlOpacity = Math.Clamp(p.GetNumber("wipeHighlightOpacity"), 0.0, 1.0);

        WipeHighlightValue? highlight = hlWidth > 0.001 && hlOpacity > 0.001
            ? new WipeHighlightValue(hlColor, hlWidth, hlOpacity, WipeHighlightBlend.Screen)
            : null;
        WipeValue wipe = new WipeValue(feather, highlight);

        ColorRgba glowColor = p.GetColor("glowColor");
        double glowBlurPx = Math.Max(0.0, p.GetNumber("glowBlurPx"));
        double glowPeak = Math.Clamp(p.GetNumber("glowPeakOpacity"), 0.0, 1.0);
        double glowSustain = Math.Clamp(p.GetNumber("glowSustainOpacity"), 0.0, 1.0);
        bool enableGlow = glowBlurPx > 0.05 && (glowPeak > 0.002 || glowSustain > 0.002);

        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowStepCount + 1);
        for (int i = 0; i <= GlowStepCount; i++)
        {
            double w = i / (double)GlowStepCount;
            double alpha = Math.Clamp(glowSustain + (glowPeak - glowSustain) * w, 0.0, 1.0);
            glowBuilder.Add(new GlowValue(glowColor, alpha, glowBlurPx, spreadPx: 0.8 * w));
        }

        var lineStarts = ImmutableDictionary.CreateBuilder<LineId, long>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TimeRange is { IsValid: true } range)
            {
                lineStarts[lines[i].Id] = range.StartUs;
            }
        }

        var rubyMap = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<BondRubySpan>>();
        var rubies = source.Content.Ruby;
        for (int i = 0; i < rubies.Length; i++)
        {
            var ruby = rubies[i];
            var spans = ImmutableArray.CreateBuilder<BondRubySpan>(ruby.Segments.Length);
            int offset = 0;
            for (int s = 0; s < ruby.Segments.Length; s++)
            {
                var segment = ruby.Segments[s];
                int len = segment.Text.Length;
                TimeRange? usable = segment.TimingStatus is SourceTimingStatus.Imported
                    or SourceTimingStatus.Estimated
                    or SourceTimingStatus.Edited
                    or SourceTimingStatus.Confirmed
                    && segment.TimeRange is { IsValid: true } range
                        ? range
                        : null;
                spans.Add(new BondRubySpan(offset, offset + len, usable));
                offset += len;
            }
            rubyMap[ruby.Id] = spans.ToImmutable();
        }

        return new AmayuiBondSweepData(
            paletteMode,
            unsungFill,
            sungFill,
            textShadow,
            wipe,
            Math.Clamp(p.GetNumber("breathScale"), 1.0, 1.5),
            p.GetNumber("breathLiftPx"),
            p.GetDuration("breathTailUs"),
            p.GetBoolean("rubyIndependentBreath"),
            enableGlow,
            glowBuilder.ToImmutable(),
            p.GetDuration("enterUs"),
            p.GetDuration("enterStaggerUs"),
            p.GetNumber("enterDriftPx"),
            p.GetDuration("exitUs"),
            p.GetNumber("exitDriftPx"),
            lineStarts.ToImmutable(),
            rubyMap.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, AmayuiBondSweepData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var geometries = frame.Geometry;
        var loads = frame.LineLoads;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var geometry = FindGeometry(geometries, token.WithRuby);
            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            var load = FindLineLoad(loads, token.BindingId);
            var presLoad = frame.Indexes.Presentations.Get(token.BindingId);
            var order = ComputeHorizontalOrder(tokens, geometries, i, token.BindingId, geometry.BaseGeometry.AdvanceBounds.Center.X);

            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long maxExitWindowUs = load.ExitDurationUs;
                long effectiveExitUs = maxExitWindowUs > 0
                    ? Math.Min(data.ExitUs, maxExitWindowUs)
                    : data.ExitUs;

                if (effectiveExitUs <= 0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                long hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs ?? frame.TimeUs;
                long exitElapsedUs = Math.Max(0L, frame.TimeUs - hideUs);
                if (exitElapsedUs >= effectiveExitUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double rawT = Math.Clamp(exitElapsedUs / (double)effectiveExitUs, 0.0, 1.0);
                double motion = Curves.EaseInOutCurve.Evaluate(rawT);
                double opacity = Math.Clamp(1.0 - motion, 0.0, 1.0);
                if (opacity <= 0.002)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                output.MultiplyOpacity(token.WithRuby, opacity);
                double exitDy = data.ExitDriftPx * motion;
                if (Math.Abs(exitDy) > 0.01)
                {
                    output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, exitDy));
                }

                ApplySweepAppearance(frame.TimeUs, token, geometry, data, output, applyBreath: false);
                continue;
            }

            // Active 行入场过渡
            if (data.EnterUs > 0)
            {
                long revealUs = presLoad is not null
                    ? presLoad.RevealTimeUs
                    : (data.LineStarts.ContainsKey(token.LineId) ? data.LineStarts[token.LineId] : 0L);

                long visibleWindowUs = presLoad?.HideTimeUs is { } lineHideUs && lineHideUs > revealUs
                    ? lineHideUs - revealUs
                    : long.MaxValue;

                var schedule = CompressSchedule(data.EnterUs, data.EnterStaggerUs, order.Count, visibleWindowUs);
                if (schedule.CharUs > 0)
                {
                    long tokenStartUs = revealUs + order.Rank * schedule.StaggerUs;
                    long elapsedUs = frame.TimeUs - tokenStartUs;
                    if (elapsedUs < 0)
                    {
                        output.MultiplyOpacity(token.WithRuby, 0.0);
                        continue;
                    }

                    if (elapsedUs < schedule.CharUs)
                    {
                        double enterT = Math.Clamp(elapsedUs / (double)schedule.CharUs, 0.0, 1.0);
                        double enterEase = Curves.EaseOut(enterT);
                        double enterOpacity = Math.Clamp(enterEase, 0.0, 1.0);
                        if (enterOpacity <= 0.002)
                        {
                            output.MultiplyOpacity(token.WithRuby, 0.0);
                            continue;
                        }

                        output.MultiplyOpacity(token.WithRuby, enterOpacity);
                        double enterDy = data.EnterDriftPx * (1.0 - enterEase);
                        if (Math.Abs(enterDy) > 0.01)
                        {
                            output.AppendTransform(token.WithRuby, Affine2.Translation(0.0, enterDy));
                        }
                    }
                }
            }

            ApplySweepAppearance(frame.TimeUs, token, geometry, data, output, applyBreath: true);
        }
    }

    private static void ApplySweepAppearance(
        long timeUs,
        FrameToken token,
        TokenGeometrySample geometry,
        AmayuiBondSweepData data,
        TextOutput output,
        bool applyBreath)
    {
        if (data.UnsungFill is not null)
        {
            output.SetFill(token.WithRuby, TextState.Unsung, data.UnsungFill);
        }
        if (data.SungFill is not null)
        {
            output.SetFill(token.WithRuby, TextState.Sung, data.SungFill);
        }
        if (data.TextShadow is not null)
        {
            output.SetShadow(token.WithRuby, TextState.Both, data.TextShadow);
        }

        output.SetWipe(token.WithRuby, data.Wipe);

        var perf = token.Performance;
        double baseWeight = ComputeTokenWeight(timeUs, perf, data.BreathTailUs);

        if (data.EnableGlow && (perf.IsCurrent || perf.IsSung || baseWeight > 0.002))
        {
            int glowIdx = Math.Clamp((int)Math.Round(baseWeight * GlowStepCount), 0, GlowStepCount);
            var glow = data.GlowSteps[glowIdx];
            if (glow.Opacity > 0.002)
            {
                output.SetGlow(token.WithRuby, TextState.Sung, glow);
            }
        }

        if (!applyBreath)
            return;

        bool hasBreathTransform = data.BreathScale > 1.0005 || Math.Abs(data.BreathLiftPx) > 0.01;
        if (!hasBreathTransform)
            return;

        bool hasRuby = geometry.Ruby.Length > 0;
        if (data.RubyIndependentBreath && hasRuby)
        {
            if (baseWeight > 0.002)
            {
                double scale = Math.Max(0.1, 1.0 + (data.BreathScale - 1.0) * baseWeight);
                double dy = data.BreathLiftPx * baseWeight;
                output.AppendTransform(token.BaseOnly, BuildBreathMatrix(geometry.BaseGeometry.AdvanceBounds.Center, scale, dy));
            }

            ApplyRubyBreath(timeUs, perf, geometry, data, output);
        }
        else if (baseWeight > 0.002)
        {
            double scale = Math.Max(0.1, 1.0 + (data.BreathScale - 1.0) * baseWeight);
            double dy = data.BreathLiftPx * baseWeight;
            output.AppendTransform(token.WithRuby, BuildBreathMatrix(geometry.BaseGeometry.AdvanceBounds.Center, scale, dy));
        }
    }

    private static void ApplyRubyBreath(
        long timeUs,
        PerformanceSample perf,
        TokenGeometrySample geometry,
        AmayuiBondSweepData data,
        TextOutput output)
    {
        TimeRange? tokenRange = perf.ProgressSource == ProgressSource.Token ? perf.TimeRange : null;
        var rubies = geometry.Ruby;
        var clusters = geometry.Clusters;

        for (int r = 0; r < rubies.Length; r++)
        {
            RubyId rubyId = rubies[r].RubyId;
            ImmutableArray<BondRubySpan> segments = data.RubySegments.ContainsKey(rubyId)
                ? data.RubySegments[rubyId]
                : ImmutableArray<BondRubySpan>.Empty;

            int rubyClusterCount = 0;
            double totalRubyWidth = 0.0;
            for (int c = 0; c < clusters.Length; c++)
            {
                if (clusters[c].Target.RubyId == rubyId)
                {
                    rubyClusterCount++;
                    totalRubyWidth += Math.Max(0.0, clusters[c].Geometry.AdvanceBounds.Width);
                }
            }
            if (rubyClusterCount == 0)
                continue;

            int rubyOrd = 0;
            double rubyWidthBefore = 0.0;
            for (int c = 0; c < clusters.Length; c++)
            {
                var cluster = clusters[c];
                if (cluster.Target.RubyId != rubyId)
                    continue;

                double clusterWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
                int segIdx = FindSegmentIndex(segments, cluster.Utf16Start);

                TimeRange? clusterRange = null;
                if (segIdx >= 0 && segments[segIdx].TimeRange is { } segRange)
                {
                    int segCount = 0;
                    int segOrd = 0;
                    double segWidthBefore = 0.0;
                    double segTotalWidth = 0.0;

                    for (int k = 0; k < clusters.Length; k++)
                    {
                        var peer = clusters[k];
                        if (peer.Target.RubyId != rubyId)
                            continue;
                        if (FindSegmentIndex(segments, peer.Utf16Start) != segIdx)
                            continue;

                        double w = Math.Max(0.0, peer.Geometry.AdvanceBounds.Width);
                        if (k == c)
                        {
                            segOrd = segCount;
                            segWidthBefore = segTotalWidth;
                        }
                        segCount++;
                        segTotalWidth += w;
                    }

                    clusterRange = segCount <= 1
                        ? segRange
                        : SliceRange(segRange, segOrd, segCount, segWidthBefore, clusterWidth, segTotalWidth);
                }
                else if (tokenRange is { } fallbackRange)
                {
                    clusterRange = SliceRange(fallbackRange, rubyOrd, rubyClusterCount, rubyWidthBefore, clusterWidth, totalRubyWidth);
                }

                rubyOrd++;
                rubyWidthBefore += clusterWidth;

                if (clusterRange is not { } activeRange || !cluster.Geometry.CanTransformIndependently)
                    continue;

                double rubyWeight = ComputeRangeWeight(timeUs, activeRange, data.BreathTailUs);
                if (rubyWeight <= 0.002)
                    continue;

                double rubyScale = Math.Max(0.1, 1.0 + (data.BreathScale - 1.0) * 0.72 * rubyWeight);
                double rubyDy = data.BreathLiftPx * 0.65 * rubyWeight;
                output.AppendTransform(
                    cluster.Target,
                    BuildBreathMatrix(cluster.Geometry.AdvanceBounds.Center, rubyScale, rubyDy));
            }
        }
    }

    private static double ComputeTokenWeight(long timeUs, PerformanceSample perf, long tailUs)
    {
        if (perf.ProgressSource == ProgressSource.Token && perf.TimeRange is { } range)
        {
            return ComputeRangeWeight(timeUs, range, tailUs);
        }

        if (perf.IsCurrent && perf.Progress is { } p)
        {
            double clamped = Math.Clamp(p, 0.0, 1.0);
            return Math.Sin(clamped * Math.PI);
        }

        return 0.0;
    }

    private static double ComputeRangeWeight(long timeUs, TimeRange range, long tailUs)
    {
        if (range.Contains(timeUs))
        {
            long duration = Math.Max(1L, range.DurationUs);
            long elapsed = Math.Max(0L, timeUs - range.StartUs);
            long attackUs = Math.Min(MaxBreathAttackUs, duration / 2L);
            double attack = attackUs > 0
                ? Curves.EaseOut(Math.Clamp(elapsed / (double)attackUs, 0.0, 1.0))
                : 1.0;
            double p = Math.Clamp(elapsed / (double)duration, 0.0, 1.0);
            return attack * (0.75 + 0.25 * Math.Sin(p * Math.PI));
        }

        if (timeUs >= range.EndUs && tailUs > 0)
        {
            long afterUs = timeUs - range.EndUs;
            if (afterUs < tailUs)
            {
                double u = Math.Clamp(afterUs / (double)tailUs, 0.0, 1.0);
                return 0.75 * Math.Max(0.0, 1.0 - Curves.EaseOut(u));
            }
        }

        return 0.0;
    }

    private static Affine2 BuildBreathMatrix(Point2 pivot, double scale, double dy)
    {
        return Math.Abs(dy) > 0.005
            ? Affine2.Translation(0.0, dy).Compose(Affine2.ScaleAt(scale, pivot))
            : Affine2.ScaleAt(scale, pivot);
    }

    private static BondSchedule CompressSchedule(long charUs, long staggerUs, int count, long maxWindowUs)
    {
        if (count <= 1 || maxWindowUs == long.MaxValue)
            return new BondSchedule(Math.Min(charUs, maxWindowUs), staggerUs);

        long totalSpan = (count - 1L) * staggerUs + charUs;
        if (totalSpan <= maxWindowUs || totalSpan <= 0L)
            return new BondSchedule(charUs, staggerUs);

        double ratio = maxWindowUs / (double)totalSpan;
        long scaledChar = Math.Max(1L, (long)Math.Floor(charUs * ratio));
        long scaledStagger = (long)Math.Floor(staggerUs * ratio);
        return new BondSchedule(scaledChar, scaledStagger);
    }

    private static BondTokenOrder ComputeHorizontalOrder(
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

            var geom = FindGeometry(geometries, tokens[j].WithRuby);
            if (geom is null || !geom.BaseGeometry.CanTransformIndependently)
                continue;

            count++;
            if (j == currentIndex)
                continue;

            double otherX = geom.BaseGeometry.AdvanceBounds.Center.X;
            if (otherX < currentCenterX - 0.5 || (Math.Abs(otherX - currentCenterX) <= 0.5 && j < currentIndex))
            {
                rank++;
            }
        }

        return new BondTokenOrder(rank, Math.Max(1, count));
    }

    private static int FindSegmentIndex(ImmutableArray<BondRubySpan> segments, int utf16Start)
    {
        if (segments.IsDefaultOrEmpty)
            return -1;

        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (utf16Start >= seg.Utf16Start && utf16Start < seg.Utf16End)
                return i;
        }

        return segments.Length - 1;
    }

    private static TimeRange SliceRange(TimeRange parent, int index, int count, double widthBefore, double clusterWidth, double totalWidth)
    {
        if (count <= 1)
            return parent;

        double f0;
        double f1;
        if (totalWidth > 0.001 && clusterWidth > 0.0)
        {
            f0 = Math.Clamp(widthBefore / totalWidth, 0.0, 1.0);
            f1 = Math.Clamp((widthBefore + clusterWidth) / totalWidth, f0, 1.0);
        }
        else
        {
            f0 = index / (double)count;
            f1 = (index + 1) / (double)count;
        }

        long duration = parent.DurationUs;
        long start = parent.StartUs + (long)Math.Round(duration * f0);
        long end = parent.StartUs + (long)Math.Round(duration * f1);
        if (end <= start)
        {
            end = Math.Min(parent.EndUs, start + 1L);
            if (end <= start)
                start = Math.Max(parent.StartUs, end - 1L);
        }

        return new TimeRange(start, end);
    }

    private static TokenGeometrySample? FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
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
}
