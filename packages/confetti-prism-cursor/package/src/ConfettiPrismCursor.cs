using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ConfettiPrismData(
    Mesh2D TriMesh,
    Mesh2D DiamondMesh,
    Mesh2D StripMesh,
    double SizePx,
    double SpinSpeed,
    int LayerMode) : PreparedEffect;

public sealed class ConfettiPrismCursor : IPureKaraokeEffect<ConfettiPrismData>, IPureVisualEffect<ConfettiPrismData>
{
    private const int LayerAbove = 0;
    private const int LayerBehind = 1;
    private const int LayerMixed = 2;
    private const int MaxBatchVertices = 8192;
    private const double RefBoxHeightPx = 56.0;

    private static readonly EmitterId CursorId = new("cursor-confetti");
    private static readonly EmitterId BurstId = new("token-confetti");

    private static readonly OutputId TriBehindId = new("tri-behind");
    private static readonly OutputId TriAboveId = new("tri-above");
    private static readonly OutputId DiaBehindId = new("dia-behind");
    private static readonly OutputId DiaAboveId = new("dia-above");
    private static readonly OutputId StripBehindId = new("strip-behind");
    private static readonly OutputId StripAboveId = new("strip-above");

    public ConfettiPrismData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        long endUs = ResolveEndUs(source);

        double rate = Math.Clamp(p.GetNumber("rate"), 4.0, 80.0);
        int burstCount = Math.Clamp((int)p.GetInteger("burstCount"), 0, 16);
        double sizePx = Math.Clamp(p.GetNumber("sizePx"), 4.0, 32.0);
        double spinSpeed = Math.Clamp(p.GetNumber("spinSpeed"), 0.5, 8.0);
        ColorRgba colorA = p.GetColor("colorA");
        ColorRgba colorB = p.GetColor("colorB");
        ColorRgba colorC = p.GetColor("colorC");

        string layerEnum = p.GetEnum("layer");
        int layerMode = string.Equals(layerEnum, "behind", StringComparison.Ordinal)
            ? LayerBehind
            : string.Equals(layerEnum, "above", StringComparison.Ordinal)
                ? LayerAbove
                : LayerMixed;

        var fullRange = new TimeRange(0, endUs);
        var cursorSpec = new ParticleSpec
        {
            LifetimeUs = 980_000L,
            SizePx = sizePx,
            Color = colorA,
            SpreadPx = 0.0,
            TrailDurationUs = 0,
            Velocity = Vector2.Zero,
            Rendering = ParticleRenderMode.Custom,
            Layer = layerMode == LayerBehind ? OverlayLayer.BehindText : OverlayLayer.AboveText,
            SeedStreamKey = "confetti-cursor",
            Motion = ParticleMotion.ConstantVelocity,
        };

        var cursorPlan = new CursorEmissionPlan(
            CursorId,
            new RateTrack([new RateSegment(fullRange, rate, rate)], [fullRange]),
            cursorSpec,
            CursorAnchorMode.AdvanceCenter,
            BridgePolicy.Jump);

        var loadRange = new TimeRange(0, endUs + 1_500_000L);
        var loads = source.Indexes.Presentations.GetRange(loadRange, new SourceFilter.Project());
        var selector = new TimelineSelector(TimelineEventKind.TokenStarted, new TimelineScope.Project());
        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>();

        if (burstCount > 0)
        {
            var burstSpec = cursorSpec with { LifetimeUs = 1_100_000L, SeedStreamKey = "confetti-burst" };
            int evCount = source.Timeline.Count(selector);
            for (int i = 0; i < evCount; i++)
            {
                if (source.Timeline.Nth(selector, i) is TokenStarted ev && HasActivePresentationLoad(loads, ev.LineId, ev.TimeUs))
                    burstRows.Add(new BurstEventRow(ev.EventId, burstCount, new BurstAnchor.SourceToken(ev.TokenId), burstSpec));
            }
        }

        var burstPlan = new EventBurstPlan(BurstId, selector, burstRows.ToImmutable());

        return new ConfettiPrismData(
            BuildTriangleMesh(colorA),
            BuildDiamondMesh(colorB),
            BuildStripMesh(colorC),
            sizePx,
            spinSpeed,
            layerMode)
        {
            Particles = new ParticleSchedule([cursorPlan], [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(TriBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(TriAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
                new VisualOutputDeclaration(DiaBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(DiaAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
                new VisualOutputDeclaration(StripBehindId, VisualPrimitiveKind.Instances, VisualLayer.BehindText, MaxBatchVertices),
                new VisualOutputDeclaration(StripAboveId, VisualPrimitiveKind.Instances, VisualLayer.AboveText, MaxBatchVertices),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ConfettiPrismData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, ConfettiPrismData d, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var lines = frame.FinalGeometry.Lines;
        if (alive.Length == 0 || lines.Length == 0)
        {
            EmitEmpty(output, d);
            return;
        }

        var triBehind = ImmutableArray.CreateBuilder<Affine2>();
        var triAbove = ImmutableArray.CreateBuilder<Affine2>();
        var diaBehind = ImmutableArray.CreateBuilder<Affine2>();
        var diaAbove = ImmutableArray.CreateBuilder<Affine2>();
        var stripBehind = ImmutableArray.CreateBuilder<Affine2>();
        var stripAbove = ImmutableArray.CreateBuilder<Affine2>();
        long now = frame.TimeUs;

        for (int i = 0; i < alive.Length; i++)
        {
            var particle = alive[i];
            bool isBurst = particle.Id.EmitterId == BurstId;
            if (!isBurst && particle.Id.EmitterId != CursorId) continue;

            long ageUs = now - particle.BirthUs;
            if (ageUs < 0L) continue;

            long life = Math.Max(1L, particle.DeathUs - particle.BirthUs);
            double age01 = Math.Clamp(ageUs / (double)life, 0.0, 1.0);
            if (age01 <= 0.0 || age01 >= 0.98) continue;

            double scale = 1.0;
            LineGeometrySample? lineGeom = FindLineGeometry(lines, particle.Source.BindingId);
            if (lineGeom is not null)
            {
                Rect2 box = lineGeom.BaseGeometry.InkBounds is { Width: > 1.0, Height: > 1.0 } ink ? ink : lineGeom.BaseGeometry.AdvanceBounds;
                Vector2 downVec = lineGeom.BaseGeometry.MapVectorAt(box.Center, new Vector2(0.0, Math.Max(8.0, box.Height)));
                double worldBoxH = Math.Max(8.0, Math.Sqrt(downVec.X * downVec.X + downVec.Y * downVec.Y));
                scale = Math.Clamp(worldBoxH / RefBoxHeightPx, 0.4, 6.0);
            }

            double ageSec = ageUs / 1_000_000.0;
            ulong seed = ComputeParticleSeed(particle);
            double r1 = frame.Random.GetUnitDouble("r1", seed);
            double r2 = frame.Random.GetUnitDouble("r2", seed);
            double r3 = frame.Random.GetUnitDouble("r3", seed);
            double r4 = frame.Random.GetUnitDouble("r4", seed);
            double rLayer = frame.Random.GetUnitDouble("layer", seed);

            double launchAngle = isBurst
                ? (r1 * Math.PI * 2.0)
                : (Math.PI * (0.72 + 0.56 * (r1 - 0.5)));
            double speed = (isBurst ? 135.0 : 95.0) * (0.65 + 0.70 * r2) * scale;
            const double drag = 2.1;
            double dragFactor = (1.0 - Math.Exp(-drag * ageSec)) / drag;
            double gravity = 155.0 * scale;

            double x = particle.Birth.BirthPosition.X + Math.Cos(launchAngle) * speed * dragFactor + Math.Sin(ageSec * 4.2 + r3 * 6.0) * 8.0 * scale;
            double y = particle.Birth.BirthPosition.Y + (r3 - 0.5) * 30.0 * scale + Math.Sin(launchAngle) * speed * dragFactor + 0.5 * gravity * ageSec * ageSec;

            double popScale = Curves.EaseOut(Math.Clamp(age01 / 0.14, 0.0, 1.0));
            double shrinkScale = age01 <= 0.62 ? 1.0 : Math.Max(0.0, 1.0 - Ease.InQuad(Math.Clamp((age01 - 0.62) / 0.36, 0.0, 1.0)));
            double s = d.SizePx * scale * (0.75 + 0.45 * r4) * popScale * shrinkScale;
            if (s <= 1.1) continue;

            double tumble = Math.Max(0.22, Math.Abs(Math.Cos(r4 * Math.PI + ageSec * d.SpinSpeed * Math.PI * 2.0)));
            double angle = r3 * Math.PI * 2.0 + ageSec * (r2 < 0.5 ? -4.2 : 4.2);

            double c = Math.Cos(angle);
            double sn = Math.Sin(angle);
            double sx = s;
            double sy = Math.Max(0.8, s * tumble);
            Affine2 mat = new(c * sx, sn * sx, -sn * sy, c * sy, x, y);

            bool drawAbove = d.LayerMode == LayerAbove || (d.LayerMode == LayerMixed && rLayer >= 0.42);
            int kind = (int)(seed % 3UL);
            if (kind == 0)
            {
                if (drawAbove) triAbove.Add(mat); else triBehind.Add(mat);
            }
            else if (kind == 1)
            {
                if (drawAbove) diaAbove.Add(mat); else diaBehind.Add(mat);
            }
            else
            {
                if (drawAbove) stripAbove.Add(mat); else stripBehind.Add(mat);
            }
        }

        output.DrawInstances(TriBehindId, d.TriMesh, triBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : triBehind.ToImmutable());
        output.DrawInstances(TriAboveId, d.TriMesh, triAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : triAbove.ToImmutable());
        output.DrawInstances(DiaBehindId, d.DiamondMesh, diaBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : diaBehind.ToImmutable());
        output.DrawInstances(DiaAboveId, d.DiamondMesh, diaAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : diaAbove.ToImmutable());
        output.DrawInstances(StripBehindId, d.StripMesh, stripBehind.Count == 0 ? ImmutableArray<Affine2>.Empty : stripBehind.ToImmutable());
        output.DrawInstances(StripAboveId, d.StripMesh, stripAbove.Count == 0 ? ImmutableArray<Affine2>.Empty : stripAbove.ToImmutable());
    }

    private static void EmitEmpty(VisualOutput output, ConfettiPrismData d)
    {
        output.DrawInstances(TriBehindId, d.TriMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(TriAboveId, d.TriMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(DiaBehindId, d.DiamondMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(DiaAboveId, d.DiamondMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(StripBehindId, d.StripMesh, ImmutableArray<Affine2>.Empty);
        output.DrawInstances(StripAboveId, d.StripMesh, ImmutableArray<Affine2>.Empty);
    }

    private static Mesh2D BuildTriangleMesh(ColorRgba col)
    {
        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(0.0, -0.58), new Vector2(0.5, 0.0), col),
            new Vertex2(new Vector2(0.52, 0.42), new Vector2(1.0, 1.0), col),
            new Vertex2(new Vector2(-0.52, 0.42), new Vector2(0.0, 1.0), col));
        var idx = ImmutableArray.Create(0, 1, 2);
        return new Mesh2D(verts, idx);
    }

    private static Mesh2D BuildDiamondMesh(ColorRgba col)
    {
        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(0.0, -0.55), new Vector2(0.5, 0.0), col),
            new Vertex2(new Vector2(0.42, 0.0), new Vector2(1.0, 0.5), col),
            new Vertex2(new Vector2(0.0, 0.55), new Vector2(0.5, 1.0), col),
            new Vertex2(new Vector2(-0.42, 0.0), new Vector2(0.0, 0.5), col));
        var idx = ImmutableArray.Create(0, 1, 2, 0, 2, 3);
        return new Mesh2D(verts, idx);
    }

    private static Mesh2D BuildStripMesh(ColorRgba col)
    {
        var verts = ImmutableArray.Create(
            new Vertex2(new Vector2(-0.22, -0.62), new Vector2(0.0, 0.0), col),
            new Vertex2(new Vector2(0.22, -0.62), new Vector2(1.0, 0.0), col),
            new Vertex2(new Vector2(0.22, 0.62), new Vector2(1.0, 1.0), col),
            new Vertex2(new Vector2(-0.22, 0.62), new Vector2(0.0, 1.0), col));
        var idx = ImmutableArray.Create(0, 1, 2, 0, 2, 3);
        return new Mesh2D(verts, idx);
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

    private static bool HasActivePresentationLoad(ImmutableArray<SourcePresentationLoad> loads, LineId lineId, long timeUs)
    {
        for (int i = 0; i < loads.Length; i++)
            if (loads[i].Binding.LineId == lineId && loads[i].Contains(timeUs)) return true;
        return false;
    }

    private static ulong ComputeParticleSeed(ParticleView particle)
    {
        ulong h = unchecked((ulong)particle.BirthUs) ^ 0x9E3779B97F4A7C15UL;
        if (particle.Id.Origin is ParticleOrigin.Continuous cont)
        {
            h ^= cont.SequenceStartingAt1 * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)cont.EpisodeStartUs) * 0x94D049BB133111EBUL;
        }
        else if (particle.Id.Origin is ParticleOrigin.Burst burst)
        {
            h ^= unchecked((ulong)burst.ParticleOrdinal) * 0xBF58476D1CE4E5B9UL;
            h ^= unchecked((ulong)burst.PlanOrdinal) * 0x94D049BB133111EBUL;
        }
        h ^= h >> 30; h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27; h *= 0x94D049BB133111EBUL;
        h ^= h >> 31;
        return h;
    }
}
