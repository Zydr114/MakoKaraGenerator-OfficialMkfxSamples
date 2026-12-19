using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record PetalDriftExitData(
    double DriftDurationUs,
    double FallDistancePx,
    double WindDriftPx,
    double SwayAmplitudePx,
    double FlutterRad,
    double CollisionStrength,
    double MaxBlurSigmaPx,
    double EnterFadeUs,
    ImmutableDictionary<TokenId, ulong> TokenSeeds,
    ImmutableArray<GraphBindingValue> BlurTable) : PreparedEffect;

public sealed class PetalDriftExit : IPureKaraokeEffect<PetalDriftExitData>
{
    private const int TableSteps = 48;
    private const long PhysicsStepUs = 30_000L;
    private const double MinProjectionCos = 0.14;

    private readonly record struct Vec2D(double X, double Y);

    private readonly record struct DriftResult(double OffX, double OffY, double SpinImpulse);

    private readonly record struct TokenMotionParams(
        double FallScale,
        double WindScale,
        double SwayPhase,
        double RotSign,
        double TiltScale,
        double FlipSign);

    private readonly record struct ExitSchedule(
        long ExitStartUs,
        double EffectiveDurationUs,
        bool IsUntimed,
        bool IsExitReplica,
        double ReplicaExitProgress);

    public PetalDriftExitData Declare(DeclareContext source)
    {
        double driftDurationUs = Math.Clamp(source.Parameters.GetNumber("driftDurationMs"), 300.0, 2000.0) * 1000.0;
        double fallDistancePx = Math.Clamp(source.Parameters.GetNumber("fallDistancePx"), 20.0, 360.0);
        double windDriftPx = Math.Clamp(source.Parameters.GetNumber("windDriftPx"), -240.0, 240.0);
        double swayAmplitudePx = Math.Clamp(source.Parameters.GetNumber("swayAmplitudePx"), 0.0, 90.0);
        double flutterRad = Math.Clamp(source.Parameters.GetNumber("flutterDegrees"), 0.0, 360.0) * (Math.PI / 180.0);
        double collisionStrength = Math.Clamp(source.Parameters.GetNumber("collisionStrength"), 0.0, 2.0);
        double maxSigma = Math.Clamp(source.Parameters.GetNumber("maxBlurSigmaPx"), 0.0, 20.0);
        double enterFadeUs = Math.Clamp(source.Parameters.GetNumber("enterFadeMs"), 0.0, 800.0) * 1000.0;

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

        GraphHandle graph = source.Resources.GetGraph("token-blur");
        Rect2 canvasBounds = new(0.0, 0.0, source.CanvasSize.X, source.CanvasSize.Y);
        var fitTransform = new GraphTransformValues(
            [new("fit", new GraphTransformValue(Affine2.Identity, canvasBounds))]);

        var tableBuilder = ImmutableArray.CreateBuilder<GraphBindingValue>(TableSteps + 1);
        for (int i = 0; i <= TableSteps; i++)
        {
            double sigma = maxSigma * (i / (double)TableSteps);
            var p = new ParameterValues([new("blurSigmaPx", new ParameterValue.Number(sigma))]);
            tableBuilder.Add(new GraphBindingValue(graph, p, GraphUniformValues.Empty, fitTransform));
        }

        return new PetalDriftExitData(
            driftDurationUs,
            fallDistancePx,
            windDriftPx,
            swayAmplitudePx,
            flutterRad,
            collisionStrength,
            maxSigma,
            enterFadeUs,
            seedBuilder.ToImmutable(),
            tableBuilder.MoveToImmutable());
    }

    public void Evaluate(in TextFrame frame, PetalDriftExitData data, TextOutput output)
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

            double enterAlpha = 1.0;
            if (!isExitReplica && pres is not null && data.EnterFadeUs > 0.0)
            {
                long sinceReveal = frame.TimeUs - revealUs;
                if (sinceReveal < data.EnterFadeUs)
                {
                    enterAlpha = Curves.EaseOut(Math.Clamp(sinceReveal / data.EnterFadeUs, 0.0, 1.0));
                }
            }

            ExitSchedule sched = BuildSchedule(token, load, pres, data.DriftDurationUs);
            double u = EvalProgressAt(frame.TimeUs, sched);

            if (u >= 1.0)
            {
                output.MultiplyOpacity(token.WithRuby, 0.0);
                continue;
            }

            int geomIdx = FindGeometry(geometries, token.WithRuby);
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
            Point2 worldCenter = baseGeom.MapPoint(baseGeom.AdvanceBounds.Center);
            double radius = ComputeRadius(baseGeom.AdvanceBounds);
            TokenMotionParams mp = BuildMotionParams(in frame, data, token.TokenId, i);

            // Anchored token (unsung or currently singing): yield lightly when bumped by a falling neighbor
            if (u <= 0.0)
            {
                if (enterAlpha < 1.0)
                {
                    output.MultiplyOpacity(token.WithRuby, enterAlpha);
                }

                if (data.CollisionStrength > 0.0 && tokens.Length > 1)
                {
                    Vec2D recoil = ComputeAnchoredRecoil(
                        in frame, data, tokens, loads, geometries, i, worldCenter, radius);
                    if (Math.Abs(recoil.X) > 0.05 || Math.Abs(recoil.Y) > 0.05)
                    {
                        Vec2D localRecoil = WorldDeltaToLocal(baseGeom.BaseWorldMatrix, recoil.X, recoil.Y);
                        output.AppendTransform(token.WithRuby, Affine2.Translation(localRecoil.X, localRecoil.Y));
                    }
                }
                continue;
            }

            // Drifting token: integrate petal fall + physical collision avoidance against neighbors
            DriftResult drift = (data.CollisionStrength > 0.0 && tokens.Length > 1 && !sched.IsUntimed)
                ? SimulateDriftingToken(
                    in frame, data, tokens, loads, geometries, i, worldCenter, radius, mp, sched)
                : ComputeFreeDrift(mp, u, data);

            Vec2D localDelta = WorldDeltaToLocal(baseGeom.BaseWorldMatrix, drift.OffX, drift.OffY);

            // Pronounced 3D paper-slip flip primarily on pitch axis (clean card fold) + gentle yaw/roll + collision tumble
            double spinBoost = Math.Min(1.5, drift.SpinImpulse);
            double rx = mp.FlipSign * (data.FlutterRad * (0.85 * Math.Sin(u * Math.PI * 1.65) + 0.50 * u)
                + spinBoost * 0.75);
            double ry = mp.RotSign * (Math.Min(0.65, data.FlutterRad * 0.28) * Math.Sin(u * Math.PI * 1.15 + mp.SwayPhase * 0.35)
                + spinBoost * 0.18);
            double rz = mp.RotSign * mp.TiltScale * Math.Min(0.85, data.FlutterRad * 0.34) * Math.Sin(u * Math.PI * 0.95)
                + mp.RotSign * spinBoost * 0.35;
            double scale = Math.Max(0.70, 1.0 - 0.22 * (u * u));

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

            Point2 pivot = baseGeom.AdvanceBounds.Center;
            double tx = pivot.X + localDelta.X - (a * pivot.X + c * pivot.Y);
            double ty = pivot.Y + localDelta.Y - (b * pivot.X + d * pivot.Y);

            output.AppendTransform(token.WithRuby, new Affine2(a, b, c, d, tx, ty));

            double fadeCurve = 1.0 - u * u * (1.35 - 0.35 * u);
            double alpha = Math.Clamp(enterAlpha * fadeCurve, 0.0, 1.0);
            output.MultiplyOpacity(token.WithRuby, alpha);

            if (data.MaxBlurSigmaPx > 0.0)
            {
                double blurNorm = Math.Clamp(u * u, 0.0, 1.0);
                int bucket = Math.Clamp((int)Math.Round(blurNorm * TableSteps), 0, TableSteps);
                if (bucket > 0)
                {
                    output.BindGraph(token.WithRuby, data.BlurTable[bucket]);
                }
            }
        }
    }

    private static DriftResult SimulateDriftingToken(
        in TextFrame frame,
        PetalDriftExitData data,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TextLineLoad> loads,
        ImmutableArray<TokenGeometrySample> geometries,
        int selfIndex,
        Point2 selfBase,
        double selfRadius,
        TokenMotionParams selfMp,
        ExitSchedule selfSched)
    {
        long tStart = selfSched.ExitStartUs;
        long targetTimeUs = frame.TimeUs;
        if (targetTimeUs <= tStart)
        {
            return new DriftResult(0.0, 0.0, 0.0);
        }

        double offX = 0.0;
        double offY = 0.0;
        double velX = 0.0;
        double velY = 0.0;
        double spinImpulse = 0.0;
        double prevFreeX = 0.0;
        double prevFreeY = 0.0;
        double strength = data.CollisionStrength;

        for (long t = tStart; t < targetTimeUs; t += PhysicsStepUs)
        {
            long tNext = Math.Min(t + PhysicsStepUs, targetTimeUs);
            double dt = (tNext - t) / 1_000_000.0;
            if (dt <= 1e-6)
            {
                continue;
            }

            double uNext = EvalProgressAt(tNext, selfSched);
            Vec2D freeNext = FreeOffsetVec(selfMp, uNext, data);
            double targetVx = (freeNext.X - prevFreeX) / dt;
            double targetVy = (freeNext.Y - prevFreeY) / dt;
            prevFreeX = freeNext.X;
            prevFreeY = freeNext.Y;

            double airFollow = Math.Min(1.0, 3.6 * dt);
            velX += (targetVx - velX) * airFollow;
            velY += (targetVy - velY) * airFollow;
            offX += velX * dt;
            offY += velY * dt;

            double selfWeight = Math.Clamp(1.0 - uNext * uNext, 0.0, 1.0);
            if (selfWeight <= 0.02)
            {
                continue;
            }

            double curX = selfBase.X + offX;
            double curY = selfBase.Y + offY;

            for (int j = 0; j < tokens.Length; j++)
            {
                if (j == selfIndex)
                {
                    continue;
                }

                var otherToken = tokens[j];
                int otherGeomIdx = FindGeometry(geometries, otherToken.WithRuby);
                if (otherGeomIdx < 0)
                {
                    continue;
                }

                var otherBaseGeom = geometries[otherGeomIdx].BaseGeometry;
                Point2 otherBase = otherBaseGeom.MapPoint(otherBaseGeom.AdvanceBounds.Center);

                // Quick spatial broadphase check
                if (Math.Abs(otherBase.X - curX) > 360.0 || Math.Abs(otherBase.Y - curY) > 360.0)
                {
                    continue;
                }

                TextLineLoad? otherLoad = FindLoad(loads, otherToken.BindingId);
                SourcePresentationLoad? otherPres = frame.Indexes.Presentations.Get(otherToken.BindingId);
                long otherRevealUs = otherPres?.RevealTimeUs ?? 0L;
                bool otherReplica = otherLoad is { Phase: TextLinePhase.ExitReplica };

                if (!otherReplica && tNext < otherRevealUs)
                {
                    continue;
                }

                double otherRevealRamp = otherReplica
                    ? 1.0
                    : Math.Clamp((tNext - otherRevealUs) / 150_000.0, 0.0, 1.0);

                ExitSchedule otherSched = BuildSchedule(otherToken, otherLoad, otherPres, data.DriftDurationUs);
                double uOther = EvalProgressAt(tNext, otherSched);
                if (uOther >= 1.0)
                {
                    continue;
                }

                double otherWeight = otherRevealRamp * (uOther <= 0.0 ? 1.0 : Math.Clamp(1.0 - uOther * uOther, 0.0, 1.0));
                if (otherWeight <= 0.02)
                {
                    continue;
                }

                double otherX = otherBase.X;
                double otherY = otherBase.Y;
                double otherVx = 0.0;
                double otherVy = 0.0;

                if (uOther > 0.0)
                {
                    TokenMotionParams otherMp = BuildMotionParams(in frame, data, otherToken.TokenId, j);
                    Vec2D otherFree = FreeOffsetVec(otherMp, uOther, data);
                    otherX += otherFree.X;
                    otherY += otherFree.Y;

                    double uOtherPrev = EvalProgressAt(t, otherSched);
                    Vec2D otherFreePrev = FreeOffsetVec(otherMp, uOtherPrev, data);
                    otherVx = (otherFree.X - otherFreePrev.X) / dt;
                    otherVy = (otherFree.Y - otherFreePrev.Y) / dt;
                }

                double otherRadius = ComputeRadius(otherBaseGeom.AdvanceBounds);
                double minDist = (selfRadius + otherRadius) * 0.96;
                double dx = curX - otherX;
                double dy = curY - otherY;
                double distSq = dx * dx + dy * dy;

                if (distSq >= minDist * minDist)
                {
                    continue;
                }

                double dist = Math.Sqrt(distSq);
                double nx, ny;
                if (dist > 1e-3)
                {
                    nx = dx / dist;
                    ny = dy / dist;
                }
                else
                {
                    double angle = selfMp.SwayPhase + 0.65;
                    nx = Math.Cos(angle);
                    ny = Math.Sin(angle);
                }

                double overlap = minDist - dist;
                double pairWeight = Math.Min(selfWeight, otherWeight) * strength;
                double share = uOther > 0.0 ? 0.52 : 0.88;

                // Soft position separation
                double push = overlap * Math.Min(0.45, 0.25 * pairWeight) * share;
                offX += nx * push;
                offY += ny * push;
                curX += nx * push;
                curY += ny * push;

                // Elastic + tangential aerodynamic deflection impulse
                double rvx = velX - otherVx;
                double rvy = velY - otherVy;
                double vn = rvx * nx + rvy * ny;

                if (vn < 0.0)
                {
                    double restitution = 0.48;
                    double jImp = -(1.0 + restitution) * vn * Math.Min(1.25, 0.72 * pairWeight) * share;

                    // Tangential slip vector so petals slide gracefully around obstacles
                    double tx = -ny;
                    double ty = nx;
                    // Prefer sliding downward/outward around stationary glyphs
                    if (ty < 0.0 && uOther <= 0.0)
                    {
                        tx = -tx;
                        ty = -ty;
                    }
                    double slideImp = jImp * 0.42;

                    velX += nx * jImp + tx * slideImp;
                    velY += ny * jImp + ty * slideImp;
                    spinImpulse += Math.Min(0.65, Math.Abs(jImp) * 0.0028);
                }
            }
        }

        return new DriftResult(offX, offY, spinImpulse);
    }

    private static Vec2D ComputeAnchoredRecoil(
        in TextFrame frame,
        PetalDriftExitData data,
        ImmutableArray<FrameToken> tokens,
        ImmutableArray<TextLineLoad> loads,
        ImmutableArray<TokenGeometrySample> geometries,
        int selfIndex,
        Point2 selfBase,
        double selfRadius)
    {
        double rx = 0.0;
        double ry = 0.0;
        double strength = data.CollisionStrength;

        for (int j = 0; j < tokens.Length; j++)
        {
            if (j == selfIndex)
            {
                continue;
            }

            var otherToken = tokens[j];
            TextLineLoad? otherLoad = FindLoad(loads, otherToken.BindingId);
            SourcePresentationLoad? otherPres = frame.Indexes.Presentations.Get(otherToken.BindingId);
            ExitSchedule otherSched = BuildSchedule(otherToken, otherLoad, otherPres, data.DriftDurationUs);
            double uOther = EvalProgressAt(frame.TimeUs, otherSched);
            if (uOther <= 0.0 || uOther >= 1.0)
            {
                continue;
            }

            int otherGeomIdx = FindGeometry(geometries, otherToken.WithRuby);
            if (otherGeomIdx < 0)
            {
                continue;
            }

            var otherGeom = geometries[otherGeomIdx].BaseGeometry;
            Point2 otherBase = otherGeom.MapPoint(otherGeom.AdvanceBounds.Center);
            if (Math.Abs(otherBase.X - selfBase.X) > 360.0 || Math.Abs(otherBase.Y - selfBase.Y) > 360.0)
            {
                continue;
            }

            TokenMotionParams otherMp = BuildMotionParams(in frame, data, otherToken.TokenId, j);
            Vec2D otherFree = FreeOffsetVec(otherMp, uOther, data);
            double ox = otherBase.X + otherFree.X;
            double oy = otherBase.Y + otherFree.Y;

            double minDist = (selfRadius + ComputeRadius(otherGeom.AdvanceBounds)) * 0.96;
            double dx = selfBase.X - ox;
            double dy = selfBase.Y - oy;
            double distSq = dx * dx + dy * dy;

            if (distSq >= minDist * minDist || distSq < 1e-6)
            {
                continue;
            }

            double dist = Math.Sqrt(distSq);
            double overlap = minDist - dist;
            double weight = Math.Clamp(1.0 - uOther * uOther, 0.0, 1.0);
            double mag = Math.Min(16.0, overlap * 0.16 * strength * weight);
            rx += (dx / dist) * mag;
            ry += (dy / dist) * mag;
        }

        return new Vec2D(rx, ry);
    }

    private static ExitSchedule BuildSchedule(
        FrameToken token,
        TextLineLoad? load,
        SourcePresentationLoad? pres,
        double driftDurationUs)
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

        double replicaProgress = (isExitReplica && load is not null)
            ? Math.Clamp(load.ExitProgress, 0.0, 1.0)
            : 0.0;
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
        PetalDriftExitData data,
        TokenId tokenId,
        int index)
    {
        ulong seed = data.TokenSeeds.ContainsKey(tokenId)
            ? data.TokenSeeds[tokenId]
            : (ulong)(index + 10007);

        double rPhase = frame.Random.GetUnitDouble("petal.phase", seed);
        double rTilt = frame.Random.GetUnitDouble("petal.tilt", seed);
        double rDrift = frame.Random.GetUnitDouble("petal.drift", seed);

        return new TokenMotionParams(
            0.85 + 0.30 * rDrift,
            0.82 + 0.36 * rPhase,
            rPhase * Math.PI * 2.0,
            rTilt < 0.5 ? -1.0 : 1.0,
            0.72 + 0.56 * rTilt,
            rDrift < 0.5 ? -1.0 : 1.0);
    }

    private static Vec2D FreeOffsetVec(TokenMotionParams s, double u, PetalDriftExitData data)
    {
        double fallEase = u * u * (1.55 - 0.55 * u);
        double windEase = 0.40 * u + 0.60 * u * u;
        double swayWave = Math.Sin(u * Math.PI * 2.15 + s.SwayPhase) * Math.Sin(u * Math.PI * 0.85);

        double dy = data.FallDistancePx * s.FallScale * fallEase;
        double dx = data.WindDriftPx * s.WindScale * windEase + data.SwayAmplitudePx * swayWave;
        return new Vec2D(dx, dy);
    }

    private static DriftResult ComputeFreeDrift(TokenMotionParams s, double u, PetalDriftExitData data)
    {
        Vec2D free = FreeOffsetVec(s, u, data);
        return new DriftResult(free.X, free.Y, 0.0);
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

    private static double ComputeRadius(Rect2 advanceBounds)
    {
        double w = Math.Max(20.0, advanceBounds.Width);
        double h = Math.Max(20.0, advanceBounds.Height);
        return 0.50 * Math.Sqrt(w * h);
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
