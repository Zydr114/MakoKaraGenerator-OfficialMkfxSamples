using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Reach, double Release) : PreparedEffect;

public sealed class VoiceReeds : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("reach"),
        source.Parameters.GetNumber("release"));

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
            if (ms<0 || ms>p.Release) continue;
            double a = Math.Min(61,p.Release*.34);
            double e = S(ms/a)*(1-S((ms-a)/(p.Release-a)));
            double d = p.Reach * e * S(duration/97) * (1-.60*S((duration-180)/470));
            output.AppendTransform(note.WithRuby,new Affine2(1,0,0,1+d,0,-d*ink.Bottom));
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
