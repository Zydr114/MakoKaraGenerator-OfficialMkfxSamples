using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BreezeFallLyricsData(
    double EnterDurationUs,
    double EnterStaggerUs,
    double DriftDurationUs,
    double FallDistancePx,
    double WindDriftPx,
    double TiltRad,
    double EndScale,
    double GlowIntensity,
    double MaxBlurSigmaPx,
    WipeValue SoftWipe,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableArray<GlowValue> GlowTable,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class BreezeFallLyrics : IPureKaraokeEffect<BreezeFallLyricsData>
{
    private const int TableSteps = 32;
    private const double MinProjectionCos = 0.24;

    private readonly record struct Vec2D(double X, double Y);

    private readonly record struct LineOrder(int Rank, int Count);

    private readonly record struct TokenMotionParams(
        double FallScale,
        double WindScale,
        double TiltScale,
        double FlipSign,
        double SwayPhase);

    private readonly record struct ExitSchedule(
        long ExitStartUs,
        double EffectiveDurationUs,
        bool IsUntimed,
        bool IsExitReplica,
        double ReplicaExitProgress);

    public BreezeFallLyricsData Declare(DeclareContext source)
    {
        double enterDurationUs = Math.Clamp(source.Parameters.GetNumber("enterDurationMs"), 0.0, 800.0) * 1000.0;
        double enterStaggerUs = Math.Clamp(source.Parameters.GetNumber("enterStaggerMs"), 0.0, 150.0) * 1000.0;
        double driftDurationUs = Math.Clamp(source.Parameters.GetNumber("driftDurationMs"), 300.0, 2000.0) * 1000.0;
        double fallDistancePx = Math.Clamp(source.Parameters.GetNumber("fallDistancePx"), 15.0, 260.0);
        double windDriftPx = Math.Clamp(source.Parameters.GetNumber("windDriftPx"), -220.0, 220.0);
        double tiltRad = Math.Clamp(source.Parameters.GetNumber("tiltDegrees"), 0.0, 270.0) * (Math.PI / 180.0);
        double endScale = Math.Clamp(source.Parameters.GetNumber("endScale"), 0.15, 1.0);
        double glowIntensity = Math.Clamp(source.Parameters.GetNumber("glowIntensity"), 0.0, 2.0);
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");
        double maxSigma = Math.Clamp(source.Parameters.GetNumber("maxBlurSigmaPx"), 0.0, 20.0);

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

        double baseGlowAlpha = Math.Clamp(glowColor.Alpha * glowIntensity * 0.65, 0.0, 1.0);
        double maxGlowBlur = 6.0 + 7.0 * Math.Min(1.5, glowIntensity);
        double maxGlowSpread = 1.2 * Math.Min(1.5, glowIntensity);

        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double norm = i / (double)TableSteps;
            double op = Math.Clamp(baseGlowAlpha * norm, 0.0, 1.0);
            double blur = maxGlowBlur * (0.45 + 0.55 * norm);
            double spread = maxGlowSpread * norm;
            glowBuilder.Add(new GlowValue(glowColor, op, blur, spread));
        }

        WipeHighlightValue? wipeHighlight = glowIntensity > 0.01
            ? new WipeHighlightValue(
                glowColor,
                widthRatio: 0.25,
                opacity: Math.Clamp(0.42 * glowIntensity, 0.0, 1.0),
                blend: WipeHighlightBlend.Screen)
            : null;
        WipeValue softWipe = new(featherRatio: 0.22, highlight: wipeHighlight);

        GraphHandle graph = source.Resources.GetGraph("token-blur");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var blurBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double sigma = maxSigma * (i / (double)TableSteps);
            var p = new ParameterValues([new("blurSigmaPx", new ParameterValue.Number(sigma))]);
            blurBuilder.Add(new GraphBindingValue(graph, p, GraphUniformValues.Empty, fitTransform));
        }

        return new BreezeFallLyricsData(
            enterDurationUs,
            enterStaggerUs,
            driftDurationUs,
            fallDistancePx,
            windDriftPx,
            tiltRad,
            endScale,
            glowIntensity,
            maxSigma,
            softWipe,
            seedBuilder.ToImmutable(),
            glowBuilder.MoveToImmutable(),
            blurBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, BreezeFallLyricsData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            TextLineLoad? load = FindLoad(loads, token.BindingId);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            bool isExitReplica = load is { Phase: TextLinePhase.ExitReplica };
            long revealUs = pres?.RevealTimeUs ?? 0L;

            if (!isExitReplica && pres is not null && frame.TimeUs < revealUs)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            int geomIdx = FindGeometry(geometries, token.WithRuby);
            LineOrder order = ComputeLineOrder(tokens, geometries, i, token.BindingId, geomIdx);

            double enterAlpha = 1.0;
            double enterEase = 1.0;
            if (!isExitReplica && pres is not null && (data.EnterDurationUs > 0.0 || data.EnterStaggerUs > 0.0))
            {
                double effStaggerUs = data.EnterStaggerUs;
                double effCharUs = Math.Max(1.0, data.EnterDurationUs);

                if (pres.HideTimeUs is { } hideUs && hideUs > revealUs)
                {
                    double availUs = Math.Max(1.0, (hideUs - revealUs) * 0.72);
                    double totalEnterUs = Math.Max(1.0, (order.Count - 1) * effStaggerUs + effCharUs);
                    if (totalEnterUs > availUs)
                    {
                        double ratio = availUs / totalEnterUs;
                        effStaggerUs *= ratio;
                        effCharUs = Math.Max(1.0, effCharUs * ratio);
                    }
                }

                double enterStartUs = revealUs + order.Rank * effStaggerUs;
                if (frame.TimeUs < enterStartUs)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                double sinceCharEnter = frame.TimeUs - enterStartUs;
                if (sinceCharEnter < effCharUs)
                {
                    double enterU = Math.Clamp(sinceCharEnter / effCharUs, 0.0, 1.0);
                    enterEase = Curves.EaseOut(enterU);
                    enterAlpha = enterEase;
                }
            }

            ExitSchedule sched = BuildSchedule(token, load, pres, data.DriftDurationUs, order);
            double u = EvalProgressAt(frame.TimeUs, sched);

            if (u >= 1.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            if (data.GlowIntensity > 0.0)
            {
                output.SetWipe(token.WithRuby, data.SoftWipe);
            }

            // Apply soft warm glow while singing or early in fall
            if (data.GlowIntensity > 0.0)
            {
                double glowNorm = 0.0;
                if (u > 0.0)
                {
                    glowNorm = Math.Clamp(1.0 - u * u, 0.0, 1.0);
                }
                else if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
                {
                    glowNorm = 0.35 + 0.65 * Curves.EaseOut(Math.Clamp(prog, 0.0, 1.0));
                }
                else if (token.Performance.IsSung)
                {
                    glowNorm = 1.0;
                }

                int glowBucket = Math.Clamp((int)Math.Round(glowNorm * TableSteps), 0, TableSteps);
                if (glowBucket > 0)
                {
                    output.SetGlow(token.WithRuby, TextState.Both, data.GlowTable[glowBucket]);
                }
            }

            if (geomIdx < 0 || !geometries[geomIdx].BaseGeometry.CanTransformIndependently)
            {
                double fallbackAlpha = u <= 0.0 ? enterAlpha : Math.Clamp(enterAlpha * (1.0 - u), 0.0, 1.0);
                if (fallbackAlpha < 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, fallbackAlpha);
                }
                continue;
            }

            var baseGeom = geometries[geomIdx].BaseGeometry;
            Point2 pivot = baseGeom.AdvanceBounds.Center;

            // Still anchored (entering or singing)
            if (u <= 0.0)
            {
                if (enterAlpha < 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, enterAlpha);
                }

                if (enterEase < 1.0)
                {
                    double enterScale = 0.88 + 0.12 * enterEase;
                    double enterDrop = -4.0 * (1.0 - enterEase);
                    Vec2D localEnter = WorldDeltaToLocal(baseGeom.BaseWorldMatrix, 0.0, enterDrop);
                    double txEnter = pivot.X + localEnter.X - enterScale * pivot.X;
                    double tyEnter = pivot.Y + localEnter.Y - enterScale * pivot.Y;
                    output.AppendTransform(token.WithRuby, new Affine2(enterScale, 0.0, 0.0, enterScale, txEnter, tyEnter));
                }
                continue;
            }

            // Falling / drifting phase (0 < u < 1)
            TokenMotionParams mp = BuildMotionParams(in frame, data, token.TokenId, i);

            double fallEase = 0.48 * u + 0.52 * u * u;
            double windEase = 0.52 * u + 0.48 * u * u;
            double sway = 7.0 * Math.Sin(u * Math.PI * 1.4 + mp.SwayPhase) * Math.Sin(u * Math.PI);

            double dxW = data.WindDriftPx * mp.WindScale * windEase + sway;
            double dyW = data.FallDistancePx * mp.FallScale * fallEase;
            Vec2D localDelta = WorldDeltaToLocal(baseGeom.BaseWorldMatrix, dxW, dyW);

            double scaleCurve = 0.42 * u + 0.58 * u * u;
            double scale = Math.Max(0.10, 1.0 - (1.0 - data.EndScale) * scaleCurve);

            // Lean gently into the wind (CCW when drifting left) + graceful 3D paper-slip turn
            double windSign = data.WindDriftPx <= 0.0 ? -1.0 : 1.0;
            double rz = windSign * Math.Min(0.85, data.TiltRad * 0.34) * mp.TiltScale * Curves.EaseOut(u);
            double ry = mp.FlipSign * Math.Min(1.28, data.TiltRad * 0.62) * Math.Sin(u * Math.PI * 0.85);
            double rx = mp.FlipSign * Math.Min(0.45, data.TiltRad * 0.22) * Math.Sin(u * Math.PI * 0.95 + 0.35);

            double cosX = ClampCosine(Math.Cos(rx));
            double sinX = Math.Sin(rx);
            double cosY = ClampCosine(Math.Cos(ry));
            double sinY = Math.Sin(ry);
            double cosZ = Math.Cos(rz);
            double sinZ = Math.Sin(rz);

            double a = scale * (cosY * cosZ);
            double c = scale * (-cosY * sinZ);
            double b = scale * (sinZ * cosX + cosZ * sinY * sinX);
            double d = scale * (cosZ * cosX - sinZ * sinY * sinX);

            double tx = pivot.X + localDelta.X - (a * pivot.X + c * pivot.Y);
            double ty = pivot.Y + localDelta.Y - (b * pivot.X + d * pivot.Y);
            output.AppendTransform(token.WithRuby, new Affine2(a, b, c, d, tx, ty));

            double fadeCurve = 1.0 - Math.Pow(u, 1.45);
            double alpha = Math.Clamp(enterAlpha * fadeCurve, 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, alpha);

            if (data.MaxBlurSigmaPx > 0.0)
            {
                double blurNorm = Math.Clamp(u * u, 0.0, 1.0);
                int blurBucket = Math.Clamp((int)Math.Round(blurNorm * TableSteps), 0, TableSteps);
                if (blurBucket > 0)
                {
                    output.BindGraph(token.WithRuby, data.BlurTable[blurBucket]);
                }
            }
        }
    }

    private static LineOrder ComputeLineOrder(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geometries,
        int selfIndex,
        BindingId bindingId,
        int selfGeomIdx)
    {
        double selfX = selfGeomIdx >= 0
            ? geometries[selfGeomIdx].BaseGeometry.MapPoint(geometries[selfGeomIdx].BaseGeometry.AdvanceBounds.Center).X
            : selfIndex;

        int rank = 0;
        int count = 0;
        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
            {
                continue;
            }

            count++;
            if (j == selfIndex)
            {
                continue;
            }

            int otherGeomIdx = FindGeometry(geometries, tokens[j].WithRuby);
            double otherX = otherGeomIdx >= 0
                ? geometries[otherGeomIdx].BaseGeometry.MapPoint(geometries[otherGeomIdx].BaseGeometry.AdvanceBounds.Center).X
                : j;

            if (otherX < selfX - 0.5 || (Math.Abs(otherX - selfX) <= 0.5 && j < selfIndex))
            {
                rank++;
            }
        }

        return new LineOrder(rank, Math.Max(1, count));
    }

    private static ExitSchedule BuildSchedule(
        FrameToken token,
        TextLineLoad? load,
        SourcePresentationLoad? pres,
        double driftDurationUs,
        LineOrder order)
    {
        bool isExitReplica = load is { Phase: TextLinePhase.ExitReplica };
        if (token.Performance.TimeRange is { } range && range.IsValid)
        {
            long exitStartUs = range.EndUs;
            double effectiveDurationUs = driftDurationUs;
            long? hideUs = load?.HideTimeUs ?? pres?.HideTimeUs;

            if (isExitReplica && hideUs is { } hUs)
            {
                if (exitStartUs > hUs)
                {
                    exitStartUs = hUs;
                }
                if (load is not null && load.ExitDurationUs > 0)
                {
                    double remainingBudgetUs = (hUs + load.ExitDurationUs) - exitStartUs;
                    if (remainingBudgetUs > 1.0 && remainingBudgetUs < effectiveDurationUs)
                    {
                        effectiveDurationUs = remainingBudgetUs;
                    }
                }
            }

            return new ExitSchedule(exitStartUs, effectiveDurationUs, false, isExitReplica, 0.0);
        }

        double replicaProgress = 0.0;
        if (isExitReplica && load is not null)
        {
            double rawP = Math.Clamp(load.ExitProgress, 0.0, 1.0);
            if (order.Count > 1)
            {
                double staggerSpan = 0.35;
                double charSpan = 1.0 - staggerSpan;
                double offset = staggerSpan * (order.Rank / (double)(order.Count - 1));
                replicaProgress = Math.Clamp((rawP - offset) / charSpan, 0.0, 1.0);
            }
            else
            {
                replicaProgress = rawP;
            }
        }

        return new ExitSchedule(0L, driftDurationUs, true, isExitReplica, replicaProgress);
    }

    private static double EvalProgressAt(long timeUs, ExitSchedule s)
    {
        if (!s.IsUntimed)
        {
            if (timeUs <= s.ExitStartUs)
            {
                return 0.0;
            }
            return Math.Clamp((timeUs - s.ExitStartUs) / s.EffectiveDurationUs, 0.0, 1.0);
        }

        return s.IsExitReplica ? s.ReplicaExitProgress : 0.0;
    }

    private static TokenMotionParams BuildMotionParams(
        in TextFrame frame,
        BreezeFallLyricsData data,
        TokenId tokenId,
        int index)
    {
        ulong seed = data.TokenSeeds.ContainsKey(tokenId)
            ? data.TokenSeeds[tokenId]
            : (ulong)(index + 10007);

        double rFall = frame.Random.GetUnitDouble("breeze.fall", seed);
        double rWind = frame.Random.GetUnitDouble("breeze.wind", seed);
        double rTilt = frame.Random.GetUnitDouble("breeze.tilt", seed);
        double rFlip = frame.Random.GetUnitDouble("breeze.flip", seed);
        double rPhase = frame.Random.GetUnitDouble("breeze.phase", seed);

        return new TokenMotionParams(
            0.90 + 0.20 * rFall,
            0.85 + 0.30 * rWind,
            0.75 + 0.50 * rTilt,
            rFlip < 0.5 ? -1.0 : 1.0,
            rPhase * Math.PI * 2.0);
    }

    private static Vec2D WorldDeltaToLocal(Affine2 worldMatrix, double dxW, double dyW)
    {
        double det = worldMatrix.A * worldMatrix.D - worldMatrix.B * worldMatrix.C;
        if (Math.Abs(det) > 1e-6)
        {
            return new Vec2D(
                (worldMatrix.D * dxW - worldMatrix.C * dyW) / det,
                (-worldMatrix.B * dxW + worldMatrix.A * dyW) / det);
        }
        return new Vec2D(dxW, dyW);
    }

    private static TextLineLoad? FindLoad(ImmutableArray<TextLineLoad> loads, BindingId bindingId)
    {
        for (int l = 0; l < loads.Length; l++)
        {
            if (loads[l].Line.BindingId == bindingId)
            {
                return loads[l];
            }
        }
        return null;
    }

    private static int FindGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget withRuby)
    {
        for (int g = 0; g < geometries.Length; g++)
        {
            if (geometries[g].WithRuby == withRuby)
            {
                return g;
            }
        }
        return -1;
    }

    private static double ClampCosine(double cosValue)
    {
        if (Math.Abs(cosValue) >= MinProjectionCos)
        {
            return cosValue;
        }
        return cosValue >= 0.0 ? MinProjectionCos : -MinProjectionCos;
    }
}
