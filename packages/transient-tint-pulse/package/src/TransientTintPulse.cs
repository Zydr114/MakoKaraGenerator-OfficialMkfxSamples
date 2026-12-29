using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record TransientTintPulseData(
    MaterialValue TintMaterial,
    BlendMode LayerBlendMode,
    double PeakOpacity,
    long PulseUs,
    double PopScale) : PreparedEffect;

public sealed class TransientTintPulse : IPureKaraokeEffect<TransientTintPulseData>
{
    private const long AttackUs = 32_000L;

    public TransientTintPulseData Declare(DeclareContext source)
    {
        ColorRgba tintColor = source.Parameters.GetColor("tintColor");
        string blendStr = source.Parameters.GetEnum("blendMode");
        BlendMode blendMode = blendStr switch
        {
            "add" => BlendMode.Add,
            "softLight" => BlendMode.SoftLight,
            _ => BlendMode.Screen,
        };
        double peakOpacity = Math.Clamp(source.Parameters.GetNumber("peakOpacity"), 0.0, 1.0);
        double pulseMs = Math.Clamp(source.Parameters.GetNumber("pulseMs"), 100.0, 1000.0);
        long pulseUs = (long)Math.Round(pulseMs * 1000.0);
        double popScale = Math.Clamp(source.Parameters.GetNumber("popScale"), 1.0, 1.30);

        MaterialValue tintMaterial = MaterialValue.Solid(tintColor);

        return new TransientTintPulseData(tintMaterial, blendMode, peakOpacity, pulseUs, popScale);
    }

    public void Evaluate(in TextFrame frame, TransientTintPulseData data, TextOutput output)
    {
        var tokens = frame.Presentations.TokensInBinding;
        var geometries = frame.Geometry;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var load = frame.GeometryIndex.GetLineLoad(token.BindingId);
            if (load is null || load.Phase == TextLinePhase.ExitReplica)
                continue;
            if (frame.TimeUs < load.RevealTimeUs)
                continue;

            if (token.Performance.TimeRange is not { } range || frame.TimeUs < range.StartUs)
                continue;

            long elapsedUs = frame.TimeUs - range.StartUs;
            double pulseEnv = 0.0;
            if (elapsedUs < data.PulseUs)
            {
                if (elapsedUs < AttackUs)
                {
                    pulseEnv = Ease.OutCubic(elapsedUs / (double)AttackUs);
                }
                else
                {
                    double decayU = Math.Clamp((elapsedUs - AttackUs) / (double)Math.Max(1L, data.PulseUs - AttackUs), 0.0, 1.0);
                    pulseEnv = Math.Pow(1.0 - decayU, 2.2);
                }
            }

            if (token.Performance.IsCurrent && token.Performance.Progress is { } prog)
            {
                double sustain = 0.22 * (1.0 - 0.35 * Math.Clamp(prog, 0.0, 1.0));
                if (sustain > pulseEnv)
                    pulseEnv = sustain;
            }

            if (pulseEnv <= 0.008)
                continue;

            double layerOpacity = Math.Clamp(data.PeakOpacity * pulseEnv, 0.0, 1.0);
            if (layerOpacity > 0.008)
            {
                MaterialLayerHandle layer = output.AddMaterialLayer(
                    token.WithRuby,
                    TextState.Both,
                    MaterialPart.Fill,
                    data.TintMaterial);
                output.SetLayerBlendMode(layer, data.LayerBlendMode);
                output.SetLayerOpacity(layer, layerOpacity);
            }

            if (data.PopScale > 1.001)
            {
                var geom = FindTokenGeometry(geometries, token.WithRuby);
                if (geom is not null && geom.BaseGeometry.CanTransformIndependently)
                {
                    Rect2 adv = geom.BaseGeometry.AdvanceBounds;
                    Point2 pivot = new(adv.Center.X, adv.Bottom);
                    double scale = Math.Max(0.05, 1.0 + (data.PopScale - 1.0) * pulseEnv);
                    double liftY = -2.5 * pulseEnv;
                    output.AppendTransform(
                        token.WithRuby,
                        Affine2.Translation(0.0, liftY).Compose(Affine2.ScaleAt(scale, pivot)));
                }
            }
        }
    }

    private static TokenGeometrySample? FindTokenGeometry(ImmutableArray<TokenGeometrySample> geometries, TokenFamilyTarget target)
    {
        for (int i = 0; i < geometries.Length; i++)
        {
            if (geometries[i].WithRuby == target)
                return geometries[i];
        }
        return null;
    }
}
