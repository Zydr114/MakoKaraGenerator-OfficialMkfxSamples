using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

// 像素字形故障抖动 · Pixel Font Glitch
public sealed record PixelFontGlitchData(
    FontHandle PixelFont,
    bool AlwaysOn,
    double RateHz,
    double PixelChance,
    double JitterPx,
    double StretchAmount,
    bool GlitchColor,
    MaterialValue CyanFill,
    MaterialValue MagentaFill,
    MaterialValue CrispWhiteFill,
    StrokeValue DarkGlitchStroke,
    StrokeValue NeonCyanStroke,
    StrokeValue NeonMagentaStroke) : PreparedEffect;

public sealed class PixelFontGlitch : IPureKaraokeEffect<PixelFontGlitchData>
{
    public PixelFontGlitchData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        var pixelFont = source.Resources.GetFont("fonts/DotGothic16-Regular.ttf");

        var cyan = new ColorRgba(0.14, 0.96, 1.0, 1.0);
        var magenta = new ColorRgba(1.0, 0.18, 0.62, 1.0);
        var white = new ColorRgba(0.96, 0.99, 1.0, 1.0);
        var deep = new ColorRgba(0.05, 0.07, 0.13, 1.0);

        return new PixelFontGlitchData(
            pixelFont,
            string.Equals(p.GetEnum("triggerMode"), "always", StringComparison.Ordinal),
            p.GetNumber("rateHz"),
            p.GetNumber("pixelChance"),
            p.GetNumber("jitterPx"),
            p.GetNumber("stretchAmount"),
            p.GetBoolean("glitchColor"),
            MaterialValue.Solid(cyan),
            MaterialValue.Solid(magenta),
            MaterialValue.Solid(white),
            new StrokeValue(3.0, MaterialValue.Solid(deep), StrokeJoin.Miter),
            new StrokeValue(2.5, MaterialValue.Solid(cyan), StrokeJoin.Miter),
            new StrokeValue(2.5, MaterialValue.Solid(magenta), StrokeJoin.Miter));
    }

    private static uint Hash32(uint x)
    {
        x ^= x >> 16;
        x *= 0x7feb352du;
        x ^= x >> 15;
        x *= 0x846ca68bu;
        x ^= x >> 16;
        return x;
    }

    private static double HashUnit(long step, int unitIdx, uint salt)
    {
        uint h = Hash32((uint)step ^ ((uint)(unitIdx + 1) * 0x9e3779b9u) ^ salt);
        return (h & 0x00FFFFFFu) / 16777216.0;
    }

    public void Evaluate(in TextFrame frame, PixelFontGlitchData data, TextOutput output)
    {
        var units = frame.Text.Select()
            .BaseOnly()
            .WithInk()
            .IndependentOnly()
            .InVisualOrder();
        if (units.Length == 0) return;

        var tokens = frame.Presentations.TokensInBinding;
        double stepDurationUs = 1_000_000.0 / Math.Max(1.0, data.RateHz);
        long step = (long)Math.Floor(frame.TimeUs / stepDurationUs);

        for (int i = 0; i < units.Length; i++)
        {
            var unit = units[i];
            if (!unit.Geometry.CanTransformIndependently) continue;
            if (frame.GetTypography(unit.Target) is null) continue;

            // 查找所属 Token 的演唱状态与起唱脉冲
            double energy = 0.0;
            bool isSingingNow = false;
            double onsetNow = 0.0;
            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.TokenId != unit.Target.TokenId || tok.BindingId != unit.Target.BindingId) continue;

                var perf = tok.Performance;
                if (perf.IsCurrent)
                {
                    isSingingNow = true;
                    double p = perf.Progress ?? 0.5;
                    // 起唱瞬间最强，中段保持高活跃
                    onsetNow = Math.Clamp(1.0 - p * 1.4, 0.0, 1.0);
                    energy = 0.80 + 0.20 * onsetNow;
                }
                else if (perf.IsSung && perf.TimeRange is { } range)
                {
                    long postUs = frame.TimeUs - range.EndUs;
                    if (postUs >= 0 && postUs <= 360_000)
                    {
                        // 唱后 360ms 余震衰减
                        energy = 0.55 * (1.0 - postUs / 360_000.0);
                    }
                }
                break;
            }

            if (data.AlwaysOn)
            {
                energy = Math.Max(energy, isSingingNow ? 1.0 : 0.48);
            }

            if (energy <= 0.01) continue;

            // 使用非同步拍子让字簇错开闪烁
            long localStep = step + (unit.Target.UnitIndex * 3L);
            double rFont = HashUnit(localStep, unit.Target.UnitIndex, 0x13579BDFu);
            double rJitterX = HashUnit(step, i, 0x2468ACE0u) * 2.0 - 1.0;
            double rJitterY = HashUnit(step, i, 0xFDB97531u) * 2.0 - 1.0;
            double rStretch = HashUnit(localStep, i, 0x55AA33CCu);
            double rColor = HashUnit(localStep, i, 0xCAFEBABEu);

            double effectiveChance = Math.Clamp(data.PixelChance * (0.55 + 0.45 * energy), 0.0, 1.0);
            if (isSingingNow && onsetNow > 0.35)
                effectiveChance = Math.Max(effectiveChance, 0.86);
            bool usePixelFont = rFont < effectiveChance;

            if (usePixelFont)
            {
                output.SetFont(unit.Target, data.PixelFont);
            }

            // 仅在故障脉冲激活帧施加抖动与微拉伸
            if (usePixelFont || rFont < effectiveChance + 0.16)
            {
                double amp = data.JitterPx * energy;
                double dx = Math.Round(rJitterX * amp * 1.15);
                double dy = Math.Round(rJitterY * amp * 0.55);

                double sx = 1.0;
                double sy = 1.0;
                if (data.StretchAmount > 0.001 && rStretch > 0.55)
                {
                    double dir = rStretch > 0.78 ? 1.0 : -1.0;
                    double mag = data.StretchAmount * energy;
                    sx = Math.Max(0.05, 1.0 + dir * mag);
                    sy = Math.Max(0.05, 1.0 - dir * mag * 0.55);
                }

                Point2 pivot = unit.Geometry.AdvanceBounds.Center;
                double tx = pivot.X + dx - sx * pivot.X;
                double ty = pivot.Y + dy - sy * pivot.Y;
                output.AppendTransform(unit.Target, new Affine2(sx, 0.0, 0.0, sy, tx, ty));
            }

            // 像素换字瞬间偶发霓虹青/洋红故障闪色与赛博描边
            if (data.GlitchColor && usePixelFont && rColor < 0.58 * energy + 0.14)
            {
                bool cyanMode = rColor < 0.32;
                if (rColor < 0.24)
                {
                    output.SetClusterFill(unit.Target, TextState.Both, cyanMode ? data.CyanFill : data.MagentaFill);
                }
                output.SetClusterStrokes(
                    unit.Target,
                    TextState.Both,
                    data.DarkGlitchStroke,
                    cyanMode ? data.NeonMagentaStroke : data.NeonCyanStroke);
            }
            else if (data.GlitchColor && usePixelFont && rColor > 0.88)
            {
                output.SetClusterFill(unit.Target, TextState.Both, data.CrispWhiteFill);
            }
        }
    }
}
