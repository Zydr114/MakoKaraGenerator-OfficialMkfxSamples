using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AuroraFrostMotesData(
    double LiftSpeedPx,
    double CrystalSizePx,
    double SpreadPx,
    ColorRgba ColorA,
    ColorRgba ColorB,
    int LayerMode,
    Mesh2D DiamondMesh,
    Mesh2D HexFrostMesh) : PreparedEffect;

public sealed class AuroraFrostMotes : IPureKaraokeEffect<AuroraFrostMotesData>, IPureVisualEffect<AuroraFrostMotesData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int MaxBatchVertices = 8192;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId OutlineMotesId = new("outline-frost");
    private static readonly EmitterId SweepMotesId = new("sweep-frost");

    private static readonly OutputId DustBehindId = new("dust-behind");
    private static readonly OutputId DustAboveId = new("dust-above");
    private static readonly OutputId ShardsBehindId = new("shards-behind");
    private static readonly OutputId ShardsAboveId = new("shards-above");

    public AuroraFrostMotesData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 20.0, 220.0);
        double liftSpeedPx = Math.Clamp(p.GetNumber("liftSpeedPx"), 10.0, 110.0);
        double crystalSizePx = Math.Clamp(p.GetNumber("crystalSizePx"), 2.5, 16.0);
        double spreadPx = Math.Clamp(p.GetNumber("spreadPx"), 4.0, 64.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var fullRange = new TimeRange(0, endUs);

        var outlineSpec = new ParticleSpec
        {
            LifetimeUs = 1_450_000L,
            SizePx = crystalSizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "aurora-outline-frost",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var sweepSpec = outlineSpec with
        {
            LifetimeUs = 1_150_000L,
            SizePx = crystalSizePx * 1.15,
            Color = colorB,
            SeedStreamKey = "aurora-sweep-frost",
        };

        var outlinePlan = new CursorEmissionPlan(
            OutlineMotesId,
            new RateTrack([new RateSegment(fullRange, rate * 0.65, rate * 0.65)], [fullRange]),
            outlineSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.DetachAtBirth,
        };

        var sweepPlan = new CursorEmissionPlan(
            SweepMotesId,
            new RateTrack([new RateSegment(fullRange, rate * 0.45, rate * 0.45)], [fullRange]),
            sweepSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.DetachAtBirth,
        };

        return new AuroraFrostMotesData(
            liftSpeedPx,
            crystalSizePx,
            spreadPx,
            colorA,
            colorB,
            layerMode,
            BuildDiamondMesh(colorA),
            BuildHexFrostMesh(colorB))
        {
            Particles = new ParticleSchedule([outlinePlan, sweepPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(DustBehindId, VisualPrimitiveKind.Dots, OverlayLayer.BehindText),
                new VisualOutputDeclaration(DustAboveId, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
                new VisualOutputDeclaration(ShardsBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(ShardsAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, AuroraFrostMotesData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, AuroraFrostMotesData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output, d);
            return;
        }

        var dustBehind = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerAbove ? 0 : alive.Length * 2);
        var dustAbove = ImmutableArray.CreateBuilder<Dot>(d.LayerMode == LayerBehind ? 0 : alive.Length * 2);
        var shardsBehind = ImmutableArray.CreateBuilder<Affine2>(d.LayerMode == LayerAbove ? 0 : alive.Length);
        var shardsAbove = ImmutableArray.CreateBuilder<Affine2>(d.LayerMode == LayerBehind ? 0 : alive.Length);

        long now = frame.TimeUs;
        ColorRgba iceWhite = new(0.92, 0.99, 1.0, 0.96);

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isSweep = particle.Id.EmitterId == SweepMotesId;
            if (!isSweep && particle.Id.EmitterId != OutlineMotesId)
                continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L)
                continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.001 || age01 >= 0.995)
                continue;

            SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(particle.Source.BindingId);
            double lineExitFade = 1.0;
            if (pres?.HideTimeUs is { } hideUs && now >= hideUs)
            {
                double exitU = Math.Clamp((now - hideUs) / 850_000.0, 0.0, 1.0);
                lineExitFade = Math.Clamp(1.0 - exitU * exitU, 0.0, 1.0);
            }
            if (lineExitFade <= 0.02)
                continue;

            double scale = 1.0;
            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is not null)
            {
                Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink
                    ? ink
                    : lineGeom.BaseGeometry.AdvanceBounds;
                Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
                double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
                scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.45, 5.0);
            }

            ulong seed = ComputeParticleSeed(particle);
            double r1 = frame.Random.GetUnitDouble("a1", seed);
            double r2 = frame.Random.GetUnitDouble("a2", seed);
            double r3 = frame.Random.GetUnitDouble("a3", seed);
            double r4 = frame.Random.GetUnitDouble("a4", seed);
            double rCol = frame.Random.GetUnitDouble("acol", seed);
            double rLayer = frame.Random.GetUnitDouble("alayer", seed);

            double ageSec = ageUs / 1_000_000.0;
            double peelAngle = (r1 - 0.5) * Math.PI * 1.4 - Math.PI * 0.5;
            double peelDist = d.SpreadPx * scale * (0.25 + 0.95 * r2) * Curves.EaseOut(age01);

            Point2 curl = Motion.CurlNoise(particle.Birth.BirthPosition, 16.0 * scale, 1.45, ageUs, (uint)(seed & 0xFFFFFFFFUL));
            double px = curl.X + Math.Cos(peelAngle) * peelDist + (r3 - 0.5) * 18.0 * scale * ageSec;
            double py = curl.Y + Math.Sin(peelAngle) * peelDist * 0.65 - d.LiftSpeedPx * scale * (0.65 + 0.70 * r3) * ageSec;

            double fadeIn = Curves.EaseOut(Math.Clamp(age01 / 0.12, 0.0, 1.0));
            double fadeOut = age01 <= 0.46 ? 1.0 : 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.46) / 0.54, 0.0, 1.0));
            double shimmer = 0.62 + 0.38 * Math.Sin(ageSec * (7.5 + 6.5 * r4) + r1 * 6.28);
            double alpha = Math.Clamp(fadeIn * fadeOut * lineExitFade * shimmer, 0.0, 1.0);
            if (alpha <= 0.015)
                continue;

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.48);

            // ~32% render as crisp crystalline diamond/hex frost shards, rest as shimmering aurora frost motes
            if (r4 > 0.68)
            {
                double shardSize = d.CrystalSizePx * scale * (0.65 + 0.65 * r2) * (0.6 + 0.4 * fadeIn) * (1.0 - 0.38 * age01);
                if (shardSize > 1.2)
                {
                    double rot = r1 * Math.PI * 2.0 + ageSec * (r3 < 0.5 ? -2.2 : 2.2);
                    double c = Math.Cos(rot) * shardSize;
                    double s = Math.Sin(rot) * shardSize;
                    Affine2 mat = new(c, s, -s, c, px, py);
                    if (drawAbove) shardsAbove.Add(mat);
                    else shardsBehind.Add(mat);
                }
            }

            ColorRgba baseCol = isSweep
                ? ColorRgba.Lerp(d.ColorA, iceWhite, 0.42)
                : ColorRgba.Lerp(d.ColorA, d.ColorB, rCol);

            double dotR = Math.Max(0.7, d.CrystalSizePx * 0.28 * scale * (0.65 + 0.65 * r2) * (1.0 - 0.35 * age01));
            Dot halo = new(new Point2(px, py), dotR * 2.3, baseCol.WithAlpha(Math.Clamp(alpha * 0.26 * baseCol.Alpha, 0.0, 1.0)));
            Dot core = new(new Point2(px, py), dotR, ColorRgba.Lerp(baseCol, iceWhite, 0.55 * shimmer).WithAlpha(Math.Clamp(alpha * 0.92 * baseCol.Alpha, 0.0, 1.0)));
            if (drawAbove) { dustAbove.Add(halo); dustAbove.Add(core); }
            else { dustBehind.Add(halo); dustBehind.Add(core); }
        }

        output.DrawDots(DustBehindId, dustBehind.Count == 0 ? ImmutableArray<Dot>.Empty : dustBehind.ToImmutable(), OverlayLayer.BehindText);
        output.DrawDots(DustAboveId, dustAbove.Count == 0 ? ImmutableArray<Dot>.Empty : dustAbove.ToImmutable(), OverlayLayer.AboveText);
        output.DrawInstances(ShardsBehindId, d.DiamondMesh, shardsBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : shardsBehind.ToImmutable());
        output.DrawInstances(ShardsAboveId, d.HexFrostMesh, shardsAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : shardsAbove.ToImmutable());
    }

    private static void EmitEmpty(VisualOutput output, AuroraFrostMotesData d)
    {
        output.DrawDots(DustBehindId, ImmutableArray<Dot>.Empty, OverlayLayer.BehindText);
        output.DrawDots(DustAboveId, ImmutableArray<Dot>.Empty, OverlayLayer.AboveText);
        output.DrawInstances(ShardsBehindId, d.DiamondMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(ShardsAboveId, d.HexFrostMesh, ImmutableArray<Affine2>.Empty);
    }

    private static Mesh2D BuildDiamondMesh(ColorRgba col)
    {
        ColorRgba core = ColorRgba.Lerp(col, ColorRgba.White, 0.55).WithAlpha(0.95);
        ColorRgba edge = col.WithAlpha(0.75);
        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(0.0, 0.0), new Vector2(0.5, 0.5), core),
            new Vertex2(new Vector2(0.0, -0.78), new Vector2(0.5, 0.0), edge),
            new Vertex2(new Vector2(0.46, 0.0), new Vector2(1.0, 0.5), edge),
            new Vertex2(new Vector2(0.0, 0.78), new Vector2(0.5, 1.0), edge),
            new Vertex2(new Vector2(-0.46, 0.0), new Vector2(0.0, 0.5), edge));
        var indices = ImmutableArray.Create(0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 1);
        return new Mesh2D(verts, indices);
    }

    private static Mesh2D BuildHexFrostMesh(ColorRgba col)
    {
        ColorRgba core = ColorRgba.Lerp(col, ColorRgba.White, 0.45).WithAlpha(0.92);
        ColorRgba tip = col.WithAlpha(0.70);
        var verts = ImmutableArray.CreateBuilder<Vertex2>(7);
        var indices = ImmutableArray.CreateBuilder<int>(18);
        verts.Add(new Vertex2(Vector2.Zero, new Vector2(0.5, 0.5), core));
        for (int k = 0; k < 6; k++)
        {
            double ang = k * Math.PI / 3.0;
            double rad = (k & 1) == 0 ? 0.68 : 0.44;
            double x = Math.Cos(ang) * rad;
            double y = Math.Sin(ang) * rad;
            verts.Add(new Vertex2(new Vector2(x, y), new Vector2(0.5 + x * 0.5, 0.5 + y * 0.5), tip));
        }
        for (int k = 0; k < 6; k++)
        {
            indices.Add(0);
            indices.Add(1 + k);
            indices.Add(1 + ((k + 1) % 6));
        }
        return new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
    }

    private static long ResolveEndUs(DeclareContext source)
    {
        long endUs = Math.Max(1L, source.ProjectDurationUs ?? 1L);
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
            if (tokens[i].TimeRange is { IsValid: true } r) endUs = Math.Max(endUs, r.EndUs);
        return endUs;
    }

    private static LineGeometrySample? FindLineGeometry(ImmutableArray<LineGeometrySample> lines, BindingId bindingId)
    {
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Target.BindingId == bindingId) return lines[i];
        return null;
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Continuous cont)
        {
            h ^= cont.SequenceStartingAt1 * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)cont.EpisodeStartUs) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
