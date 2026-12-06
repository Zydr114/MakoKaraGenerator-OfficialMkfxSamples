using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public readonly record struct FoilEnvSample(
    ColorRgba SkyColor,
    ColorRgba GroundColor,
    double BgLuma,
    double VarianceNorm);

public sealed record MetallicFoilAdaptiveData(
    MaterialValue FoilMaterial,
    MaterialHandle FoilMaterialHandle,
    MediaQueryId EnvQuery,
    Vector2 CanvasSize,
    double EnvBlend,
    bool AdaptiveGlow,
    ColorRgba FallbackSkyColor,
    ColorRgba FallbackGroundColor,
    ImmutableArray<GlowValue> AdaptiveGlows,
    ImmutableArray<GlowValue> ActiveGlows) : PreparedEffect;

/// <summary>
/// 背景感知金属箔反射控制器：采样每个字族上下方背景媒体的天光与地面色彩及亮度方差，
/// 逐字注入金属箔反射材质并联动卡拉 OK 扫字流光与自适应金属辉光。
/// </summary>
public sealed class MetallicFoilAdaptiveController : IPureKaraokeEffect<MetallicFoilAdaptiveData>
{
    private const int GlowSteps = 8;
    private const string MaterialNodeId = "foil";

    public MetallicFoilAdaptiveData Declare(DeclareContext source)
    {
        var p = source.Parameters;
        double envBlend = p.GetNumber("envBlend");
        ColorRgba metalTint = p.GetColor("metalTint");
        double foilWarp = p.GetNumber("foilWarp");
        double brushedGrain = p.GetNumber("brushedGrain");
        double metallicContrast = p.GetNumber("metallicContrast");
        double sheenSpeed = p.GetNumber("sheenSpeed");
        bool adaptiveGlow = p.GetBoolean("adaptiveGlow");
        ColorRgba fallbackSky = p.GetColor("fallbackSkyColor");
        ColorRgba fallbackGround = p.GetColor("fallbackGroundColor");

        MaterialHandle materialHandle = source.Resources.GetMaterial("metallic-foil-material");
        var materialParams = new ParameterValues([
            new("metalTint", new ParameterValue.Color(metalTint)),
            new("foilWarp", new ParameterValue.Number(foilWarp)),
            new("brushedGrain", new ParameterValue.Number(brushedGrain)),
            new("metallicContrast", new ParameterValue.Number(metallicContrast)),
            new("sheenSpeed", new ParameterValue.Number(sheenSpeed)),
            new("fallbackSkyColor", new ParameterValue.Color(fallbackSky)),
            new("fallbackGroundColor", new ParameterValue.Color(fallbackGround)),
        ]);
        MaterialValue foilMaterial = MaterialValue.PackageExport(materialHandle, materialParams);

        // 预建 9 档背景亮度自适应金属辉光（零逐帧分配：暗底暖亮金属光泽，亮底柔化收敛防过曝）
        var glowTint = new ColorRgba(
            Math.Clamp(0.35 + metalTint.Red * 0.65, 0.35, 1.0),
            Math.Clamp(0.35 + metalTint.Green * 0.65, 0.35, 1.0),
            Math.Clamp(0.35 + metalTint.Blue * 0.65, 0.35, 1.0),
            1.0);

        var idleGlows = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        var activeGlows = ImmutableArray.CreateBuilder<GlowValue>(GlowSteps + 1);
        for (int i = 0; i <= GlowSteps; i++)
        {
            double brightBg = i / (double)GlowSteps;
            double darkBgFactor = 1.0 - brightBg;
            double idleOpacity = 0.14 + 0.24 * darkBgFactor;
            double activeOpacity = 0.28 + 0.38 * darkBgFactor;
            idleGlows.Add(new GlowValue(glowTint, idleOpacity, 6.0 + 4.0 * darkBgFactor, 0.4));
            activeGlows.Add(new GlowValue(glowTint, activeOpacity, 10.0 + 6.0 * darkBgFactor, 0.9));
        }

        return new MetallicFoilAdaptiveData(
            foilMaterial,
            materialHandle,
            source.Media.GetId("env"),
            source.CanvasSize,
            envBlend,
            adaptiveGlow,
            fallbackSky,
            fallbackGround,
            idleGlows.ToImmutable(),
            activeGlows.ToImmutable());
    }

    public void Evaluate(in TextFrame frame, MetallicFoilAdaptiveData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        if (tokens.Length == 0)
            return;

        var geometries = frame.Geometry;
        bool hasMedia = frame.OutputMode == OutputMode.Opaque
            && frame.Media.Catalog.Input?.State == MediaInputState.Available;

        FoilEnvSample fallbackEnv = new(
            data.FallbackSkyColor,
            data.FallbackGroundColor,
            ComputePerceptualLuma(data.FallbackSkyColor, data.FallbackGroundColor),
            0.32);

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var geometry = FindTokenGeometry(geometries, token.WithRuby);
            if (geometry is null || !geometry.BaseGeometry.CanTransformIndependently)
                continue;

            FoilEnvSample env = hasMedia
                ? SampleTokenEnvironment(frame.Media, data, geometry, frame.TimeUs, fallbackEnv)
                : fallbackEnv;

            bool isCurrent = token.Performance.IsCurrent;
            bool isSung = token.Performance.IsSung;
            double activeSheen = isCurrent && token.Performance.Progress is { } prog
                ? 0.42 + 0.58 * Math.Clamp(prog, 0.0, 1.0)
                : (isSung ? 0.68 : 0.18);

            if (data.AdaptiveGlow)
            {
                int glowIdx = Math.Clamp((int)Math.Round(env.BgLuma * GlowSteps), 0, GlowSteps);
                output.SetGlow(token.WithRuby, TextState.Unsung, data.AdaptiveGlows[glowIdx]);
                output.SetGlow(token.WithRuby, TextState.Sung, isCurrent ? data.ActiveGlows[glowIdx] : data.AdaptiveGlows[glowIdx]);
            }

            UniformValue skyUniform = UniformValue.Color(env.SkyColor);

            if (isCurrent)
            {
                output.SetFill(token.WithRuby, TextState.Both, data.FoilMaterial);
                WriteTokenFoilUniforms(output, token.WithRuby, MaterialSlot.UnsungFill, data.FoilMaterialHandle, skyUniform, env, 0.18);
                WriteTokenFoilUniforms(output, token.WithRuby, MaterialSlot.SungFill, data.FoilMaterialHandle, skyUniform, env, activeSheen);
            }
            else if (isSung)
            {
                output.SetFill(token.WithRuby, TextState.Sung, data.FoilMaterial);
                WriteTokenFoilUniforms(output, token.WithRuby, MaterialSlot.SungFill, data.FoilMaterialHandle, skyUniform, env, activeSheen);
            }
            else
            {
                output.SetFill(token.WithRuby, TextState.Unsung, data.FoilMaterial);
                WriteTokenFoilUniforms(output, token.WithRuby, MaterialSlot.UnsungFill, data.FoilMaterialHandle, skyUniform, env, activeSheen);
            }
        }
    }

    private static void WriteTokenFoilUniforms(
        TextOutput output,
        TokenFamilyTarget target,
        MaterialSlot slot,
        MaterialHandle material,
        UniformValue skyUniform,
        FoilEnvSample env,
        double sheenProgress)
    {
        double packedState = PackFoilState(env.BgLuma, env.VarianceNorm, sheenProgress);
        UniformValue groundAndState = UniformValue.Float4(
            CleanFloat(env.GroundColor.Red),
            CleanFloat(env.GroundColor.Green),
            CleanFloat(env.GroundColor.Blue),
            CleanFloat(packedState));

        output.SetMaterialUniform(target, slot, material, MaterialNodeId, "uSkyColor", skyUniform);
        output.SetMaterialUniform(target, slot, material, MaterialNodeId, "uGroundAndState", groundAndState);
    }

    private static FoilEnvSample SampleTokenEnvironment(
        MediaFeatures media,
        MetallicFoilAdaptiveData data,
        TokenGeometrySample geometry,
        long timeUs,
        FoilEnvSample fallbackEnv)
    {
        Rect2 box = MapTokenUnionToCanvas(geometry);
        double padX = Math.Max(20.0, box.Width * 0.25);
        double probeH = Math.Max(48.0, box.Height * 1.15);

        Rect2 skyRect = ClampCanvasRect(
            box.Left - padX,
            box.Top - probeH,
            box.Right + padX,
            box.Top + box.Height * 0.18,
            data.CanvasSize);

        Rect2 groundRect = ClampCanvasRect(
            box.Left - padX,
            box.Bottom - box.Height * 0.18,
            box.Right + padX,
            box.Bottom + probeH,
            data.CanvasSize);

        var skySample = media.Sample(data.EnvQuery, skyRect, timeUs);
        var groundSample = media.Sample(data.EnvQuery, groundRect, timeUs);

        if (skySample.Input.State != MediaInputState.Available
            || groundSample.Input.State != MediaInputState.Available
            || skySample.CanvasValues is not { } skyVals
            || groundSample.CanvasValues is not { } groundVals)
        {
            return fallbackEnv;
        }

        ColorRgba sampledSky = PurifyEnvColor(skyVals.Mean, data.FallbackSkyColor);
        ColorRgba sampledGround = PurifyEnvColor(groundVals.Mean, data.FallbackGroundColor);

        ColorRgba sky = LerpColor(data.FallbackSkyColor, sampledSky, data.EnvBlend, 1.0);
        ColorRgba ground = LerpColor(data.FallbackGroundColor, sampledGround, data.EnvBlend, 1.0);

        double meanY = 0.5 * (Math.Max(0.0, skyVals.MeanPremulY) + Math.Max(0.0, groundVals.MeanPremulY));
        double bgLuma = Math.Clamp(Math.Sqrt(meanY), 0.0, 1.0);

        double meanVar = 0.5 * (Math.Max(0.0, skyVals.PremulYVariance) + Math.Max(0.0, groundVals.PremulYVariance));
        double varNorm = Math.Clamp(Math.Sqrt(meanVar) * 2.8, 0.0, 1.0);

        return new FoilEnvSample(sky, ground, bgLuma, varNorm);
    }

    private static double PackFoilState(double bgLuma, double varianceNorm, double sheenProgress)
    {
        int lumaQ = Math.Clamp((int)Math.Round(bgLuma * 31.0), 0, 31);
        int varQ = Math.Clamp((int)Math.Round(varianceNorm * 31.0), 0, 31);
        double sheenQ = Math.Clamp(sheenProgress, 0.0, 1.0) * 0.98;
        return (lumaQ * 32 + varQ) + sheenQ;
    }

    private static ColorRgba PurifyEnvColor(LinearPremulMean mean, ColorRgba fallback)
    {
        double a = mean.Alpha;
        if (!double.IsFinite(a) || a <= 1e-4)
            return fallback;

        double lr = Math.Clamp(mean.R / a, 0.0, 1.0);
        double lg = Math.Clamp(mean.G / a, 0.0, 1.0);
        double lb = Math.Clamp(mean.B / a, 0.0, 1.0);

        double sr = LinearToSrgb(lr);
        double sg = LinearToSrgb(lg);
        double sb = LinearToSrgb(lb);

        // 适度提纯色彩饱和度并保留金属高光反射余量
        double avg = (sr + sg + sb) / 3.0;
        double pr = Math.Clamp(avg + (sr - avg) * 1.45 + 0.08, 0.12, 0.98);
        double pg = Math.Clamp(avg + (sg - avg) * 1.45 + 0.08, 0.12, 0.98);
        double pb = Math.Clamp(avg + (sb - avg) * 1.45 + 0.08, 0.12, 0.98);
        return new ColorRgba(pr, pg, pb, 1.0);
    }

    private static double LinearToSrgb(double c)
    {
        double x = Math.Clamp(c, 0.0, 1.0);
        return x <= 0.0031308
            ? 12.92 * x
            : 1.055 * Math.Pow(x, 1.0 / 2.4) - 0.055;
    }

    private static double ComputePerceptualLuma(ColorRgba a, ColorRgba b)
    {
        double yA = 0.2126 * a.Red + 0.7152 * a.Green + 0.0722 * a.Blue;
        double yB = 0.2126 * b.Red + 0.7152 * b.Green + 0.0722 * b.Blue;
        return Math.Clamp(0.5 * (yA + yB), 0.0, 1.0);
    }

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> tokens, TokenFamilyTarget target)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].WithRuby == target)
                return tokens[i];
        }
        return null;
    }

    private static Rect2 MapTokenUnionToCanvas(TokenGeometrySample token)
    {
        Rect2 result = MapBoundsToCanvas(token.BaseGeometry);
        var rubies = token.Ruby;
        for (int i = 0; i < rubies.Length; i++)
            result = Union(result, MapBoundsToCanvas(rubies[i].Geometry));
        return result;
    }

    private static Rect2 MapBoundsToCanvas(GeometrySample geometry)
    {
        var b = geometry.InkBounds ?? geometry.AdvanceBounds;
        Point2 p0 = geometry.MapPoint(new Point2(b.Left, b.Top));
        Point2 p1 = geometry.MapPoint(new Point2(b.Right, b.Top));
        Point2 p2 = geometry.MapPoint(new Point2(b.Right, b.Bottom));
        Point2 p3 = geometry.MapPoint(new Point2(b.Left, b.Bottom));
        double left = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
        double top = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
        double right = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
        double bottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
        return new Rect2(left, top, Math.Max(left + 1.0, right), Math.Max(top + 1.0, bottom));
    }

    private static Rect2 Union(Rect2 a, Rect2 b) => new(
        Math.Min(a.Left, b.Left),
        Math.Min(a.Top, b.Top),
        Math.Max(a.Right, b.Right),
        Math.Max(a.Bottom, b.Bottom));

    private static Rect2 ClampCanvasRect(double left, double top, double right, double bottom, Vector2 canvasSize)
    {
        double maxW = Math.Max(4.0, canvasSize.X);
        double maxH = Math.Max(4.0, canvasSize.Y);
        double l = Math.Clamp(left, 0.0, maxW - 2.0);
        double t = Math.Clamp(top, 0.0, maxH - 2.0);
        double r = Math.Clamp(right, l + 2.0, maxW);
        double b = Math.Clamp(bottom, t + 2.0, maxH);
        return new Rect2(l, t, r, b);
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t, double alpha)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            Math.Clamp(a.Red + (b.Red - a.Red) * k, 0.0, 1.0),
            Math.Clamp(a.Green + (b.Green - a.Green) * k, 0.0, 1.0),
            Math.Clamp(a.Blue + (b.Blue - a.Blue) * k, 0.0, 1.0),
            Math.Clamp(alpha, 0.0, 1.0));
    }

    private static double CleanFloat(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) < 1e-5)
            return 0.0;
        return value;
    }
}
