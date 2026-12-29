using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BeatPulseBackglowData(
    ColorRgba GlowColor,
    double PulseGain,
    double FallbackBpm,
    double BaseGlow,
    Signal<float>? BassSignal,
    ImmutableArray<AudioRhythmEvent> Beats) : PreparedEffect;

public sealed class BeatPulseBackglow
    : IPureKaraokeEffect<BeatPulseBackglowData>,
      IPureVisualEffect<BeatPulseBackglowData>
{
    private const int MaxLineSlots = 4;
    private const int RadialSegments = 40;
    private const long EnterFadeUs = 240_000L;
    private const long ExitFadeUs = 300_000L;
    private const double Tau = Math.PI * 2.0;

    private static readonly ImmutableArray<OutputId> GlowOutputs =
    [
        new OutputId("glow-0"),
        new OutputId("glow-1"),
        new OutputId("glow-2"),
        new OutputId("glow-3"),
    ];

    public BeatPulseBackglowData Declare(DeclareContext source)
    {
        ColorRgba glowColor = source.Parameters.GetColor("glowColor");
        double pulseGain = Math.Clamp(source.Parameters.GetNumber("pulseGain"), 0.0, 1.5);
        double fallbackBpm = Math.Clamp(source.Parameters.GetNumber("fallbackBpm"), 60.0, 200.0);
        double baseGlow = Math.Clamp(source.Parameters.GetNumber("baseGlow"), 0.0, 0.85);

        Signal<float>? bassSignal = source.Audio.Mix.Availability == AudioAvailability.Available
            ? source.Audio.Mix.Band(35.0, 145.0).AttackRelease(18.0, 175.0)
            : null;

        ImmutableArray<AudioRhythmEvent> beats = source.Audio.Rhythm.Availability == AudioAvailability.Available
            ? source.Audio.Rhythm.Beats()
            : ImmutableArray<AudioRhythmEvent>.Empty;

        return new BeatPulseBackglowData(glowColor, pulseGain, fallbackBpm, baseGlow, bassSignal, beats)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(GlowOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 2048),
                new VisualOutputDeclaration(GlowOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 2048),
                new VisualOutputDeclaration(GlowOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 2048),
                new VisualOutputDeclaration(GlowOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 2048),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, BeatPulseBackglowData data, TextOutput output)
    {
        // Pure BehindLine audio-reactive ambient glow: text remains completely untouched.
    }

    public void EvaluateVisuals(in VisualFrame frame, BeatPulseBackglowData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        double pulseEnergy = EvaluatePulseEnergy(frame.TimeUs, data);

        int slot = 0;
        for (int i = 0; i < lines.Length && slot < MaxLineSlots; i++)
        {
            var line = lines[i];
            if (line.BaseGeometry.IsClipped)
                continue;

            Rect2 localBounds = line.BaseGeometry.InkBounds ?? line.BaseGeometry.AdvanceBounds;
            if (localBounds.Width <= 2.0 || localBounds.Height <= 2.0)
                continue;

            Rect2 worldRect = line.BaseGeometry.ProjectBounds(localBounds);
            if (!double.IsFinite(worldRect.Left) || !double.IsFinite(worldRect.Right) ||
                !double.IsFinite(worldRect.Top) || !double.IsFinite(worldRect.Bottom))
                continue;
            if (worldRect.Width <= 4.0 || worldRect.Height <= 4.0)
                continue;

            double lineAlpha = ComputeLineEnvelope(frame, line.Target.BindingId);
            if (lineAlpha <= 0.005)
                continue;

            double glowIntensity = Math.Clamp(data.BaseGlow + pulseEnergy * data.PulseGain * (1.0 - data.BaseGlow * 0.45), 0.0, 1.0);
            double peakAlpha = Math.Clamp(data.GlowColor.Alpha * glowIntensity * lineAlpha, 0.0, 0.92);
            if (peakAlpha <= 0.005)
                continue;

            Point2 center = new((worldRect.Left + worldRect.Right) * 0.5, (worldRect.Top + worldRect.Bottom) * 0.5);
            double expand = 1.0 + pulseEnergy * data.PulseGain * 0.34;
            double rx = (worldRect.Width * 0.5 + Math.Clamp(worldRect.Height * 0.95, 36.0, 88.0)) * expand;
            double ry = (worldRect.Height * 0.5 + Math.Clamp(worldRect.Height * 0.72, 28.0, 68.0)) * expand;

            // Smooth 3-ring radial gradient elliptical mesh (center -> mid -> outer -> transparent edge)
            var verts = ImmutableArray.CreateBuilder<Vertex2>(1 + RadialSegments * 3);
            var indices = ImmutableArray.CreateBuilder<int>(RadialSegments * 15);

            ColorRgba coreCol = new(data.GlowColor.Red, data.GlowColor.Green, data.GlowColor.Blue, peakAlpha);
            ColorRgba midCol = new(data.GlowColor.Red, data.GlowColor.Green, data.GlowColor.Blue, peakAlpha * 0.56);
            ColorRgba outerCol = new(data.GlowColor.Red, data.GlowColor.Green, data.GlowColor.Blue, peakAlpha * 0.18);
            ColorRgba edgeCol = new(data.GlowColor.Red, data.GlowColor.Green, data.GlowColor.Blue, 0.0);

            verts.Add(new Vertex2(new Vector2(center.X, center.Y), new Vector2(0.5, 0.5), coreCol));

            for (int r = 0; r < 3; r++)
            {
                double frac = r switch { 0 => 0.38, 1 => 0.72, _ => 1.0 };
                ColorRgba ringCol = r switch { 0 => midCol, 1 => outerCol, _ => edgeCol };
                for (int s = 0; s < RadialSegments; s++)
                {
                    double ang = (s / (double)RadialSegments) * Tau;
                    double cos = Math.Cos(ang);
                    double sin = Math.Sin(ang);
                    verts.Add(new Vertex2(
                        new Vector2(center.X + cos * rx * frac, center.Y + sin * ry * frac),
                        new Vector2(0.5 + 0.5 * cos * frac, 0.5 + 0.5 * sin * frac),
                        ringCol));
                }
            }

            // Inner fan (center -> ring 0)
            for (int s = 0; s < RadialSegments; s++)
            {
                int next = (s + 1) % RadialSegments;
                indices.Add(0);
                indices.Add(1 + s);
                indices.Add(1 + next);
            }

            // Outer annular bands (ring 0 -> ring 1 -> ring 2)
            for (int r = 0; r < 2; r++)
            {
                int baseA = 1 + r * RadialSegments;
                int baseB = 1 + (r + 1) * RadialSegments;
                for (int s = 0; s < RadialSegments; s++)
                {
                    int next = (s + 1) % RadialSegments;
                    indices.Add(baseA + s);
                    indices.Add(baseB + s);
                    indices.Add(baseB + next);

                    indices.Add(baseA + s);
                    indices.Add(baseB + next);
                    indices.Add(baseA + next);
                }
            }

            output.DrawMesh2D(GlowOutputs[slot], new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable()), line.Target);
            slot++;
        }
    }

    private static double EvaluatePulseEnergy(long timeUs, BeatPulseBackglowData data)
    {
        double specEnergy = 0.0;
        if (data.BassSignal is { } sig && sig.Sample(timeUs) is { } rawVal)
        {
            double clamped = Math.Max(0.0, rawVal);
            specEnergy = Math.Clamp(Math.Pow(clamped * 3.8, 0.76), 0.0, 1.0);
        }

        double beatDecay = 0.0;
        if (!data.Beats.IsEmpty)
        {
            int idx = UpperBoundBeat(data.Beats, timeUs) - 1;
            if (idx >= 0)
            {
                double ageSec = (timeUs - data.Beats[idx].TimeUs) / 1_000_000.0;
                if (ageSec >= 0.0 && ageSec < 1.2)
                    beatDecay = Math.Exp(-ageSec * 4.5) * Math.Clamp(data.Beats[idx].Strength, 0.4, 1.0);
            }
        }

        double realEnergy = Math.Clamp(Math.Max(specEnergy, beatDecay * 0.85), 0.0, 1.0);
        if (realEnergy > 0.01)
            return realEnergy;

        // Deterministic fallbackBpm rhythmic breathing when no audio track is available
        double tSec = Math.Max(0.0, timeUs / 1_000_000.0);
        double beatPos = (tSec * data.FallbackBpm) / 60.0;
        double phase = beatPos - Math.Floor(beatPos);
        double kick = Math.Exp(-phase * 4.2);
        double breath = 0.5 - 0.5 * Math.Cos(phase * Tau);
        return Math.Clamp(kick * 0.78 + breath * 0.22, 0.0, 1.0);
    }

    private static int UpperBoundBeat(ImmutableArray<AudioRhythmEvent> beats, long timeUs)
    {
        int lo = 0;
        int hi = beats.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (beats[mid].TimeUs <= timeUs)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static double ComputeLineEnvelope(in VisualFrame frame, BindingId bindingId)
    {
        SourcePresentationLoad? pres = frame.Indexes.Presentations.Get(bindingId);
        if (pres is null)
            return 1.0;

        double enterAlpha = 1.0;
        long enterElapsed = frame.TimeUs - pres.RevealTimeUs;
        if (enterElapsed < EnterFadeUs)
            enterAlpha = Ease.OutCubic(Math.Clamp(enterElapsed / (double)EnterFadeUs, 0.0, 1.0));

        double exitAlpha = 1.0;
        if (pres.HideTimeUs is { } hideUs && frame.TimeUs >= hideUs)
        {
            double u = Math.Clamp((frame.TimeUs - hideUs) / (double)ExitFadeUs, 0.0, 1.0);
            exitAlpha = Math.Clamp(1.0 - u * u, 0.0, 1.0);
        }

        return Math.Clamp(enterAlpha * exitAlpha, 0.0, 1.0);
    }
}
