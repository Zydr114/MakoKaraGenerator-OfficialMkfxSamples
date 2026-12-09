using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SakuraPetalShowerData(
    double MinSizePx,
    double MaxSizePx,
    double SwayAmpPx,
    double SpinSpeedRadPerSec,
    OverlayLayer Layer,
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor,
    SpriteHandle PetalASmall,
    SpriteHandle PetalALarge,
    SpriteHandle PetalBSmall,
    SpriteHandle PetalBLarge,
    ImmutableDictionary<EventId, ulong> EventSeedTable) : PreparedEffect;

public sealed class SakuraPetalShower : IPureKaraokeEffect<SakuraPetalShowerData>, IPureVisualEffect<SakuraPetalShowerData>
{
    private static readonly EmitterId BurstEmitterId = new("petal_burst");
    private static readonly OutputId PetalsOutputId = new("petals");

    public SakuraPetalShowerData Declare(DeclareContext source)
    {
        int petalsPerToken = (int)Math.Clamp(source.Parameters.GetInteger("petalsPerToken"), 1, 16);
        long lifetimeUs = Math.Clamp(source.Parameters.GetDuration("petalLifetime"), 300_000L, 3_000_000L);
        double minSizePx = Math.Clamp(source.Parameters.GetNumber("minSizePx"), 4.0, 64.0);
        double maxSizePx = Math.Max(minSizePx, Math.Clamp(source.Parameters.GetNumber("maxSizePx"), 4.0, 96.0));
        double spreadPx = Math.Clamp(source.Parameters.GetNumber("spreadPx"), 0.0, 80.0);
        double fallSpeedY = source.Parameters.GetNumber("fallSpeedY");
        double windSpeedX = source.Parameters.GetNumber("windSpeedX");
        double gravityY = source.Parameters.GetNumber("gravityY");
        double swayAmpPx = Math.Clamp(source.Parameters.GetNumber("swayAmpPx"), 0.0, 60.0);
        double spinSpeedRad = source.Parameters.GetNumber("spinSpeedDeg") * (Math.PI / 180.0);

        OverlayLayer layer = string.Equals(source.Parameters.GetEnum("layerMode"), "behindText", StringComparison.Ordinal)
            ? OverlayLayer.BehindText
            : OverlayLayer.AboveText;

        ColorRgba primaryColor = source.Parameters.GetColor("primaryColor");
        ColorRgba secondaryColor = source.Parameters.GetColor("secondaryColor");

        SpriteHandle petalASmall = source.Resources.GetSprite("petal-a", "small");
        SpriteHandle petalALarge = source.Resources.GetSprite("petal-a", "large");
        SpriteHandle petalBSmall = source.Resources.GetSprite("petal-b", "small");
        SpriteHandle petalBLarge = source.Resources.GetSprite("petal-b", "large");

        var spec = new ParticleSpec
        {
            LifetimeUs = lifetimeUs,
            SizePx = 0.5 * (minSizePx + maxSizePx),
            Color = primaryColor,
            SeedStreamKey = "sakura",
            SpreadPx = spreadPx,
            Velocity = new Vector2(windSpeedX, fallSpeedY),
            Layer = layer,
            Rendering = ParticleRenderMode.Custom,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(-windSpeedX * 0.15, gravityY),
                Opacity = new ParticleAgeCurve(1.0, 0.0, new CurveValue.ControlPoints([new(0.0, 0.0), new(0.55, 0.12), new(1.0, 1.0)])),
                Size = new ParticleAgeCurve(0.9, 1.1, Curves.EaseOutCurve),
            },
        };

        var rowBuilder = ImmutableArray.CreateBuilder<BurstEventRow>();
        var eventSeedBuilder = ImmutableDictionary.CreateBuilder<EventId, ulong>();
        var events = source.Timeline.Events;
        ulong eventOrdinal = 0;

        for (int i = 0; i < events.Length; i++)
        {
            if (events[i] is TokenStarted started)
            {
                rowBuilder.Add(new BurstEventRow(
                    started.EventId,
                    petalsPerToken,
                    new BurstAnchor.SourceToken(started.TokenId),
                    spec));
                if (!eventSeedBuilder.ContainsKey(started.EventId))
                {
                    eventSeedBuilder.Add(started.EventId, eventOrdinal);
                }
                eventOrdinal++;
            }
        }

        var burstPlan = new EventBurstPlan(
            BurstEmitterId,
            new TimelineSelector(TimelineEventKind.TokenStarted),
            rowBuilder.ToImmutable());

        return new SakuraPetalShowerData(
            minSizePx,
            maxSizePx,
            swayAmpPx,
            spinSpeedRad,
            layer,
            primaryColor,
            secondaryColor,
            petalASmall,
            petalALarge,
            petalBSmall,
            petalBLarge,
            eventSeedBuilder.ToImmutable())
        {
            Particles = new ParticleSchedule(
                ImmutableArray<CursorEmissionPlan>.Empty,
                [burstPlan]),
            VisualOutputs =
            [
                new VisualOutputDeclaration(PetalsOutputId, VisualPrimitiveKind.Sprites, layer, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SakuraPetalShowerData data, TextOutput output)
    {
        // 纯粒子叠加包，不修改文字变换与样式，直接基于最终几何生成并绘制花瓣。
    }

    public void EvaluateVisuals(in VisualFrame frame, SakuraPetalShowerData data, VisualOutput output)
    {
        var alive = frame.Particles.Alive;
        if (alive.Length == 0)
        {
            output.DrawAtlasSprites(PetalsOutputId, ImmutableArray<AtlasSprite>.Empty, data.Layer);
            return;
        }

        var sprites = ImmutableArray.CreateBuilder<AtlasSprite>(alive.Length);

        for (int i = 0; i < alive.Length; i++)
        {
            ParticleView p = alive[i];
            long lifeUs = Math.Max(1L, p.DeathUs - p.BirthUs);
            double ageSec = Math.Max(0.0, (frame.TimeUs - p.BirthUs) / 1_000_000.0);
            double age = Math.Clamp((frame.TimeUs - p.BirthUs) / (double)lifeUs, 0.0, 1.0);

            ulong seedIdx = (ulong)i;
            if (p.Id.Origin is ParticleOrigin.Burst burst)
            {
                ulong evSeed = data.EventSeedTable.ContainsKey(burst.EventId)
                    ? data.EventSeedTable[burst.EventId]
                    : 0UL;
                seedIdx = evSeed * 64UL + (ulong)(uint)burst.ParticleOrdinal;
            }

            double rSize = frame.Random.GetUnitDouble("petal_size", seedIdx);
            double rAngle = frame.Random.GetUnitDouble("petal_angle", seedIdx);
            double rSpin = frame.Random.GetUnitDouble("petal_spin", seedIdx);
            double rSway = frame.Random.GetUnitDouble("petal_sway", seedIdx);
            double rColor = frame.Random.GetUnitDouble("petal_color", seedIdx);
            double rVariant = frame.Random.GetUnitDouble("petal_var", seedIdx);
            double rRadial = frame.Random.GetUnitDouble("petal_rad", seedIdx);
            double rDelay = frame.Random.GetUnitDouble("petal_delay", seedIdx);

            double delay = rDelay * 0.14;
            if (age <= delay)
                continue;
            double localAge = (age - delay) / (1.0 - delay);
            double localAgeSec = ageSec * (1.0 - delay);

            double baseSize = data.MinSizePx + (data.MaxSizePx - data.MinSizePx) * rSize;
            double scalePulse = p.SizePx > 1e-3 ? (p.SizePx / Math.Max(1.0, 0.5 * (data.MinSizePx + data.MaxSizePx))) : 1.0;
            double sizePx = Math.Max(2.0, baseSize * scalePulse);

            double burstDir = rRadial * Math.PI * 2.0;
            double burstSpeed = 16.0 + 26.0 * rSize;
            double easeBurst = 1.0 - Math.Exp(-localAgeSec * 2.4);
            double burstX = Math.Cos(burstDir) * burstSpeed * easeBurst;
            double burstY = Math.Sin(burstDir) * burstSpeed * 0.65 * easeBurst;

            double phase = rSway * Math.PI * 2.0;
            double swayFreq = 1.1 + 0.9 * rSway;
            double swayX = data.SwayAmpPx * Math.Sin(ageSec * swayFreq * Math.PI * 2.0 + phase);
            double swayY = 0.28 * data.SwayAmpPx * Math.Cos(ageSec * swayFreq * Math.PI * 2.0 + phase);

            double wx = p.Position.X + burstX + swayX;
            double wy = p.Position.Y + burstY + swayY;

            double spinDir = (seedIdx & 1UL) == 0UL ? 1.0 : -1.0;
            double angle = rAngle * Math.PI * 2.0 + spinDir * data.SpinSpeedRadPerSec * (0.55 + 0.9 * rSpin) * ageSec;

            // 模拟花瓣空中翻转透视压扁
            double flip = 0.42 + 0.58 * Math.Abs(Math.Cos(ageSec * (1.8 + 1.4 * rSpin) + phase));
            double wPx = sizePx;
            double hPx = Math.Max(1.5, sizePx * flip);

            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            double a = cos * wPx;
            double b = sin * wPx;
            double c = -sin * hPx;
            double d = cos * hPx;
            double tx = wx - 0.5 * (a + c);
            double ty = wy - 0.5 * (b + d);

            double fadeIn = Math.Clamp(localAge / 0.08, 0.0, 1.0);
            double alpha = Math.Clamp(p.Color.Alpha * fadeIn, 0.0, 1.0);
            if (alpha <= 0.005)
                continue;

            ColorRgba tint = LerpColor(data.PrimaryColor, data.SecondaryColor, rColor, alpha);
            bool useB = rVariant >= 0.45;
            bool useLarge = sizePx >= 26.0;
            SpriteHandle handle = useB
                ? (useLarge ? data.PetalBLarge : data.PetalBSmall)
                : (useLarge ? data.PetalALarge : data.PetalASmall);

            sprites.Add(new AtlasSprite(handle, new Affine2(a, b, c, d, tx, ty), tint));
        }

        output.DrawAtlasSprites(
            PetalsOutputId,
            sprites.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : sprites.ToImmutable(),
            data.Layer);
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alphaOverride)
    {
        double u = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * u, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * u, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * u, 0.0, 1.0),
            Math.Clamp(alphaOverride, 0.0, 1.0));
    }
}
