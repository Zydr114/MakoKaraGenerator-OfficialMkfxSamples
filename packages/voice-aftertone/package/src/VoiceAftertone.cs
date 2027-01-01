using System;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record Settings(double Scale, double Opacity, double Wait) : PreparedEffect;

public sealed class VoiceAftertone : IPureKaraokeEffect<Settings>
{
    public Settings Declare(DeclareContext source) => new(
        source.Parameters.GetNumber("scale"),
        source.Parameters.GetNumber("opacity"),
        source.Parameters.GetNumber("wait"));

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
            double u = S((ms-duration-p.Wait)/320);
            if (u<=0) continue;
            var pivot = new Point2(box.Center.X, ink.Bottom);
            output.AppendTransform(note.WithRuby,Affine2.ScaleAt(1+(p.Scale-1)*u,pivot));
            output.MultiplyOpacity(note.WithRuby,1-(1-p.Opacity)*u);
        }
    }

    private static double S(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
