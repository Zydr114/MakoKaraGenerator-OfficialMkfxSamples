using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct LineChoreoMeta(
    int Side,
    bool IsChorus,
    bool SwitchedFromPrev);

public readonly record struct TokenRank(int Rank, int Count);

public sealed record DivergenceHorizonChoreoData(
    long EnterDurationUs,
    long StaggerUs,
    double DriftPx,
    double PeakScale,
    double LiftPx,
    double BreathAmount,
    bool FoldExit,
    bool StaggerEnabled,
    ImmutableDictionary<LineId, LineChoreoMeta> LineMetas,
    ImmutableDictionary<TokenId, ulong> TokenSeeds) : PreparedEffect;

public sealed class DivergenceHorizonChoreo : IPureKaraokeEffect<DivergenceHorizonChoreoData>
{
    private const double MinScale = 0.06;
    private const double DegToRad = Math.PI / 180.0;

    public DivergenceHorizonChoreoData Declare(DeclareContext source)
    {
        var content = source.Content;
        var performers = content.Performers;
        var performerOrder = ImmutableDictionary.CreateBuilder<PerformerId, int>();
        for (int i = 0; i < performers.Length; i++)
        {
            var p = performers[i];
            if (!performerOrder.ContainsKey(p.Id))
                performerOrder.Add(p.Id, p.SourceOrder);
        }
        var orderMap = performerOrder.ToImmutable();

        var lines = content.Lines;
        var metaBuilder = ImmutableDictionary.CreateBuilder<LineId, LineChoreoMeta>();
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            bool switched = false;
            if (i > 0 && lines[i - 1].BranchId == line.BranchId)
            {
                switched = !content.SamePerformers(lines[i - 1].Id, line.Id);
            }

            int side;
            bool isChorus = line.IsChorus;
            if (isChorus)
            {
                side = 0;
            }
            else if (line.HasPerformers)
            {
                PerformerId pid = line.PerformerIds[0];
                int order = orderMap.ContainsKey(pid) ? orderMap[pid] : 0;
                side = (order & 1) == 0 ? -1 : 1;
            }
            else
            {
                // Fallback alternation when no performers are annotated.
                side = (line.SourceOrder & 1) == 0 ? -1 : 1;
                if (i > 0 && lines[i - 1].BranchId == line.BranchId)
                    switched = true;
            }

            metaBuilder[line.Id] = new LineChoreoMeta(side, isChorus, switched);
        }

        var tokens = content.Tokens;
        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        for (int i = 0; i < tokens.Length; i++)
        {
            seedBuilder[tokens[i].Id] = (ulong)(i + 1) * 2654435761UL;
        }

        return new DivergenceHorizonChoreoData(
            source.Parameters.GetDuration("enterDuration"),
            source.Parameters.GetDuration("stagger"),
            source.Parameters.GetNumber("driftPx"),
            source.Parameters.GetNumber("peakScale"),
            source.Parameters.GetNumber("liftPx"),
            source.Parameters.GetNumber("breathAmount"),
            source.Parameters.GetBoolean("foldExit"),
            source.Parameters.GetBoolean("staggerEnabled"),
            metaBuilder.ToImmutable(),
            seedBuilder.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, DivergenceHorizonChoreoData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var loads = frame.LineLoads;
        var geoms = frame.Geometry;

        double audioPulse = 0.0;
        var audioSample = frame.Audio.GetAt(frame.TimeUs);
        if (audioSample.Availability == AudioAvailability.Available && audioSample.Values is { } av)
        {
            audioPulse = Math.Clamp(av.Pulse * 0.65 + av.BassLevel * 0.35, 0.0, 1.0);
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            int geomIdx = FindGeometryIndex(geoms, token.WithRuby);
            if (geomIdx < 0)
                continue;

            var geom = geoms[geomIdx];
            if (!geom.BaseGeometry.CanTransformIndependently)
                continue;

            TextLineLoad? load = FindLineLoad(loads, token.BindingId);
            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
            long revealUs = pres?.RevealTimeUs ?? 0L;
            long? hideUs = load?.HideTimeUs ?? pres?.HideTimeUs;

            var meta = data.LineMetas.ContainsKey(token.LineId)
                ? data.LineMetas[token.LineId]
                : new LineChoreoMeta((i & 1) == 0 ? -1 : 1, false, false);

            var tokenRank = data.StaggerEnabled
                ? ComputeTokenRank(tokens, geoms, i, token.BindingId)
                : new TokenRank(0, 1);

            // Resolve per-token divergence direction.
            int dirSign = meta.IsChorus
                ? ((tokenRank.Rank & 1) == 0 ? -1 : 1)
                : meta.Side;

            ulong seed = data.TokenSeeds.ContainsKey(token.TokenId)
                ? data.TokenSeeds[token.TokenId]
                : (ulong)(i + 1);
            double jitter = frame.Random.GetUnitDouble("div-jitter", seed) * 2.0 - 1.0;

            Point2 pivot = geom.BaseGeometry.AdvanceBounds.Center;

            // --- Exit phase (ExitReplica) ---
            if (load is { Phase: TextLinePhase.ExitReplica })
            {
                long exitDur = load.ExitDurationUs > 0 ? load.ExitDurationUs : 900_000L;
                long effHideUs = hideUs ?? frame.TimeUs;
                double rawExitElapsed = Math.Max(0.0, frame.TimeUs - effHideUs);

                double charExitDur = exitDur * 0.56;
                double maxStaggerTotal = Math.Max(0.0, exitDur - charExitDur);
                double stepExit = tokenRank.Count > 1 && data.StaggerEnabled
                    ? Math.Min(data.StaggerUs, maxStaggerTotal / (tokenRank.Count - 1))
                    : 0.0;

                double startExit = tokenRank.Rank * stepExit;
                double uExit = charExitDur > 1.0
                    ? (rawExitElapsed - startExit) / charExitDur
                    : load.ExitProgress;

                if (uExit >= 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, 0.0);
                    continue;
                }

                if (uExit <= 0.0)
                {
                    // Gentle pre-exit anticipation breath
                    double breathe = 1.0 + data.BreathAmount * 0.25 * audioPulse;
                    output.AppendTransform(token.WithRuby, Affine2.ScaleAt(Math.Max(MinScale, breathe), pivot));
                    continue;
                }

                double e = Math.Clamp(uExit, 0.0, 1.0);
                double easeOut = Curves.EaseOut(e);
                double easeIn = e * e;

                // Diverge outward along the opposite vector to entrance.
                double outSign = -dirSign;
                double tx = outSign * (data.DriftPx * 1.15) * easeOut + jitter * 8.0 * easeOut;
                double ty = (-dirSign * data.DriftPx * 0.34 - 10.0) * easeOut + jitter * 10.0 * easeOut;

                double opacity = Math.Clamp(1.0 - easeIn * 0.92 - e * 0.08, 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, opacity);

                if (data.FoldExit)
                {
                    double rotY = dirSign * 78.0 * easeOut * DegToRad;
                    double rotX = -22.0 * easeOut * DegToRad;
                    double rotZ = outSign * (7.0 + jitter * 3.0) * easeOut * DegToRad;
                    double scale = Math.Max(MinScale, 1.0 - 0.22 * easeOut);
                    output.AppendTransform(
                        token.WithRuby,
                        BuildOrthoFold(pivot, scale, rotX, rotY, rotZ, tx, ty));
                }
                else
                {
                    double scale = Math.Max(MinScale, 1.0 - 0.16 * easeOut);
                    double rotZ = outSign * (6.0 + jitter * 2.5) * easeOut * DegToRad;
                    output.AppendTransform(
                        token.WithRuby,
                        BuildRigidTransform(pivot, scale, rotZ, tx, ty));
                }
                continue;
            }

            // --- Entrance phase ---
            double visibleBudget = hideUs is { } hUs && hUs > revealUs
                ? Math.Max(180_000.0, (hUs - revealUs) * 0.72)
                : Math.Max(data.EnterDurationUs, 480_000.0);

            double charEnterUs = Math.Min(data.EnterDurationUs, visibleBudget * 0.78);
            double enterStaggerUs = 0.0;
            if (tokenRank.Count > 1 && data.StaggerEnabled)
            {
                double maxStagger = Math.Max(0.0, visibleBudget - charEnterUs);
                enterStaggerUs = Math.Min(data.StaggerUs, maxStagger / (tokenRank.Count - 1));
            }

            double enterDelay = tokenRank.Rank * enterStaggerUs;
            double enterU = charEnterUs > 1.0
                ? (frame.TimeUs - revealUs - enterDelay) / charEnterUs
                : 1.0;

            if (enterU <= 0.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            double enterTx = 0.0;
            double enterTy = 0.0;
            double enterScale = 1.0;
            double enterRotZ = 0.0;

            if (enterU < 1.0)
            {
                double u = Math.Clamp(enterU, 0.0, 1.0);
                double ease = Curves.EaseOut(u);
                double inv = 1.0 - ease;
                double switchBoost = meta.SwitchedFromPrev ? 1.18 : 1.0;

                enterTx = dirSign * data.DriftPx * switchBoost * inv;
                enterTy = (meta.IsChorus ? 22.0 : dirSign * data.DriftPx * 0.42) * inv;
                enterScale = 1.0 + 0.14 * inv;
                enterRotZ = dirSign * (6.5 + jitter * 2.0) * inv * DegToRad;

                double alpha = Math.Clamp(Curves.EaseOut(Math.Clamp(u * 1.25, 0.0, 1.0)), 0.0, 1.0);
                output.MultiplyOpacity(token.WithRuby, alpha);
            }

            // --- Active singing emphasis ---
            double singScale = 1.0;
            double singLift = 0.0;
            double singTilt = 0.0;
            var perf = token.Performance;

            if (perf.IsCurrent && perf.Progress is { } prog)
            {
                double p = Math.Clamp(prog, 0.0, 1.0);
                // Fast attack, smooth elastic settle.
                double bump = Math.Sin(p * Math.PI);
                double pop = Math.Pow(bump, 0.72);
                singScale = 1.0 + (data.PeakScale - 1.0) * pop;
                singLift = -data.LiftPx * pop;
                singTilt = dirSign * 2.4 * Math.Sin(p * Math.PI * 2.0) * DegToRad;
            }
            else if (perf.IsSung && data.BreathAmount > 0.0)
            {
                double phase = (frame.TimeUs * 1e-6) * 2.2 + tokenRank.Rank * 0.42;
                double wave = 0.5 + 0.5 * Math.Sin(phase);
                singScale = 1.0 + data.BreathAmount * (0.25 + 0.75 * audioPulse) * wave;
                singLift = -data.LiftPx * 0.18 * audioPulse * wave;
            }
            else if (data.BreathAmount > 0.0)
            {
                double phase = (frame.TimeUs * 1e-6) * 1.4 + tokenRank.Rank * 0.35;
                singScale = 1.0 + data.BreathAmount * 0.18 * (0.5 + 0.5 * Math.Sin(phase));
            }

            double finalScale = Math.Max(MinScale, enterScale * singScale);
            double finalRot = enterRotZ + singTilt;
            double finalTx = enterTx;
            double finalTy = enterTy + singLift;

            output.AppendTransform(
                token.WithRuby,
                BuildRigidTransform(pivot, finalScale, finalRot, finalTx, finalTy));
        }
    }

    private static Affine2 BuildRigidTransform(
        Point2 pivot,
        double scale,
        double rotRad,
        double tx,
        double ty)
    {
        double s = Math.Max(MinScale, scale);
        double cos = Math.Cos(rotRad);
        double sin = Math.Sin(rotRad);
        double a = s * cos;
        double b = s * sin;
        double c = -s * sin;
        double d = s * cos;
        double outTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double outTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, outTx, outTy);
    }

    private static Affine2 BuildOrthoFold(
        Point2 pivot,
        double scale,
        double rx,
        double ry,
        double rz,
        double tx,
        double ty)
    {
        double s = Math.Max(MinScale, scale);
        double rawCosX = Math.Cos(rx);
        double rawCosY = Math.Cos(ry);
        double cosX = (rawCosX >= 0.0 ? 1.0 : -1.0) * Math.Max(0.08, Math.Abs(rawCosX));
        double cosY = (rawCosY >= 0.0 ? 1.0 : -1.0) * Math.Max(0.08, Math.Abs(rawCosY));
        double sinX = Math.Sin(rx);
        double sinY = Math.Sin(ry);
        double cosZ = Math.Cos(rz);
        double sinZ = Math.Sin(rz);

        double a = s * (cosY * cosZ);
        double c = s * (-cosY * sinZ);
        double b = s * (sinZ * cosX + cosZ * sinY * sinX);
        double d = s * (cosZ * cosX - sinZ * sinY * sinX);

        double outTx = pivot.X + tx - (a * pivot.X + c * pivot.Y);
        double outTy = pivot.Y + ty - (b * pivot.X + d * pivot.Y);
        return new Affine2(a, b, c, d, outTx, outTy);
    }

    private static int FindGeometryIndex(ImmutableArray<TokenGeometrySample> geoms, TokenFamilyTarget target)
    {
        for (int i = 0; i < geoms.Length; i++)
        {
            if (geoms[i].WithRuby == target)
                return i;
        }
        return -1;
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

    private static TokenRank ComputeTokenRank(
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TokenGeometrySample> geoms,
        int index,
        BindingId bindingId)
    {
        int myGeom = FindGeometryIndex(geoms, tokens[index].WithRuby);
        double myX = myGeom >= 0 ? geoms[myGeom].BaseGeometry.AdvanceBounds.Center.X : index * 100.0;
        int rank = 0;
        int count = 0;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (tokens[j].BindingId != bindingId)
                continue;
            count++;
            if (j == index)
                continue;

            int jGeom = FindGeometryIndex(geoms, tokens[j].WithRuby);
            double jX = jGeom >= 0 ? geoms[jGeom].BaseGeometry.AdvanceBounds.Center.X : j * 100.0;
            if (jX < myX - 0.5 || (Math.Abs(jX - myX) <= 0.5 && j < index))
                rank++;
        }

        return new TokenRank(rank, Math.Max(1, count));
    }
}
