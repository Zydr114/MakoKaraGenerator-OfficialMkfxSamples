using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record ContourFlameIgnitionData(
    double FlameHeightPx,
    double EmberIntensity,
    double SparkDensity,
    ColorRgba CoreColor,
    ColorRgba TipColor,
    MaterialResource EmberMaterial,
    FloatSlot EmberIntensitySlot,
    ImmutableArray<GlowValue> GlowTable) : PreparedEffect;

public sealed class ContourFlameIgnition
    : IPureKaraokeEffect<ContourFlameIgnitionData>,
      IPureVisualEffect<ContourFlameIgnitionData>
{
    private const int GlowSteps = 32;
    private static readonly OutputId FlameBackOut = new("flameBack");
    private static readonly OutputId FlameCoreOut = new("flameCore");
    private static readonly OutputId FlameMeshOut = new("flameMesh");
    private static readonly OutputId EmberDotsOut = new("emberDots");
    private static readonly EmitterId FlameSweepEmitter = new("flameSweep");
    private static readonly EmitterId ContourFireEmitter = new("contourFire");
    private static readonly EmitterId EmberSparkEmitter = new("emberSparks");

    public ContourFlameIgnitionData Declare(DeclareContext source)
    {
        double flameHeightPx = source.Parameters.GetNumber("flameHeightPx");
        double emberIntensity = source.Parameters.GetNumber("emberIntensity");
        double sparkDensity = source.Parameters.GetNumber("sparkDensity");
        ColorRgba coreColor = source.Parameters.GetColor("coreColor");
        ColorRgba tipColor = source.Parameters.GetColor("tipColor");

        ParameterValues matParams = new([new("emberIntensity", new ParameterValue.Number(emberIntensity))]);
        MaterialResource emberMaterial = source.Resources.Material("ember-tint", matParams);
        FloatSlot emberSlot = emberMaterial.Float("paint", "emberIntensity");

        var glowBuilder = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double t = i / (double)GlowSteps;
            glowBuilder.Add(new GlowValue(
                new ColorRgba(1.0, 0.45, 0.10, 1.0),
                Math.Clamp(0.40 * t, 0.0, 1.0),
                4.0 + 4.5 * t,
                spreadPx: 0.0));
        }
        ImmutableArray<GlowValue> glowTable = glowBuilder.MoveToImmutable();

        TimeRange fullRange = new(0, source.ProjectDurationUs ?? 60_000_000L);
        double rateScale = Math.Clamp(sparkDensity, 0.3, 2.0);
        RateTrack sweepFireRate = new([new RateSegment(fullRange, 125.0 * rateScale, 125.0 * rateScale)], [fullRange]);
        RateTrack contourFireRate = new([new RateSegment(fullRange, 85.0 * rateScale, 85.0 * rateScale)], [fullRange]);
        RateTrack emberRate = new([new RateSegment(fullRange, 60.0 * rateScale, 60.0 * rateScale)], [fullRange]);

        ParticleSpec sweepFlameSpec = new()
        {
            LifetimeUs = 520_000L,
            SizePx = 7.0,
            Color = coreColor,
            SeedStreamKey = "flameSweep",
            SpreadPx = 2.0,
            Velocity = new Vector2(0.0, -8.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -18.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.3, Curves.LinearCurve),
            },
        };

        ParticleSpec contourFlameSpec = new()
        {
            LifetimeUs = 460_000L,
            SizePx = 5.5,
            Color = tipColor,
            SeedStreamKey = "contourFire",
            SpreadPx = 1.5,
            Velocity = new Vector2(0.0, -6.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -14.0),
                Opacity = new ParticleAgeCurve(0.9, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        ParticleSpec emberSparkSpec = new()
        {
            LifetimeUs = 920_000L,
            SizePx = 4.2,
            Color = coreColor,
            SeedStreamKey = "emberSparks",
            SpreadPx = 4.5,
            Velocity = new Vector2(0.0, -88.0),
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -48.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.2, Curves.LinearCurve),
            },
        };

        CursorEmissionPlan sweepPlan = new(FlameSweepEmitter, sweepFireRate, sweepFlameSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.SweepInk(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        CursorEmissionPlan contourPlan = new(ContourFireEmitter, contourFireRate, contourFlameSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.FollowTarget,
            HoldLastAnchor = true,
        };

        CursorEmissionPlan sparkPlan = new(EmberSparkEmitter, emberRate, emberSparkSpec, CursorAnchorMode.AdvanceCenter, BridgePolicy.Jump)
        {
            Source = EmitterSource.GlyphOutline(),
            Attachment = Attachment.DetachAtBirth,
        };

        return new ContourFlameIgnitionData(
            flameHeightPx,
            emberIntensity,
            sparkDensity,
            coreColor,
            tipColor,
            emberMaterial,
            emberSlot,
            glowTable)
        {
            Particles = new ParticleSchedule([sweepPlan, contourPlan, sparkPlan], []),
            VisualOutputs =
            [
                new VisualOutputDeclaration(FlameBackOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText),
                new VisualOutputDeclaration(FlameCoreOut, VisualPrimitiveKind.Segments, OverlayLayer.AboveText),
                new VisualOutputDeclaration(FlameMeshOut, VisualPrimitiveKind.Mesh2D, VisualLayer.Foreground, 12000),
                new VisualOutputDeclaration(EmberDotsOut, VisualPrimitiveKind.Dots, OverlayLayer.AboveText),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, ContourFlameIgnitionData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var loads = frame.LineLoads;

        for (int l = 0; l < loads.Length; l++)
        {
            var load = loads[l];
            BindingId bindingId = load.Line.BindingId;

            if (load.Phase == TextLinePhase.ExitReplica)
            {
                double exitU = Math.Clamp(load.ExitProgress, 0.0, 1.0);
                double fade = Math.Clamp(1.0 - Curves.EaseOut(exitU), 0.0, 1.0);
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (tokens[i].BindingId != bindingId)
                        continue;
                    output.MultiplyOpacity(tokens[i].WithRuby, fade);
                }
                continue;
            }

            var units = frame.Text.Select().InLoad(bindingId).BaseOnly().WithInk().IndependentOnly().InVisualOrder();

            for (int i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (token.BindingId != bindingId)
                    continue;

                double ignitionHeat = 0.0;
                double burnedRatio = 0.0;
                int sampledUnits = 0;

                for (int uIdx = 0; uIdx < units.Length; uIdx++)
                {
                    var unit = units[uIdx];
                    if (!BelongsToToken(unit, token.TokenId))
                        continue;

                    if (!frame.Shapes.TryGetOutline(unit, out var outline) || outline is null || outline.TotalLength <= 0.0)
                        continue;

                    var sweep = frame.Sweep.Get(unit.Target);
                    if (!sweep.IsAvailable)
                        continue;

                    sampledUnits++;
                    var spans = sweep.GetInkSpans(unit);
                    if (spans.Length > 0)
                        ignitionHeat = Math.Max(ignitionHeat, Math.Min(1.0, 0.5 + 0.25 * spans.Length));

                    int ignitedSamples = 0;
                    int activeFrontierSamples = 0;
                    int totalSamples = 0;
                    var contours = outline.Contours;
                    for (int c = 0; c < contours.Length; c++)
                    {
                        var contour = contours[c];
                        if (contour.Length <= 0.0)
                            continue;
                        const int steps = 8;
                        for (int s = 0; s < steps; s++)
                        {
                            Point2 pt = contour.Sample(s / (double)steps).Position;
                            totalSamples++;
                            if (sweep.TryAge(pt, out long ageUs))
                            {
                                if (ageUs >= 0)
                                    ignitedSamples++;
                                if (ageUs >= -60_000L && ageUs <= 420_000L)
                                    activeFrontierSamples++;
                            }
                        }
                    }

                    if (totalSamples > 0)
                    {
                        burnedRatio += ignitedSamples / (double)totalSamples;
                        double frontierRatio = activeFrontierSamples / (double)totalSamples;
                        ignitionHeat = Math.Max(ignitionHeat, Math.Clamp(frontierRatio * 2.2, 0.0, 1.0));
                    }
                }

                if (sampledUnits > 0)
                    burnedRatio /= sampledUnits;

                if (token.Performance.IsCurrent || token.Performance.IsSung || burnedRatio > 0.02)
                {
                    double layerOpacity = Math.Clamp((0.35 + 0.65 * ignitionHeat) * data.EmberIntensity, 0.0, 0.92);
                    var layer = output.AddMaterialLayer(token.WithRuby, TextState.Sung, MaterialPart.Fill, data.EmberMaterial, BlendMode.Screen, layerOpacity);
                    output.SetLayerBlendMode(layer, BlendMode.Screen);
                    output.SetLayerOpacity(layer, layerOpacity);
                    layer.Set(data.EmberIntensitySlot, Math.Clamp(0.45 + 0.55 * ignitionHeat, 0.0, 1.0));

                    double glowWeight = Math.Clamp(0.25 + 0.75 * ignitionHeat, 0.0, 1.0);
                    int bucket = Math.Clamp((int)Math.Round(glowWeight * GlowSteps), 1, GlowSteps);
                    output.AddGlow(token.WithRuby, TextState.Both, data.GlowTable[bucket], glowWeight * 0.7);
                }
            }
        }
    }

    public void EvaluateVisuals(in VisualFrame frame, ContourFlameIgnitionData data, VisualOutput output)
    {
        var backSegs = ImmutableArray.CreateBuilder<Segment>();
        var coreSegs = ImmutableArray.CreateBuilder<Segment>();
        var dots = ImmutableArray.CreateBuilder<Dot>();
        var meshVerts = ImmutableArray.CreateBuilder<Vertex2>();
        var meshIndices = ImmutableArray.CreateBuilder<int>();

        double timeSec = frame.TimeUs / 1_000_000.0;
        var alive = frame.Particles.Alive;
        const int maxMeshTongues = 350;
        int meshTongues = 0;

        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            if (p.Rendering != ParticleRenderMode.Custom)
                continue;

            double life = p.DeathUs > p.BirthUs ? (p.DeathUs - p.BirthUs) : 1.0;
            double age = Math.Clamp((frame.TimeUs - p.BirthUs) / life, 0.0, 1.0);
            double env = Math.Sin(age * Math.PI);

            // Fade flames smoothly when the owning line enters ExitReplica
            if (p.Source.BindingId != default)
            {
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(p.Source.BindingId);
                if (pres?.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
                {
                    double exitFade = Math.Clamp(1.0 - (frame.TimeUs - hideUs) / 550_000.0, 0.0, 1.0);
                    env *= exitFade;
                }
            }

            if (env <= 0.02)
                continue;

            ulong seq = p.Id.Origin is ParticleOrigin.Continuous c ? (ulong)c.SequenceStartingAt1 : (ulong)i;
            ulong seed = seq ^ ((ulong)p.BirthUs * 0x9E3779B97F4A7C15UL);

            if (p.Id.EmitterId == EmberSparkEmitter)
            {
                double r1 = frame.Random.GetUnitDouble("sparkPhase", seed);
                double r2 = frame.Random.GetUnitDouble("sparkSize", seed);
                double swayX = Math.Sin(timeSec * 8.5 + r1 * 6.283185) * (10.0 * age);
                Point2 pos = new(p.Position.X + swayX, p.Position.Y);
                double radius = (1.1 + 1.8 * r2) * (1.0 - 0.55 * age);
                ColorRgba sparkCol = new(
                    Lerp(data.CoreColor.Red, data.TipColor.Red, age),
                    Lerp(data.CoreColor.Green, data.TipColor.Green, age),
                    Lerp(data.CoreColor.Blue, data.TipColor.Blue, age),
                    Math.Clamp(env * 0.95, 0.0, 1.0));
                dots.Add(new Dot(pos, radius, sparkCol));
                continue;
            }

            bool isSweepHot = p.Id.EmitterId == FlameSweepEmitter;
            double randH = frame.Random.GetUnitDouble("flameH", seed);
            double randPhase = frame.Random.GetUnitDouble("flameP", seed) * Math.PI * 2.0;
            double randLean = (frame.Random.GetUnitDouble("flameL", seed) - 0.5) * 10.0;

            double height = data.FlameHeightPx * (isSweepHot ? 0.85 : 0.58) * (0.65 + 0.55 * randH) * (0.45 + 0.65 * env);
            double baseW = isSweepHot ? 6.8 : 5.0;

            Point2 p0 = p.Position;
            Point2 p1 = ComputeFlamePoint(p0, height, 0.25, timeSec, randPhase, randLean, env);
            Point2 p2 = ComputeFlamePoint(p0, height, 0.52, timeSec, randPhase, randLean, env);
            Point2 p3 = ComputeFlamePoint(p0, height, 0.78, timeSec, randPhase, randLean, env);
            Point2 p4 = ComputeFlamePoint(p0, height, 1.00, timeSec, randPhase, randLean, env);

            // Back layer: crimson -> orange-red outer flame body (keeps text crisp!)
            double backAlpha = Math.Clamp(0.62 * env, 0.0, 1.0);
            ColorRgba redBase = new(data.TipColor.Red, Math.Max(0.15, data.TipColor.Green * 0.65), data.TipColor.Blue, backAlpha);
            ColorRgba orangeMid = new(1.0, 0.48, 0.06, backAlpha * 0.9);
            ColorRgba crimsonTip = new(data.TipColor.Red, data.TipColor.Green * 0.35, data.TipColor.Blue, backAlpha * 0.45);

            backSegs.Add(new Segment(p0, p1, baseW, orangeMid));
            backSegs.Add(new Segment(p1, p2, baseW * 0.75, redBase));
            backSegs.Add(new Segment(p2, p3, baseW * 0.48, redBase));
            backSegs.Add(new Segment(p3, p4, baseW * 0.22, crimsonTip));

            // Above-text layer: crisp golden-amber & white-yellow core flame licks
            if (isSweepHot || randH > 0.35)
            {
                double coreAlpha = Math.Clamp((isSweepHot ? 0.85 : 0.55) * env, 0.0, 1.0);
                ColorRgba goldCol = new(1.0, 0.68, 0.14, coreAlpha * 0.85);
                ColorRgba whiteHot = new(data.CoreColor.Red, data.CoreColor.Green, data.CoreColor.Blue, coreAlpha);
                coreSegs.Add(new Segment(p0, p1, 2.2, whiteHot));
                coreSegs.Add(new Segment(p1, p2, 1.5, goldCol));
                if (isSweepHot)
                    coreSegs.Add(new Segment(p2, p3, 0.9, new ColorRgba(1.0, 0.45, 0.08, coreAlpha * 0.55)));
            }

            // Foreground translucent tapered heat-aura triangles (uses visuals.mesh2d + visuals.layers.extended)
            if (isSweepHot && meshTongues < maxMeshTongues && height > 4.0)
            {
                meshTongues++;
                int baseV = meshVerts.Count;
                double halfW = 3.6 * env;
                ColorRgba baseTint = new(1.0, 0.78, 0.24, Math.Clamp(0.28 * env, 0.0, 1.0));
                ColorRgba tipTint = new(data.TipColor.Red, data.TipColor.Green * 0.5, data.TipColor.Blue, 0.0);

                meshVerts.Add(new Vertex2(new Vector2(p0.X - halfW, p0.Y), new Vector2(0.0, 1.0), baseTint));
                meshVerts.Add(new Vertex2(new Vector2(p0.X + halfW, p0.Y), new Vector2(1.0, 1.0), baseTint));
                meshVerts.Add(new Vertex2(new Vector2(p3.X, p3.Y), new Vector2(0.5, 0.0), tipTint));
                meshIndices.Add(baseV);
                meshIndices.Add(baseV + 1);
                meshIndices.Add(baseV + 2);
            }
        }

        Mesh2D flameMesh = meshVerts.Count > 0
            ? new Mesh2D(meshVerts.ToImmutable(), meshIndices.ToImmutable())
            : new Mesh2D(ImmutableArray<Vertex2>.Empty, ImmutableArray<int>.Empty);

        output.DrawSegments(FlameBackOut, backSegs.Count == 0 ? ImmutableArray<Segment>.Empty : backSegs.ToImmutable(), OverlayLayer.BehindText);
        output.DrawSegments(FlameCoreOut, coreSegs.Count == 0 ? ImmutableArray<Segment>.Empty : coreSegs.ToImmutable(), OverlayLayer.AboveText);
        output.DrawMesh2D(FlameMeshOut, flameMesh);
        output.DrawDots(EmberDotsOut, dots.Count == 0 ? ImmutableArray<Dot>.Empty : dots.ToImmutable(), OverlayLayer.AboveText);
    }

    private static Point2 ComputeFlamePoint(Point2 origin, double height, double frac, double timeSec, double phase, double lean, double env)
    {
        double curl = (Math.Sin(timeSec * 13.5 + phase + frac * 3.8) + 0.5 * Math.Cos(timeSec * 21.0 + phase * 1.6 - frac * 5.0))
            * (8.5 * frac * (0.45 + 0.55 * env));
        return new Point2(origin.X + lean * frac + curl, origin.Y - height * frac);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0.0, 1.0);

    private static bool BelongsToToken(TextClusterGeometrySample unit, TokenId tokenId)
    {
        var owners = unit.OwnerTokens;
        for (int i = 0; i < owners.Length; i++)
        {
            if (owners[i] == tokenId)
                return true;
        }
        return false;
    }
}
