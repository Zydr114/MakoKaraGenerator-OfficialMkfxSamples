using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record AmbientTwinkleBedData(
    int StarCount,
    double TwinkleSpeed,
    ColorRgba StarColor,
    double SpreadPx,
    SpriteHandle StarSprite) : PreparedEffect;

public sealed class AmbientTwinkleBed
    : IPureKaraokeEffect<AmbientTwinkleBedData>,
      IPureVisualEffect<AmbientTwinkleBedData>
{
    private const long EnterFadeUs = 240_000L;
    private const long ExitFadeUs = 260_000L;
    private static readonly OutputId StarsOutput = new("stars");

    public AmbientTwinkleBedData Declare(DeclareContext source)
    {
        int starCount = (int)Math.Clamp(source.Parameters.GetInteger("starCount"), 4L, 48L);
        double twinkleSpeed = Math.Clamp(source.Parameters.GetNumber("twinkleSpeed"), 0.4, 6.0);
        ColorRgba starColor = source.Parameters.GetColor("starColor");
        double spreadPx = Math.Clamp(source.Parameters.GetNumber("spreadPx"), 8.0, 120.0);
        SpriteHandle starSprite = source.Resources.GetSprite("star-twinkle", "base");

        return new AmbientTwinkleBedData(starCount, twinkleSpeed, starColor, spreadPx, starSprite)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(StarsOutput, VisualPrimitiveKind.Sprites, OverlayLayer.BehindText, VisualResourceKind.SvgAtlas),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, AmbientTwinkleBedData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, AmbientTwinkleBedData data, VisualOutput output)
    {
        var sprites = ImmutableArray.CreateBuilder<AtlasSprite>();
        var lines = frame.FinalGeometry.Lines;
        double timeSec = frame.TimeUs / 1_000_000.0;

        for (int l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
            if (localBounds.Width <= 1.0 || localBounds.Height <= 1.0)
                continue;

            Rect2 worldRect = line.BaseGeometry.ProjectBounds(localBounds);
            if (!double.IsFinite(worldRect.Left) || !double.IsFinite(worldRect.Right) ||
                !double.IsFinite(worldRect.Top) || !double.IsFinite(worldRect.Bottom))
                continue;
            if (worldRect.Width <= 1.0 || worldRect.Height <= 1.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            double minX = worldRect.Left - data.SpreadPx;
            double maxX = worldRect.Right + data.SpreadPx;
            double minY = worldRect.Top - data.SpreadPx * 0.85;
            double maxY = worldRect.Bottom + data.SpreadPx * 0.85;
            double spanX = Math.Max(1.0, maxX - minX);
            double spanY = Math.Max(1.0, maxY - minY);

            ulong lineHash = HashString(line.Target.BindingId.Value);

            for (int s = 0; s < data.StarCount; s++)
            {
                ulong seed = lineHash ^ (ulong)(s + 1) * 0x9E3779B97F4A7C15UL;
                double ux = frame.Random.GetUnitDouble("twinkleX", seed);
                double uy = frame.Random.GetUnitDouble("twinkleY", seed ^ 0x517CC1B727220A95UL);
                double sizeRand = frame.Random.GetUnitDouble("twinkleSize", seed ^ 0x2545F4914F6CDD1DUL);
                double phase = frame.Random.GetUnitDouble("twinklePhase", seed ^ 0x94D049BB133111EBUL) * Math.PI * 2.0;
                double speedMul = 0.72 + 0.56 * frame.Random.GetUnitDouble("twinkleRate", seed ^ 0xBF58476D1CE4E5B9UL);
                double rot = (frame.Random.GetUnitDouble("twinkleRot", seed ^ 0x369DEA0F31A53F85UL) - 0.5) * 0.5;
                double warmMix = frame.Random.GetUnitDouble("twinkleTint", seed ^ 0xA0761D6478BD642FUL);

                double cx = minX + ux * spanX;
                double cy = minY + uy * spanY;

                double pulse = 0.5 + 0.5 * Math.Sin(timeSec * data.TwinkleSpeed * speedMul + phase);
                double twinkle = 0.14 + 0.86 * (pulse * pulse * pulse);

                double sizePx = (14.0 + 22.0 * sizeRand) * (0.72 + 0.36 * pulse);
                double alpha = Math.Clamp(data.StarColor.Alpha * lineAlpha * twinkle, 0.0, 1.0);
                if (alpha <= 0.01 || sizePx < 2.0)
                    continue;

                ColorRgba tint = ColorRgba.Lerp(data.StarColor, ColorRgba.White, warmMix * 0.45).WithAlpha(alpha);

                double cos = Math.Cos(rot) * sizePx;
                double sin = Math.Sin(rot) * sizePx;
                double tx = cx - 0.5 * (cos - sin);
                double ty = cy - 0.5 * (sin + cos);
                Affine2 mat = new(cos, sin, -sin, cos, tx, ty);

                sprites.Add(new AtlasSprite(data.StarSprite, mat, tint));
            }
        }

        output.DrawAtlasSprites(StarsOutput, sprites.ToImmutable(), OverlayLayer.BehindText);
    }

    private static double ComputeLineVisualAlpha(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0);

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = 1.0 - u * u;
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }

    private static ulong HashString(string value)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < value.Length; i++)
        {
            hash ^= value[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
