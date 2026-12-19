using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record CrossSparkleAccentData(
    ColorRgba PrimaryColor,
    ColorRgba SecondaryColor,
    int SparklesPerToken,
    double StarSizePx,
    double TwinkleDurationUs,
    SpriteHandle StarSmall,
    SpriteHandle StarLarge,
    ImmutableDictionary<TokenId, ulong> TokenSeeds) : PreparedEffect;

public sealed class CrossSparkleAccent : IPureKaraokeEffect<CrossSparkleAccentData>, IPureVisualEffect<CrossSparkleAccentData>
{
    private static readonly OutputId SparklesOutputId = new("sparkles");

    public CrossSparkleAccentData Declare(DeclareContext source)
    {
        ColorRgba primaryColor = source.Parameters.GetColor("primaryColor");
        ColorRgba secondaryColor = source.Parameters.GetColor("secondaryColor");
        int sparklesPerToken = (int)Math.Clamp(source.Parameters.GetInteger("sparklesPerToken"), 1, 6);
        double starSizePx = Math.Clamp(source.Parameters.GetNumber("starSizePx"), 6.0, 72.0);
        double twinkleDurationUs = Math.Clamp(source.Parameters.GetDuration("twinkleDuration"), 180_000L, 1_800_000L);

        SpriteHandle starSmall = source.Resources.GetSprite("sparkle-4pt", "small");
        SpriteHandle starLarge = source.Resources.GetSprite("sparkle-4pt", "large");

        var seedBuilder = ImmutableDictionary.CreateBuilder<TokenId, ulong>();
        var sourceTokens = source.Content.Tokens;
        for (int i = 0; i < sourceTokens.Length; i++)
        {
            seedBuilder[sourceTokens[i].Id] = (ulong)(sourceTokens[i].SourceOrder + 1);
        }

        return new CrossSparkleAccentData(
            primaryColor,
            secondaryColor,
            sparklesPerToken,
            starSizePx,
            twinkleDurationUs,
            starSmall,
            starLarge,
            seedBuilder.ToImmutable())
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(
                    SparklesOutputId,
                    VisualPrimitiveKind.Sprites,
                    OverlayLayer.AboveText,
                    VisualResourceKind.SvgAtlas)
            ]
        };
    }

    public void Evaluate(in TextFrame frame, CrossSparkleAccentData data, TextOutput output)
    {
        // Pure visual overlay: does not alter text transform, fill, stroke, or opacity.
    }

    public void EvaluateVisuals(in VisualFrame frame, CrossSparkleAccentData data, VisualOutput output)
    {
        var tokens = frame.FinalGeometry.Presentations.TokensInBinding;
        var geoms = frame.FinalGeometry.Tokens;
        var sprites = ImmutableArray.CreateBuilder<AtlasSprite>();

        double durationUs = data.TwinkleDurationUs;
        int count = data.SparklesPerToken;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            long triggerUs;
            if (token.Performance.TimeRange is { } range)
            {
                triggerUs = range.StartUs;
            }
            else
            {
                SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(token.BindingId);
                if (pres is null)
                    continue;
                triggerUs = pres.RevealTimeUs + i * 70_000L;
            }

            double maxSpanUs = durationUs * (1.0 + (count - 1) * 0.16);
            long elapsedBaseUs = frame.TimeUs - triggerUs;
            if (elapsedBaseUs < 0L || elapsedBaseUs > (long)maxSpanUs)
                continue;

            int geomIdx = -1;
            for (int g = 0; g < geoms.Length; g++)
            {
                if (geoms[g].WithRuby == token.WithRuby)
                {
                    geomIdx = g;
                    break;
                }
            }
            if (geomIdx < 0)
                continue;

            var baseGeom = geoms[geomIdx].BaseGeometry;
            Rect2? inkBox = geoms[geomIdx].FamilyGeometry.InkBounds ?? baseGeom.InkBounds;
            if (inkBox is not { } ink)
                continue;

            ulong baseSeed = data.TokenSeeds.ContainsKey(token.TokenId)
                ? data.TokenSeeds[token.TokenId]
                : (ulong)(i + 1);

            double halfW = Math.Max(ink.Width * 0.5, 8.0);
            double halfH = Math.Max(ink.Height * 0.5, 8.0);
            Point2 center = ink.Center;

            // Deterministic starting sector per token so neighboring glyphs feel varied
            int startSector = (int)(frame.Random.GetUInt32("sector", baseSeed) % 6U);

            for (int s = 0; s < count; s++)
            {
                ulong starSeed = baseSeed * 131UL + (ulong)(s + 1);
                double delayUs = s * durationUs * 0.16;
                double localElapsed = elapsedBaseUs - delayUs;
                if (localElapsed < 0.0 || localElapsed >= durationUs)
                    continue;

                double u = Math.Clamp(localElapsed / durationUs, 0.0, 1.0);

                // Quick crisp bloom-in, subtle twinkle hold, smooth shrink-out
                double scaleFactor;
                double alphaFactor;
                if (u < 0.22)
                {
                    double inU = u / 0.22;
                    scaleFactor = Curves.EaseOut(inU);
                    alphaFactor = Curves.EaseOut(Math.Clamp(u / 0.15, 0.0, 1.0));
                }
                else
                {
                    double outU = (u - 0.22) / 0.78;
                    double twinkle = 0.88 + 0.12 * Math.Sin(outU * Math.PI * 3.0);
                    scaleFactor = Math.Max(0.0, (1.0 - outU * outU) * twinkle);
                    alphaFactor = Math.Pow(Math.Max(0.0, 1.0 - outU), 1.3);
                }

                // Size hierarchy: first star larger, companions delicately smaller
                double rSize = frame.Random.GetUnitDouble("size", starSeed);
                double tierScale = s == 0 ? (0.95 + 0.25 * rSize) : (0.52 + 0.42 * rSize);
                double finalSize = data.StarSizePx * tierScale * scaleFactor;
                if (finalSize < 1.2 || alphaFactor <= 0.01)
                    continue;

                // Distribute cleanly across 6 distinct perimeter slots around glyph ink box
                int sector = (startSector + s * 2 + (s >= 3 ? 1 : 0)) % 6;
                double dirX;
                double dirY;
                switch (sector)
                {
                    case 0: dirX = -0.96; dirY = -0.92; break; // top-left
                    case 1: dirX =  0.96; dirY = -0.88; break; // top-right
                    case 2: dirX =  0.98; dirY =  0.86; break; // bottom-right
                    case 3: dirX = -0.94; dirY =  0.88; break; // bottom-left
                    case 4: dirX =  0.22; dirY = -1.08; break; // upper crest
                    default: dirX = -0.24; dirY =  1.06; break; // lower base
                }

                double jitterX = (frame.Random.GetUnitDouble("jx", starSeed) - 0.5) * 0.34;
                double jitterY = (frame.Random.GetUnitDouble("jy", starSeed) - 0.5) * 0.34;
                double drift = 5.5 * Curves.EaseOut(u);

                Point2 localPos = new(
                    center.X + (dirX + jitterX) * (halfW + 4.0) + dirX * drift,
                    center.Y + (dirY + jitterY) * (halfH + 4.0) + dirY * drift);

                Point2 worldPos = baseGeom.MapPoint(localPos);

                // Subtle crisp rotation (~12 deg)
                double rotSign = frame.Random.GetUnitDouble("rsign", starSeed) >= 0.5 ? 1.0 : -1.0;
                double theta = rotSign * (0.22 * u);
                double cosT = Math.Cos(theta);
                double sinT = Math.Sin(theta);

                double a = finalSize * cosT;
                double b = finalSize * sinT;
                double c = -finalSize * sinT;
                double d = finalSize * cosT;
                double tx = worldPos.X - 0.5 * (a + c);
                double ty = worldPos.Y - 0.5 * (b + d);
                Affine2 unitToWorld = new(a, b, c, d, tx, ty);

                // Dual-color palette with subtle hot-white flash at peak bloom
                bool usePrimary = (s % 2 == 0)
                    ? frame.Random.GetUnitDouble("col", starSeed) < 0.72
                    : frame.Random.GetUnitDouble("col", starSeed) < 0.28;
                ColorRgba baseColor = usePrimary ? data.PrimaryColor : data.SecondaryColor;

                double flash = Math.Exp(-Math.Pow((u - 0.20) / 0.14, 2.0)) * 0.24;
                double r = Math.Clamp(baseColor.Red + (1.0 - baseColor.Red) * flash, 0.0, 1.0);
                double g = Math.Clamp(baseColor.Green + (1.0 - baseColor.Green) * flash, 0.0, 1.0);
                double bl = Math.Clamp(baseColor.Blue + (1.0 - baseColor.Blue) * flash, 0.0, 1.0);
                double al = Math.Clamp(baseColor.Alpha * alphaFactor, 0.0, 1.0);

                SpriteHandle sprite = finalSize > 32.0 ? data.StarLarge : data.StarSmall;
                sprites.Add(new AtlasSprite(sprite, unitToWorld, new ColorRgba(r, g, bl, al)));
            }
        }

        output.DrawAtlasSprites(
            SparklesOutputId,
            sprites.Count == 0 ? ImmutableArray<AtlasSprite>.Empty : sprites.ToImmutable(),
            OverlayLayer.AboveText);
    }
}
