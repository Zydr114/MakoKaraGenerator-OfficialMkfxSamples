using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Rise, double Overlap) : PreparedEffect;

public sealed class VoicePortamento : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("rise"),
        source.Parameters.GetNumber("overlap"));

    public void Evaluate(in TextFrame frame, Settings p, TextOutput output)
    {
        foreach (var note in frame.Presentations.TokensInBinding)
        {
            if (note.Performance.TimeRange is not { } span || span.DurationUs <= 0) continue;
            var geo = frame.Text.Get(note.BaseOnly);
            if (geo?.InkBounds is not { } ink || !geo.CanTransformIndependently) continue;
            var box = geo.AdvanceBounds;
            double h = box.Height;
            if (h < 1 || box.Width < 1) continue;
            double ms = (frame.TimeUs - span.StartUs) * .001;
            double duration = span.DurationUs * .001;
            double w = p.Overlap;
            if (ms < -w * .55 || ms > duration + w * .76) continue;
            double lead = S(ms / w + .55);
            double tail = S((duration - ms) / w + .76);
            double lift = h * p.Rise * lead * tail * (.45 + .55*S(duration/300));
            output.AppendTransform(note.WithRuby, Affine2.Translation(0, -lift));
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
