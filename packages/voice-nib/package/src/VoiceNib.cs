using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Slant, double Turn) : PreparedEffect;

public sealed class VoiceNib : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("slant"),
        source.Parameters.GetNumber("turn"));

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
            if (!note.Performance.IsCurrent || note.Performance.Progress is not { } u) continue;
            double x = Math.Clamp(u,0,1);
            double v = x < p.Turn ? Math.Sin(Math.PI*S(x/p.Turn)) : -.195*Math.Sin(Math.PI*(x-p.Turn)/(1-p.Turn));
            double k = -v * p.Slant * S(duration / 215) * Math.Min(1, box.Width / (.72*h));
            double pin = ink.Top + ink.Height*.70;
            output.AppendTransform(note.WithRuby, new Affine2(1, 0, k, 1, -pin*k, 0));
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
