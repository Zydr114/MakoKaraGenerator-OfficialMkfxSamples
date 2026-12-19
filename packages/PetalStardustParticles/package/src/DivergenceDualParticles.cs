using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct PerformerParticleMeta(
    int Mode, // 0 = sakura petal, 1 = prism shard, 2 = dual chorus
    ColorRgba Primary,
    ColorRgba Secondary);

public sealed record DivergenceDualParticlesData(
    SpriteHandle PetalSprite,
    SpriteHandle ShardSprite,
    double BaseSizePx,
    bool DualChorusBlend,
    bool ShowTrails,
    ColorRgba PrimaryFallback,
    ColorRgba SecondaryFallback,
    ImmutableDictionary<LineId, PerformerParticleMeta> LineMetas,
    ImmutableDictionary<TokenId, PerformerParticleMeta> TokenMetas) : PreparedEffect;

public sealed class DivergenceDualParticles : IPureVisualEffect<DivergenceDualParticlesData>
{
    private static readonly EmitterId CursorEmitterId = new("cursor");
    private static readonly EmitterId BurstEmitterId = new("burst");
    private static readonly OutputId SpritesOut = new("sprites");
    private static readonly OutputId TrailsOut = new("trails");

    public DivergenceDualParticlesData Declare(DeclareContext source)
    {
        SpriteHandle petal = source.Resources.GetSprite("sakura-petal", "large");
        SpriteHandle shard = source.Resources.GetSprite("prism-shard", "large");

        ColorRgba primaryFb = source.Parameters.GetColor("primaryFallback");
        ColorRgba secondaryFb = source.Parameters.GetColor("secondaryFallback");
        int burstCount = (int)Math.Clamp(source.Parameters.GetInteger("burstCount"), 1L, 20L);
        double cursorRate = Math.Clamp(source.Parameters.GetNumber("cursorRate"), 0.0, 80.0);
        double baseSizePx = Math.Clamp(source.Parameters.GetNumber("particleSizePx"), 8.0, 72.0);
        bool dualChorus = source.Parameters.GetBoolean("dualChorusBlend");
        bool showTrails = source.Parameters.GetBoolean("showTrails");

        var performerOrder = ImmutableDictionary.CreateBuilder<PerformerId, int>();
        var performers = source.Content.Performers;
        for (int i = 0; i < performers.Length; i++)
        {
            if (!performerOrder.ContainsKey(performers[i].Id))
                performerOrder.Add(performers[i].Id, performers[i].SourceOrder);
        }
        var orderMap = performerOrder.ToImmutable();

        var lineBuilder = ImmutableDictionary.CreateBuilder<LineId, PerformerParticleMeta>();
        var lines = source.Content.Lines;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.HasPerformers)
            {
                var cols = line.PerformerColors;
                ColorRgba p = PerformerPalette.PrimaryOr(cols, primaryFb);
                ColorRgba s = line.IsChorus ? PerformerPalette.Pick(cols, -1, secondaryFb) : p;
                int mode;
                if (line.IsChorus)
                {
                    mode = 2;
                }
                else
                {
                    PerformerId pid = line.PerformerIds[0];
                    int ord = orderMap.ContainsKey(pid) ? orderMap[pid] : 0;
                    mode = (ord & 1) == 0 ? 0 : 1;
                }
                lineBuilder[line.Id] = new PerformerParticleMeta(mode, p, s);
            }
            else
            {
                int mod = line.SourceOrder % 3;
                if (mod == 0)
                    lineBuilder[line.Id] = new PerformerParticleMeta(0, primaryFb, secondaryFb);
                else if (mod == 1)
                    lineBuilder[line.Id] = new PerformerParticleMeta(1, secondaryFb, primaryFb);
                else
                    lineBuilder[line.Id] = new PerformerParticleMeta(2, primaryFb, secondaryFb);
            }
        }

        var tokenBuilder = ImmutableDictionary.CreateBuilder<TokenId, PerformerParticleMeta>();
        var tokens = source.Content.Tokens;
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.HasExplicitPerformers && token.HasPerformers)
            {
                var cols = token.PerformerColors;
                ColorRgba p = PerformerPalette.PrimaryOr(cols, primaryFb);
                ColorRgba s = token.IsChorus ? PerformerPalette.Pick(cols, -1, secondaryFb) : p;
                int mode;
                if (token.IsChorus)
                {
                    mode = 2;
                }
                else
                {
                    PerformerId pid = token.PerformerIds[0];
                    int ord = orderMap.ContainsKey(pid) ? orderMap[pid] : 0;
                    mode = (ord & 1) == 0 ? 0 : 1;
                }
                tokenBuilder[token.Id] = new PerformerParticleMeta(mode, p, s);
            }
        }

        var lineMetas = lineBuilder.ToImmutable();
        var tokenMetas = tokenBuilder.ToImmutable();

        long durUs = source.ProjectDurationUs ?? 60_000_000L;
        var fullRange = new TimeRange(0, Math.Max(1_000_000L, durUs));

        var cursorSpec = new ParticleSpec
        {
            LifetimeUs = 1_100_000L,
            SizePx = Math.Max(10.0, baseSizePx * 0.62),
            Color = new ColorRgba(1.0, 1.0, 1.0, 0.92),
            SeedStreamKey = "div-cursor",
            SpreadPx = 12.0,
            Velocity = new Vector2(18.0, -34.0),
            TrailDurationUs = showTrails ? 420_000L : 0L,
            Layer = OverlayLayer.BehindText,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(6.0, -14.0),
                Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.18, 0.42, Curves.LinearCurve),
            },
        };

        var continuousPlans = ImmutableArray<CursorEmissionPlan>.Empty;
        if (cursorRate > 0.0)
        {
            continuousPlans =
            [
                new CursorEmissionPlan(
                    CursorEmitterId,
                    new RateTrack([new RateSegment(fullRange, cursorRate, cursorRate)], [fullRange]),
                    cursorSpec,
                    CursorAnchorMode.AdvanceCenter,
                    BridgePolicy.Jump),
            ];
        }

        var burstSelector = new TimelineSelector(TimelineEventKind.TokenStarted);
        var burstEvents = source.Timeline.GetRange(burstSelector, fullRange);
        var rows = ImmutableArray.CreateBuilder<BurstEventRow>(burstEvents.Length);
        for (int i = 0; i < burstEvents.Length; i++)
        {
            if (burstEvents[i] is not TokenStarted started)
                continue;

            var meta = tokenMetas.ContainsKey(started.TokenId)
                ? tokenMetas[started.TokenId]
                : (lineMetas.ContainsKey(started.LineId)
                    ? lineMetas[started.LineId]
                    : new PerformerParticleMeta(0, primaryFb, secondaryFb));

            // Petals drift down-right gently; diamond shards rise up-left briskly
            Vector2 vel = meta.Mode == 1
                ? new Vector2(-22.0, -68.0)
                : (meta.Mode == 0
                    ? new Vector2(30.0, -24.0)
                    : new Vector2(0.0, -52.0));
            Vector2 acc = meta.Mode == 1
                ? new Vector2(-8.0, -12.0)
                : (meta.Mode == 0
                    ? new Vector2(18.0, 56.0)
                    : new Vector2(6.0, 14.0));

            var burstSpec = new ParticleSpec
            {
                LifetimeUs = 1_650_000L,
                SizePx = baseSizePx,
                Color = new ColorRgba(1.0, 1.0, 1.0, 1.0),
                SeedStreamKey = "div-burst",
                SpreadPx = 22.0,
                Velocity = vel,
                TrailDurationUs = 0L,
                Layer = OverlayLayer.BehindText,
                Rendering = ParticleRenderMode.Custom,
                Motion = new ParticleMotion
                {
                    Acceleration = acc,
                    Opacity = new ParticleAgeCurve(1.0, 0.0, Curves.EaseInOutCurve),
                    Size = new ParticleAgeCurve(1.20, 0.58, Curves.EaseOutCurve),
                },
            };

            int count = meta.Mode == 2 ? Math.Min(20, burstCount + 2) : burstCount;
            rows.Add(new BurstEventRow(
                started.EventId,
                count,
                new BurstAnchor.SourceToken(started.TokenId),
                burstSpec));
        }

        var burstPlans = ImmutableArray<EventBurstPlan>.Empty;
        if (rows.Count > 0)
        {
            burstPlans = [new EventBurstPlan(BurstEmitterId, burstSelector, rows.ToImmutable())];
        }

        return new DivergenceDualParticlesData(
            petal,
            shard,
            baseSizePx,
            dualChorus,
            showTrails,
            primaryFb,
            secondaryFb,
            lineMetas,
            tokenMetas)
        {
            Particles = new ParticleSchedule(continuousPlans, burstPlans),
            VisualOutputs =
            [
                new VisualOutputDeclaration(SpritesOut, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
                new VisualOutputDeclaration(TrailsOut, VisualPrimitiveKind.Segments, OverlayLayer.BehindText, VisualResourceKind.None),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, DivergenceDualParticlesData data, TextOutput output) { }

    public void EvaluateVisuals(in VisualFrame frame, DivergenceDualParticlesData data, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        var sprites = ImmutableArray.CreateBuilder<AtlasSprite>();
        var segments = ImmutableArray.CreateBuilder<Segment>();

        long nowUs = frame.TimeUs;
        for (int i = 0; i < alive.Length; i++)
        {
            var p = alive[i];
            double life = Math.Max(1.0, p.DeathUs - p.BirthUs);
            double age = Math.Clamp((nowUs - p.BirthUs) / life, 0.0, 1.0);

            int seq = 0;
            bool isCursor = false;
            LineId? lineId = null;
            TokenId? tokenId = null;

            if (p.Id.Origin is ParticleOrigin.Burst burstOrigin)
            {
                seq = burstOrigin.ParticleOrdinal;
            }
            else if (p.Id.Origin is ParticleOrigin.Continuous contOrigin)
            {
                seq = (int)(contOrigin.SequenceStartingAt1 & 0x7FFF);
                isCursor = true;
            }

            if (p.Source is ParticleSource.Token tokSrc)
            {
                tokenId = tokSrc.Target.TokenId;
                lineId = frame.Content.GetToken(tokSrc.Target.TokenId).LineId;
            }
            else if (p.Source is ParticleSource.Cursor curSrc)
            {
                lineId = curSrc.Identity.LineId;
                tokenId = curSrc.Identity.TokenId;
            }

            PerformerParticleMeta meta;
            if (tokenId is { } tid && data.TokenMetas.ContainsKey(tid))
            {
                meta = data.TokenMetas[tid];
            }
            else if (lineId is { } lid && data.LineMetas.ContainsKey(lid))
            {
                meta = data.LineMetas[lid];
            }
            else
            {
                meta = new PerformerParticleMeta(0, data.PrimaryFallback, data.SecondaryFallback);
            }

            ulong rKey = (ulong)((seq + 1) * 7919 + (int)(p.BirthUs / 1000L));
            double rndA = frame.Random.GetUnitDouble("div-part-a", rKey);
            double rndB = frame.Random.GetUnitDouble("div-part-b", rKey);

            // Spread burst particles radially with wider visible bloom
            Point2 pos = p.Position;
            if (!isCursor)
            {
                double burstAngle = rndA * Math.PI * 2.0;
                double burstSpeed = 58.0 + rndB * 124.0;
                double tSec = (nowUs - p.BirthUs) * 1e-6;
                double sway = Math.Sin(tSec * 4.5 + rndB * 6.2831) * (meta.Mode == 0 ? 22.0 : 10.0);
                pos = new Point2(
                    pos.X + Math.Cos(burstAngle) * burstSpeed * tSec + sway,
                    pos.Y + Math.Sin(burstAngle) * burstSpeed * 0.76 * tSec);
            }

            bool useShard;
            ColorRgba tint;
            if (meta.Mode == 2 && data.DualChorusBlend)
            {
                useShard = (seq & 1) == 1;
                tint = useShard ? meta.Secondary : meta.Primary;
            }
            else if (meta.Mode == 1)
            {
                useShard = true;
                tint = meta.Primary;
            }
            else
            {
                useShard = false;
                tint = meta.Primary;
            }

            // Luminous twinkling alpha
            double twinkle = useShard
                ? (0.72 + 0.28 * Math.Sin((nowUs * 1e-6) * 14.0 + rndA * 18.0))
                : (0.86 + 0.14 * Math.Sin((nowUs * 1e-6) * 5.0 + rndA * 12.0));
            double alpha = Math.Clamp(p.Color.Alpha * twinkle, 0.0, 1.0);
            if (alpha <= 0.02)
                continue;

            // Brighten core slightly so sprites pop on dark cosmic stages
            ColorRgba finalTint = new(
                Math.Clamp(tint.Red * 0.78 + 0.22, 0.0, 1.0),
                Math.Clamp(tint.Green * 0.78 + 0.22, 0.0, 1.0),
                Math.Clamp(tint.Blue * 0.78 + 0.22, 0.0, 1.0),
                alpha);

            double size = Math.Max(8.0, p.SizePx * (0.78 + 0.62 * rndB));
            double spinSpeed = useShard ? (2.2 + rndA * 2.5) : (1.1 + rndA * 1.4);
            double angle = (rndB * Math.PI * 2.0) + (useShard ? 1.0 : -1.0) * spinSpeed * age;

            // Map SVG [0,1]^2 unit square centered at pos with aspect-safe scale
            double sx = Math.Max(0.05, useShard ? size : size * (0.88 + 0.22 * Math.Sin(age * 5.5 + rndA * 6.0)));
            double sy = Math.Max(0.05, size);
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            double a = sx * cos;
            double b = sx * sin;
            double c = -sy * sin;
            double d = sy * cos;
            double tx = pos.X - (a * 0.5 + c * 0.5);
            double ty = pos.Y - (b * 0.5 + d * 0.5);

            sprites.Add(new AtlasSprite(
                useShard ? data.ShardSprite : data.PetalSprite,
                new Affine2(a, b, c, d, tx, ty),
                finalTint));

            // Zero-alloc tapering cursor trails built from Segments
            if (isCursor && data.ShowTrails)
            {
                var trailPts = frame.Particles.GetTrail(p.Id);
                int n = trailPts.Length;
                if (n >= 2)
                {
                    ColorRgba tStart = meta.Primary;
                    ColorRgba tEnd = meta.Secondary;
                    for (int k = 1; k < n; k++)
                    {
                        double frac = k / (double)(n - 1);
                        double segAlpha = Math.Clamp(alpha * frac * 0.88, 0.0, 1.0);
                        double segWidth = Math.Max(1.2, 5.2 * frac * (1.0 - age * 0.45));
                        ColorRgba segCol = meta.Mode == 2
                            ? new ColorRgba(
                                Math.Clamp(tStart.Red + (tEnd.Red - tStart.Red) * frac, 0.0, 1.0),
                                Math.Clamp(tStart.Green + (tEnd.Green - tStart.Green) * frac, 0.0, 1.0),
                                Math.Clamp(tStart.Blue + (tEnd.Blue - tStart.Blue) * frac, 0.0, 1.0),
                                segAlpha)
                            : new ColorRgba(finalTint.Red, finalTint.Green, finalTint.Blue, segAlpha);
                        segments.Add(new Segment(trailPts[k - 1].Position, trailPts[k].Position, segWidth, segCol));
                    }
                }
            }
        }

        output.DrawAtlasSprites(
            SpritesOut,
            sprites.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : sprites.ToImmutable(),
            OverlayLayer.BehindText);

        output.DrawSegments(
            TrailsOut,
            segments.Count == 0 ? ImmutableArray<Segment>.Empty : segments.ToImmutable(),
            OverlayLayer.BehindText);
    }
}
