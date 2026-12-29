using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record BackdropSoftRibbonData(
    ColorRgba RibbonColor,
    double RibbonOpacity,
    double PadY,
    double FeatherX) : PreparedEffect;

public sealed class BackdropSoftRibbon
    : IPureKaraokeEffect<BackdropSoftRibbonData>,
      IPureVisualEffect<BackdropSoftRibbonData>
{
    private const int MaxLineSlots = 4;
    private const long EnterFadeUs = 220_000L;
    private const long ExitFadeUs = 260_000L;

    private static readonly ImmutableArray<OutputId> RibbonOutputs =
    [
        new OutputId("ribbon-0"),
        new OutputId("ribbon-1"),
        new OutputId("ribbon-2"),
        new OutputId("ribbon-3"),
    ];

    public BackdropSoftRibbonData Declare(DeclareContext source)
    {
        ColorRgba ribbonColor = source.Parameters.GetColor("ribbonColor");
        double ribbonOpacity = Math.Clamp(source.Parameters.GetNumber("ribbonOpacity"), 0.05, 0.95);
        double padY = Math.Clamp(source.Parameters.GetNumber("padY"), 2.0, 48.0);
        double featherX = Math.Clamp(source.Parameters.GetNumber("featherX"), 12.0, 160.0);

        return new BackdropSoftRibbonData(ribbonColor, ribbonOpacity, padY, featherX)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(RibbonOutputs[0], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(RibbonOutputs[1], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(RibbonOutputs[2], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
                new VisualOutputDeclaration(RibbonOutputs[3], VisualPrimitiveKind.Mesh2D, VisualLayer.BehindLine, 64),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, BackdropSoftRibbonData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, BackdropSoftRibbonData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        int slot = 0;

        for (int i = 0; i < lines.Length && slot < MaxLineSlots; i++)
        {
            var line = lines[i];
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

            double coreAlpha = Math.Clamp(data.RibbonColor.Alpha * data.RibbonOpacity * lineAlpha, 0.0, 1.0);
            if (coreAlpha <= 0.005)
                continue;

            double innerPadX = Math.Max(8.0, data.FeatherX * 0.20);
            double x0 = worldRect.Left - innerPadX - data.FeatherX;
            double x1 = worldRect.Left - innerPadX;
            double x2 = worldRect.Right + innerPadX;
            double x3 = worldRect.Right + innerPadX + data.FeatherX;

            double y0 = worldRect.Top - data.PadY;
            double y1 = worldRect.Top - data.PadY * 0.25;
            double y2 = worldRect.Bottom + data.PadY * 0.25;
            double y3 = worldRect.Bottom + data.PadY;

            var verts = ImmutableArray.CreateBuilder<Vertex2>(16);
            for (int r = 0; r < 4; r++)
            {
                double v = r / 3.0;
                double y = r switch { 0 => y0, 1 => y1, 2 => y2, _ => y3 };
                double wy = (r == 1 || r == 2) ? 1.0 : 0.0;
                for (int c = 0; c < 4; c++)
                {
                    double u = c / 3.0;
                    double x = c switch { 0 => x0, 1 => x1, 2 => x2, _ => x3 };
                    double wx = (c == 1 || c == 2) ? 1.0 : 0.0;
                    double a = Math.Clamp(coreAlpha * wx * wy, 0.0, 1.0);
                    verts.Add(new Vertex2(
                        new Vector2(x, y),
                        new Vector2(u, v),
                        new ColorRgba(data.RibbonColor.Red, data.RibbonColor.Green, data.RibbonColor.Blue, a)));
                }
            }

            var indices = ImmutableArray.CreateBuilder<int>(54);
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int i0 = r * 4 + c;
                    int i1 = i0 + 1;
                    int i2 = (r + 1) * 4 + c;
                    int i3 = i2 + 1;
                    indices.Add(i0);
                    indices.Add(i1);
                    indices.Add(i3);
                    indices.Add(i0);
                    indices.Add(i3);
                    indices.Add(i2);
                }
            }

            var mesh = new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
            output.DrawMesh2D(RibbonOutputs[slot], mesh, line.Target);
            slot++;
        }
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
}
