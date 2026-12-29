using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record SoftGroundShadowData(
    double SkewAngleDeg,
    double OffsetDistancePx,
    double ShadowOpacity,
    double VerticalScale,
    ColorRgba ShadowColor) : PreparedEffect;

public sealed class SoftGroundShadow
    : IPureKaraokeEffect<SoftGroundShadowData>,
      IPureVisualEffect<SoftGroundShadowData>
{
    private const int MaxLineSlots = 4;
    private const int MeshCols = 4;
    private const int MeshRows = 6;

    private static readonly ImmutableArray<OutputId> ShadowOutputs =
    [
        new OutputId("shadow-0"),
        new OutputId("shadow-1"),
        new OutputId("shadow-2"),
        new OutputId("shadow-3"),
    ];

    public SoftGroundShadowData Declare(DeclareContext source)
    {
        double skewAngleDeg = Math.Clamp(source.Parameters.GetNumber("skewAngleDeg"), -55.0, 55.0);
        double offsetDistancePx = Math.Clamp(source.Parameters.GetNumber("offsetDistancePx"), 0.0, 48.0);
        double shadowOpacity = Math.Clamp(source.Parameters.GetNumber("shadowOpacity"), 0.05, 0.90);
        double verticalScale = Math.Clamp(source.Parameters.GetNumber("verticalScale"), 0.10, 0.85);
        ColorRgba shadowColor = source.Parameters.GetColor("shadowColor");

        return new SoftGroundShadowData(
            skewAngleDeg,
            offsetDistancePx,
            shadowOpacity,
            verticalScale,
            shadowColor)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(ShadowOutputs[0], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 2048),
                new VisualOutputDeclaration(ShadowOutputs[1], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 2048),
                new VisualOutputDeclaration(ShadowOutputs[2], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 2048),
                new VisualOutputDeclaration(ShadowOutputs[3], VisualPrimitiveKind.TextSurface, VisualLayer.BehindText, 2048),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, SoftGroundShadowData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, SoftGroundShadowData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        double skewRad = data.SkewAngleDeg * Math.PI / 180.0;
        double tanSkew = Math.Clamp(Math.Tan(skewRad), -1.8, 1.8);
        double sinSkew = Math.Sin(skewRad);

        int slot = 0;
        for (int l = 0; l < lines.Length && slot < MaxLineSlots; l++)
        {
            var line = lines[l];
            if (line.BaseGeometry.IsClipped)
                continue;

            TextSurface surface = frame.TextSurfaces.Get(line.Target, TextSurfaceParts.All);
            Rect2 sb = surface.Bounds;
            if (sb.Width <= 2.0 || sb.Height <= 2.0)
                continue;

            double baselineY = line.BaseGeometry.MapPoint(line.BaseGeometry.Baseline).Y;
            double groundY = Math.Max(baselineY + 2.0, sb.Bottom - 2.0) + data.OffsetDistancePx * 0.28;
            double shadowH = Math.Max(4.0, sb.Height * Math.Max(0.08, data.VerticalScale));
            double shearTotalX = tanSkew * shadowH;
            double baseOffsetX = data.OffsetDistancePx * sinSkew * 0.65;

            // 5-tap soft penumbra sub-meshes packed into one Mesh2D per line slot
            const int tapCount = 5;
            int vertsPerTap = (MeshRows + 1) * (MeshCols + 1);
            int idxPerTap = MeshRows * MeshCols * 6;
            var verts = ImmutableArray.CreateBuilder<Vertex2>(tapCount * vertsPerTap);
            var indices = ImmutableArray.CreateBuilder<int>(tapCount * idxPerTap);

            for (int tap = 0; tap < tapCount; tap++)
            {
                double tapWeight = tap == 0 ? 0.36 : 0.16;
                double tapDirX = tap switch { 1 => -1.0, 2 => 1.0, 3 => -0.7, 4 => 0.7, _ => 0.0 };
                double tapDirY = tap switch { 1 => -0.45, 2 => -0.45, 3 => 0.55, 4 => 0.55, _ => 0.0 };

                int baseVert = verts.Count;
                for (int r = 0; r <= MeshRows; r++)
                {
                    double ty = r / (double)MeshRows;
                    double uvY = 1.0 - ty;
                    double depthFade = Math.Pow(Math.Max(0.0, 1.0 - ty), 1.45);
                    double alpha = Math.Clamp(data.ShadowColor.Alpha * data.ShadowOpacity * tapWeight * depthFade, 0.0, 1.0);
                    ColorRgba vertCol = new(data.ShadowColor.Red, data.ShadowColor.Green, data.ShadowColor.Blue, alpha);

                    double spread = 1.2 + 4.4 * ty;
                    double y = groundY + ty * shadowH + tapDirY * spread * 0.65;
                    double rowShiftX = baseOffsetX + ty * shearTotalX + tapDirX * spread;

                    for (int c = 0; c <= MeshCols; c++)
                    {
                        double tx = c / (double)MeshCols;
                        double x = sb.Left + tx * sb.Width + rowShiftX;
                        verts.Add(new Vertex2(new Vector2(x, y), new Vector2(tx, uvY), vertCol));
                    }
                }

                int stride = MeshCols + 1;
                for (int r = 0; r < MeshRows; r++)
                {
                    for (int c = 0; c < MeshCols; c++)
                    {
                        int i0 = baseVert + r * stride + c;
                        int i1 = i0 + 1;
                        int i2 = baseVert + (r + 1) * stride + c;
                        int i3 = i2 + 1;

                        indices.Add(i0);
                        indices.Add(i1);
                        indices.Add(i3);

                        indices.Add(i0);
                        indices.Add(i3);
                        indices.Add(i2);
                    }
                }
            }

            output.DrawMesh2D(ShadowOutputs[slot], new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable()), surface);
            slot++;
        }
    }
}
