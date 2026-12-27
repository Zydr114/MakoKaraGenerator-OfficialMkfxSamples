using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct RubySegmentSpan(int Utf16Start, int Utf16End, TimeRange? TimeRange);

public readonly record struct RubySliceWindow(long StartUs, long EndUs, bool HasTiming);

public sealed record RubyOrbitalDanceData(
    double RubyArcHeightPx,
    double RubyTiltDeg,
    double BaseScale,
    double BaseLiftPx,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableDictionary<RubyId, ImmutableArray<RubySegmentSpan>> RubySegments) : PreparedEffect;

public sealed class RubyOrbitalDance : IPureKaraokeEffect<RubyOrbitalDanceData>
{
    private const int GlowSteps = 32;

    public RubyOrbitalDanceData Declare(DeclareContext source)
    {
        double rubyArcHeightPx = Math.Clamp(source.Parameters.GetNumber("rubyArcHeightPx"), 4.0, 48.0);
        double rubyTiltDeg = Math.Clamp(source.Parameters.GetNumber("rubyTiltDeg"), -35.0, 35.0);
        double baseScale = Math.Clamp(source.Parameters.GetNumber("baseScale"), 1.0, 1.5);
        double baseLiftPx = Math.Clamp(source.Parameters.GetNumber("baseLiftPx"), 0.0, 24.0);
        double glowBlurPx = Math.Clamp(source.Parameters.GetNumber("glowBlurPx"), 0.0, 42.0);
        double glowOpacity = Math.Clamp(source.Parameters.GetNumber("glowOpacity"), 0.0, 1.0);
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");

        ImmutableArray<GlowValue> glowTable = ImmutableArray<GlowValue>.Empty;
        if (glowBlurPx > 0.0 && glowOpacity > 0.0 && glowColor.Alpha > 0.0)
        {
            var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
            for (int i = 0; i <= GlowSteps; i++)
            {
                double t = i / (double)GlowSteps;
                double op = Math.Clamp(glowOpacity * t, 0.0, 1.0);
                glowBuilder.Add(new GlowValue(glowColor, op, glowBlurPx * (0.4 + 0.6 * t), spreadPx: 1.5 * t));
            }
            glowTable = glowBuilder.MoveToImmutable();
        }

        var rubyMapBuilder = ImmutableDictionary.CreateBuilder<RubyId, ImmutableArray<RubySegmentSpan>>();
        var rubies = source.Content.Ruby;
        for (int r = 0; r < rubies.Length; r++)
        {
            var ruby = rubies[r];
            var segs = ruby.Segments;
            var spanBuilder = ImmutableArray.CreateBuilder<RubySegmentSpan>(segs.Length);
            int cursor = 0;
            for (int s = 0; s < segs.Length; s++)
            {
                var seg = segs[s];
                int len = seg.Text.Length;
                spanBuilder.Add(new RubySegmentSpan(cursor, cursor + len, seg.TimeRange));
                cursor += len;
            }
            rubyMapBuilder[ruby.Id] = spanBuilder.MoveToImmutable();
        }

        return new(
            rubyArcHeightPx,
            rubyTiltDeg,
            baseScale,
            baseLiftPx,
            glowTable,
            rubyMapBuilder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, RubyOrbitalDanceData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            var families = frame.GeometryIndex.GetFamilies(load.Target);
            if (families.IsEmpty)
                continue;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                EvaluateLineExit(load, families, data, output);
                continue;
            }

            EvaluateActiveLine(in frame, load, families, tokens, data, output);
        }
    }

    private static void EvaluateLineExit(
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        RubyOrbitalDanceData data,
        TextOutput output)
    {
        double exitP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
        double baseOpacity = Math.Clamp(1.0 - Ease.OutCubic(exitP), 0.0, 1.0);
        double rubyOpacity = Math.Clamp(1.0 - Ease.OutCubic(Math.Clamp(exitP * 1.15, 0.0, 1.0)), 0.0, 1.0);

        for (int i = 0; i < families.Length; i++)
        {
            var family = families[i];
            output.MultiplyOpacity(family.BaseOnly, baseOpacity);
            if (baseOpacity > 0.001 && family.BaseGeometry.CanTransformIndependently)
            {
                Point2 pivot = family.BaseGeometry.AdvanceBounds.Center;
                double baseScale = Math.Max(0.05, 1.0 - 0.08 * exitP);
                Affine2 baseXf = ComposePivotTransform(pivot, 0.0, -14.0 * exitP, baseScale, baseScale, 0.0);
                output.AppendTransform(family.BaseOnly, baseXf);
            }

            var clusters = family.Clusters;
            for (int c = 0; c < clusters.Length; c++)
            {
                var cluster = clusters[c];
                if (cluster.Target.RubyId is null || !cluster.Geometry.CanTransformIndependently)
                    continue;

                output.MultiplyOpacity(cluster.Target, rubyOpacity);
                if (rubyOpacity > 0.001)
                {
                    Point2 rPivot = cluster.Geometry.AdvanceBounds.Center;
                    double dir = (c % 2 == 0) ? 1.0 : -1.0;
                    double rx = dir * 10.0 * exitP;
                    double ry = -22.0 * exitP;
                    double rRot = dir * (data.RubyTiltDeg * Math.PI / 180.0) * 0.5 * exitP;
                    double rScale = Math.Max(0.05, 1.0 - 0.15 * exitP);
                    Affine2 rubyXf = ComposePivotTransform(rPivot, rx, ry, rScale, rScale, rRot);
                    output.AppendTransform(cluster.Target, rubyXf);
                }
            }
        }
    }

    private static void EvaluateActiveLine(
        in TextFrame frame,
        TextLineLoad load,
        ImmutableArray<TokenGeometrySample> families,
        ImmutableArray<FrameToken> tokens,
        RubyOrbitalDanceData data,
        TextOutput output)
    {
        int count = families.Length;
        long enterDurUs = 320_000;
        long staggerUs = 30_000;

        var presLoad = frame.Indexes.Presentations.Get(load.Line.BindingId);
        long? hideUs = load.HideTimeUs ?? presLoad?.HideTimeUs;
        if (hideUs is { } hUs && hUs > load.RevealTimeUs)
        {
            long lineSpanUs = hUs - load.RevealTimeUs;
            long maxEnterUs = Math.Max(140_000L, (long)(lineSpanUs * 0.50));
            long rawTotalUs = (count - 1) * staggerUs + enterDurUs;
            if (rawTotalUs > maxEnterUs && rawTotalUs > 0)
            {
                double ratio = maxEnterUs / (double)rawTotalUs;
                staggerUs = Math.Max(8_000L, (long)Math.Round(staggerUs * ratio));
                enterDurUs = Math.Max(80_000L, (long)Math.Round(enterDurUs * ratio));
            }
        }

        for (int i = 0; i < count; i++)
        {
            var family = families[i];
            int tokenIdx = FindTokenIndex(tokens, family.WithRuby);
            FrameToken? matchedToken = tokenIdx >= 0 ? tokens[tokenIdx] : null;

            long baseEnterStart = load.RevealTimeUs + i * staggerUs;
            double baseEnterU = Animation.Progress(frame.TimeUs, baseEnterStart, baseEnterStart + enterDurUs);
            double baseEnterEase = Ease.OutCubic(baseEnterU);
            double baseOpacity = Math.Clamp(baseEnterEase, 0.0, 1.0);
            output.MultiplyOpacity(family.BaseOnly, baseOpacity);

            double baseDx = 0.0;
            double baseDy = 12.0 * (1.0 - baseEnterEase);
            double baseScale = 1.0;

            if (matchedToken is { } tok && tok.Performance.IsCurrent && tok.Performance.Progress is { } prog)
            {
                double env = Math.Sin(Math.Clamp(prog, 0.0, 1.0) * Math.PI);
                if (env > 1e-4)
                {
                    baseDy -= data.BaseLiftPx * env;
                    baseScale = Math.Max(0.05, 1.0 + (data.BaseScale - 1.0) * env);

                    if (!data.GlowTable.IsEmpty)
                    {
                        int bucket = Math.Clamp((int)Math.Round(env * GlowSteps), 1, GlowSteps);
                        output.SetGlow(family.BaseOnly, TextState.Both, data.GlowTable[bucket]);
                    }
                }
            }

            if (family.BaseGeometry.CanTransformIndependently &&
                (Math.Abs(baseDx) > 1e-4 || Math.Abs(baseDy) > 1e-4 || Math.Abs(baseScale - 1.0) > 1e-4))
            {
                Point2 pivot = family.BaseGeometry.AdvanceBounds.Center;
                Affine2 baseXf = ComposePivotTransform(pivot, baseDx, baseDy, baseScale, baseScale, 0.0);
                output.AppendTransform(family.BaseOnly, baseXf);
            }

            // Independent Ruby Cluster Choreography
            var clusters = family.Clusters;
            int rubyOrder = 0;
            for (int c = 0; c < clusters.Length; c++)
            {
                var cluster = clusters[c];
                if (cluster.Target.RubyId is not { } rubyId)
                    continue;
                if (!cluster.Geometry.CanTransformIndependently)
                    continue;

                long rubyEnterStart = baseEnterStart + 65_000 + rubyOrder * 25_000;
                double rubyEnterU = Animation.Progress(frame.TimeUs, rubyEnterStart, rubyEnterStart + enterDurUs);
                double rubyEnterEase = Ease.OutCubic(rubyEnterU);
                output.MultiplyOpacity(cluster.Target, Math.Clamp(rubyEnterEase, 0.0, 1.0));

                double rDx = 0.0;
                double rDy = -8.0 * (1.0 - rubyEnterEase);
                double rScale = 1.0;
                double rTilt = 0.0;

                TimeRange? fallbackRange = matchedToken is { } mTok ? mTok.Performance.TimeRange : null;
                RubySliceWindow win = ResolveRubyWindow(data.RubySegments, rubyId, clusters, c, fallbackRange);
                if (win.HasTiming && frame.TimeUs >= win.StartUs && frame.TimeUs < win.EndUs && win.EndUs > win.StartUs)
                {
                    double u = Math.Clamp((frame.TimeUs - win.StartUs) / (double)(win.EndUs - win.StartUs), 0.0, 1.0);
                    double theta = u * Math.PI;
                    double arch = Math.Sin(theta);
                    double sway = Math.Sin(2.0 * theta);

                    rDy -= data.RubyArcHeightPx * arch;
                    rDx += 0.42 * data.RubyArcHeightPx * sway;
                    rTilt = (data.RubyTiltDeg * Math.PI / 180.0) * sway;
                    rScale = Math.Max(0.05, 1.0 + 0.18 * arch);
                }

                if (Math.Abs(rDx) > 1e-4 || Math.Abs(rDy) > 1e-4 || Math.Abs(rScale - 1.0) > 1e-4 || Math.Abs(rTilt) > 1e-4)
                {
                    Point2 rPivot = cluster.Geometry.AdvanceBounds.Center;
                    Affine2 rubyXf = ComposePivotTransform(rPivot, rDx, rDy, rScale, rScale, rTilt);
                    output.AppendTransform(cluster.Target, rubyXf);
                }

                rubyOrder++;
            }
        }
    }

    private static RubySliceWindow ResolveRubyWindow(
        ImmutableDictionary<RubyId, ImmutableArray<RubySegmentSpan>> rubySegments,
        RubyId rubyId,
        ImmutableArray<TextClusterGeometrySample> clusters,
        int clusterIndex,
        TimeRange? tokenRange)
    {
        var cluster = clusters[clusterIndex];
        ImmutableArray<RubySegmentSpan> spans = rubySegments.ContainsKey(rubyId)
            ? rubySegments[rubyId]
            : ImmutableArray<RubySegmentSpan>.Empty;

        int matchedSpanIdx = -1;
        TimeRange? activeRange = null;

        for (int s = 0; s < spans.Length; s++)
        {
            var span = spans[s];
            if (cluster.Utf16Start >= span.Utf16Start && cluster.Utf16Start < span.Utf16End)
            {
                matchedSpanIdx = s;
                activeRange = span.TimeRange;
                break;
            }
        }

        if (activeRange is null)
        {
            activeRange = tokenRange;
            matchedSpanIdx = -1;
        }

        if (activeRange is not { } baseRange || baseRange.EndUs <= baseRange.StartUs)
            return new RubySliceWindow(0, 0, false);

        // Width-proportional slicing across all ruby clusters sharing the same timing span
        double totalWidth = 0.0;
        double prefixWidth = 0.0;
        double myWidth = Math.Max(0.0, cluster.Geometry.AdvanceBounds.Width);
        int groupCount = 0;
        int idxInGroup = 0;

        for (int j = 0; j < clusters.Length; j++)
        {
            var other = clusters[j];
            if (other.Target.RubyId != rubyId)
                continue;

            int otherSpanIdx = -1;
            if (matchedSpanIdx >= 0)
            {
                var matchedSpan = spans[matchedSpanIdx];
                if (other.Utf16Start >= matchedSpan.Utf16Start && other.Utf16Start < matchedSpan.Utf16End)
                    otherSpanIdx = matchedSpanIdx;
                if (otherSpanIdx != matchedSpanIdx)
                    continue;
            }
            else
            {
                // Ensure unsegmented fallback does not steal clusters that belong to their own timed segment
                bool hasOwnTimedSeg = false;
                for (int s = 0; s < spans.Length; s++)
                {
                    var sp = spans[s];
                    if (other.Utf16Start >= sp.Utf16Start && other.Utf16Start < sp.Utf16End && sp.TimeRange is not null)
                    {
                        hasOwnTimedSeg = true;
                        break;
                    }
                }
                if (hasOwnTimedSeg)
                    continue;
            }

            double w = Math.Max(0.0, other.Geometry.AdvanceBounds.Width);
            if (j < clusterIndex)
            {
                prefixWidth += w;
                idxInGroup++;
            }
            totalWidth += w;
            groupCount++;
        }

        if (groupCount <= 1)
            return new RubySliceWindow(baseRange.StartUs, baseRange.EndUs, true);

        double f0;
        double f1;
        if (totalWidth > 1e-4)
        {
            f0 = prefixWidth / totalWidth;
            f1 = (prefixWidth + myWidth) / totalWidth;
        }
        else
        {
            f0 = idxInGroup / (double)groupCount;
            f1 = (idxInGroup + 1) / (double)groupCount;
        }

        long durUs = baseRange.EndUs - baseRange.StartUs;
        long startUs = baseRange.StartUs + (long)Math.Round(durUs * f0);
        long endUs = baseRange.StartUs + (long)Math.Round(durUs * f1);
        return new RubySliceWindow(startUs, Math.Max(startUs + 1, endUs), true);
    }

    private static int FindTokenIndex(ImmutableArray<FrameToken> tokens, TokenFamilyTarget target)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].WithRuby == target)
                return i;
        }
        return -1;
    }

    private static Affine2 ComposePivotTransform(
        Point2 pivot,
        double tx,
        double ty,
        double scaleX,
        double scaleY,
        double rotationRad)
    {
        double cos = Math.Cos(rotationRad);
        double sin = Math.Sin(rotationRad);
        double a = scaleX * cos;
        double b = scaleX * sin;
        double c = -scaleY * sin;
        double d = scaleY * cos;
        double finalTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double finalTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, finalTx, finalTy);
    }
}
