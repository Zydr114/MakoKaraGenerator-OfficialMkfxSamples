using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record StaffScoreRibbonData(
    ColorRgba BandColor,
    double BandOpacity,
    ColorRgba StaffColor,
    ColorRgba HighlightColor,
    double StaffScale,
    double PadX,
    Path2 UnitRect,
    Path2 NoteHead,
    Path2 FlagUp,
    Path2 FlagDown,
    Path2 TrebleClef) : PreparedEffect;

public sealed class StaffScoreRibbon
    : IPureKaraokeEffect<StaffScoreRibbonData>,
      IPureVisualEffect<StaffScoreRibbonData>
{
    private const long EnterFadeUs = 220_000L;
    private const long ExitFadeUs = 240_000L;
    private const int MaxLines = 6;

    private static readonly OutputId BandOutput = new("01-band");
    private static readonly OutputId StaffOutput = new("02-staff");

    public StaffScoreRibbonData Declare(DeclareContext source)
    {
        ColorRgba bandColor = source.Parameters.GetColor("bandColor");
        double bandOpacity = Math.Clamp(source.Parameters.GetNumber("bandOpacity"), 0.05, 0.98);
        ColorRgba staffColor = source.Parameters.GetColor("staffColor");
        ColorRgba highlightColor = source.Parameters.GetColor("highlightColor");
        double staffScale = Math.Clamp(source.Parameters.GetNumber("staffScale"), 0.6, 1.5);
        double padX = Math.Clamp(source.Parameters.GetNumber("padX"), 16.0, 120.0);

        Path2 unitRect = new Path2Builder()
            .MoveTo(new Point2(0.0, 0.0))
            .LineTo(new Point2(1.0, 0.0))
            .LineTo(new Point2(1.0, 1.0))
            .LineTo(new Point2(0.0, 1.0))
            .Close()
            .Build();

        Path2 noteHead = BuildNoteHead();
        Path2 flagUp = BuildFlag(up: true);
        Path2 flagDown = BuildFlag(up: false);
        Path2 trebleClef = BuildTrebleClef();

        return new StaffScoreRibbonData(
            bandColor,
            bandOpacity,
            staffColor,
            highlightColor,
            staffScale,
            padX,
            unitRect,
            noteHead,
            flagUp,
            flagDown,
            trebleClef)
        {
            VisualOutputs =
            [
                new VisualOutputDeclaration(BandOutput, VisualPrimitiveKind.Mesh2D, VisualLayer.BehindText, 8192),
                new VisualOutputDeclaration(StaffOutput, VisualPrimitiveKind.DynamicPath, VisualLayer.BehindText, 32768),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, StaffScoreRibbonData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, StaffScoreRibbonData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var geomTokens = frame.FinalGeometry.Tokens;
        var perfTokens = frame.FinalGeometry.Presentations.TokensInBinding;

        int drawnLines = 0;
        for (int i = 0; i < lines.Length && drawnLines < MaxLines; i++)
        {
            var line = lines[i];
            var baseGeo = line.BaseGeometry;
            if (baseGeo.IsClipped)
                continue;

            Rect2 baseInk = baseGeo.InkBounds ?? baseGeo.AdvanceBounds;
            if (baseInk.Width < 2.0 || baseInk.Height < 2.0)
                continue;

            double lineAlpha = ComputeLineVisualAlpha(frame, line.Target.BindingId);
            if (lineAlpha <= 0.004)
                continue;

            // Merge all token families (including ruby above base text) in layout coordinates.
            double mergedLeft = baseInk.Left;
            double mergedTop = baseInk.Top;
            double mergedRight = baseInk.Right;
            double mergedBottom = baseInk.Bottom;

            for (int t = 0; t < geomTokens.Length; t++)
            {
                var family = geomTokens[t];
                if (family.WithRuby.BindingId != line.Target.BindingId)
                    continue;
                if (family.FamilyGeometry.InkBounds is { } full)
                {
                    if (full.Left < mergedLeft) mergedLeft = full.Left;
                    if (full.Top < mergedTop) mergedTop = full.Top;
                    if (full.Right > mergedRight) mergedRight = full.Right;
                    if (full.Bottom > mergedBottom) mergedBottom = full.Bottom;
                }
            }

            drawnLines++;

            double baseH = Math.Max(24.0, baseInk.Height);
            double baseCenterY = 0.5 * (baseInk.Top + baseInk.Bottom);
            double staffH = baseH * 0.72 * data.StaffScale;
            double step = staffH / 4.0;

            double clefH = Math.Max(staffH * 1.60, baseH * 1.12);
            double clefW = clefH * 0.54;
            double clefGap = Math.Max(14.0, baseH * 0.20);

            double padYTop = Math.Max(14.0, baseH * 0.22);
            double padYBottom = Math.Max(18.0, baseH * 0.28);
            double bandTop = Math.Min(mergedTop - padYTop, baseCenterY - clefH * 0.54);
            double bandBottom = Math.Max(mergedBottom + padYBottom, baseCenterY + clefH * 0.54);

            double innerLeft = mergedLeft - clefW - clefGap - data.PadX * 0.30;
            double innerRight = mergedRight + data.PadX * 0.50;
            double featherX = Math.Clamp(data.PadX * 0.90, 18.0, 80.0);
            double featherY = Math.Clamp((bandBottom - bandTop) * 0.16, 8.0, 22.0);

            double outerLeft = innerLeft - featherX;
            double outerRight = innerRight + featherX;
            double outerTop = bandTop - featherY;
            double outerBottom = bandBottom + featherY;

            // Compute accurate horizontal sweep cursor along the line in layout coordinates.
            double staffLeft = innerLeft + 6.0;
            double staffRight = innerRight - 6.0;
            double sweepX = ComputeSweepX(
                in frame, line, geomTokens, perfTokens, staffLeft, staffRight);
            double sweepU = staffRight > staffLeft
                ? Math.Clamp((sweepX - staffLeft) / (staffRight - staffLeft), 0.0, 1.0)
                : 0.0;

            // 1. Feathered translucent parchment/dark score backing band with subtle sung sheen.
            Mesh2D bandMesh = BuildScoreBandMesh(
                outerLeft, innerLeft, innerRight, outerRight,
                outerTop, bandTop, bandBottom, outerBottom,
                sweepX, data.BandColor, data.HighlightColor, data.BandOpacity * lineAlpha);
            output.DrawAttachedMesh2D(
                BandOutput, line.Target, bandMesh,
                GlyphAnchor.Layout, GeometryFollow.Full, inheritOpacity: true);

            // 2. Five parallel staff lines (split at sweepX for sung highlight vs unsung).
            double lineThickness = Math.Clamp(step * 0.11, 1.3, 2.8);
            ColorRgba unsungLineCol = ScaleAlpha(data.StaffColor, lineAlpha * 0.85);
            ColorRgba sungLineCol = ScaleAlpha(data.HighlightColor, lineAlpha * 0.82);

            for (int s = -2; s <= 2; s++)
            {
                double ly = baseCenterY + s * step - lineThickness * 0.5;
                if (sweepX > staffLeft + 1.0)
                {
                    double sungEnd = Math.Min(sweepX, staffRight);
                    PutRect(output, line.Target, data.UnitRect,
                        staffLeft, ly, sungEnd - staffLeft, lineThickness, sungLineCol);
                }
                if (sweepX < staffRight - 1.0)
                {
                    double unsungStart = Math.Max(sweepX, staffLeft);
                    PutRect(output, line.Target, data.UnitRect,
                        unsungStart, ly, staffRight - unsungStart, lineThickness, unsungLineCol);
                }
            }

            // 3. Subtle top & bottom ornamental rule lines aligned cleanly with staff bounds.
            double trimThickness = Math.Max(1.0, lineThickness * 0.65);
            ColorRgba trimCol = ScaleAlpha(data.StaffColor, lineAlpha * 0.30);
            PutRect(output, line.Target, data.UnitRect,
                staffLeft, bandTop + 3.0, staffRight - staffLeft, trimThickness, trimCol);
            PutRect(output, line.Target, data.UnitRect,
                staffLeft, bandBottom - 3.0 - trimThickness, staffRight - staffLeft, trimThickness, trimCol);

            // 4. Bar lines: opening bar, mid-measure dividers, and classic thin+thick final double bar.
            double staffTopY = baseCenterY - 2.0 * step;
            double staffSpanH = 4.0 * step + lineThickness;
            double barW = Math.Max(1.6, lineThickness * 1.15);

            // Opening bar before clef & double bar after clef.
            ColorRgba openCol = sweepU > 0.01 ? sungLineCol : unsungLineCol;
            PutRect(output, line.Target, data.UnitRect, staffLeft, staffTopY, barW, staffSpanH, openCol);
            double afterClefX = staffLeft + clefW + 10.0;
            if (afterClefX < staffRight - 20.0)
            {
                ColorRgba afterClefCol = sweepX >= afterClefX ? sungLineCol : unsungLineCol;
                PutRect(output, line.Target, data.UnitRect, afterClefX, staffTopY, barW * 0.85, staffSpanH,
                    ScaleAlpha(afterClefCol, 0.72));
            }

            // Intermediate measure bar lines every ~3.5 char widths.
            double bodySpan = staffRight - afterClefX;
            if (bodySpan > baseH * 3.0)
            {
                int measures = Math.Clamp((int)Math.Round(bodySpan / (baseH * 2.8)), 2, 4);
                for (int m = 1; m < measures; m++)
                {
                    double mx = afterClefX + bodySpan * (m / (double)measures);
                    ColorRgba mCol = sweepX >= mx ? sungLineCol : unsungLineCol;
                    PutRect(output, line.Target, data.UnitRect, mx, staffTopY, barW * 0.75, staffSpanH,
                        ScaleAlpha(mCol, 0.45));
                }
            }

            // Closing double bar (thin + thick).
            ColorRgba endCol = sweepU >= 0.97 ? sungLineCol : unsungLineCol;
            PutRect(output, line.Target, data.UnitRect, staffRight - barW * 3.8, staffTopY, barW * 0.85, staffSpanH, endCol);
            PutRect(output, line.Target, data.UnitRect, staffRight - barW * 1.8, staffTopY, barW * 1.8, staffSpanH, endCol);

            // 5. Treble clef at line head (blends toward highlightColor once singing begins).
            double clefX = staffLeft + 5.0;
            double clefY = baseCenterY - clefH * 0.50;
            double clefGlow = Math.Clamp(sweepU * 4.5, 0.0, 1.0);
            ColorRgba clefCol = LerpColor(
                ScaleAlpha(data.StaffColor, lineAlpha * 0.92),
                ScaleAlpha(data.HighlightColor, lineAlpha * 0.95),
                clefGlow);
            output.DrawAttachedPath(
                StaffOutput,
                line.Target,
                data.TrebleClef.Transform(new Affine2(clefW, 0.0, 0.0, clefH, clefX, clefY)),
                clefCol,
                GlyphAnchor.Layout,
                GeometryFollow.Full,
                inheritOpacity: true);

            // 6. Wavy melodic quarter & eighth notes along the staff per token.
            // Position notes slightly toward the trailing edge / inter-character spacing and vary vertical
            // pitch across lines, spaces, and upper/lower ledger range so notes stay clearly legible!
            int tokenOrder = 0;
            double headRx = Math.Clamp(step * 0.60, 5.0, 12.5);
            double headRy = headRx * 0.74;
            double stemW = Math.Max(1.8, headRx * 0.25);
            double stemH = step * 3.15;

            for (int t = 0; t < geomTokens.Length; t++)
            {
                var gt = geomTokens[t];
                if (gt.WithRuby.BindingId != line.Target.BindingId)
                    continue;

                Rect2 adv = gt.BaseGeometry.AdvanceBounds;
                if (adv.Width < 1.0)
                    continue;

                bool isCurrent = false;
                bool isSung = false;
                double tokProg = 0.0;

                for (int p = 0; p < perfTokens.Length; p++)
                {
                    var pt = perfTokens[p];
                    if (pt.WithRuby == gt.WithRuby)
                    {
                        isCurrent = pt.Performance.IsCurrent;
                        isSung = pt.Performance.IsSung;
                        tokProg = Math.Clamp(pt.Performance.Progress ?? 0.0, 0.0, 1.0);
                        break;
                    }
                }

                // Deterministic melodic wave step favoring upper/lower staff edges so notes peek gracefully
                // around the characters while still sitting along the 5-line score.
                double wave = Math.Sin(tokenOrder * 1.25 + i * 1.73) * 2.15
                            + Math.Cos(tokenOrder * 0.68) * 1.10;
                int slotStep = Math.Clamp((int)Math.Round(wave), -4, 4);
                double noteY = baseCenterY - slotStep * (step * 0.54);
                double minNoteX = afterClefX + headRx * 1.6;
                double maxNoteX = Math.Max(minNoteX, staffRight - barW * 5.2 - headRx * 1.8);
                double noteX = Math.Clamp(adv.Right - adv.Width * 0.14, minNoteX, maxNoteX);

                double pulse = isCurrent ? Math.Sin(tokProg * Math.PI) : 0.0;
                double lift = isCurrent ? (slotStep >= 0 ? -pulse * step * 0.75 : pulse * step * 0.75) : 0.0;
                double scale = isCurrent ? 1.08 + 0.26 * pulse : (isSung ? 1.02 : 0.88);
                double ny = noteY + lift;

                ColorRgba noteColor;
                if (isCurrent)
                {
                    noteColor = ScaleAlpha(data.HighlightColor, lineAlpha * (0.90 + 0.10 * pulse));
                    // Soft luminous halo behind active notehead.
                    ColorRgba haloCol = ScaleAlpha(data.HighlightColor, lineAlpha * 0.36 * (0.45 + 0.55 * pulse));
                    output.DrawAttachedPath(
                        StaffOutput,
                        line.Target,
                        data.NoteHead.Transform(new Affine2(headRx * scale * 1.75, 0.0, 0.0, headRy * scale * 1.75, noteX, ny)),
                        haloCol,
                        GlyphAnchor.Layout,
                        GeometryFollow.Full,
                        inheritOpacity: true);
                }
                else if (isSung)
                {
                    noteColor = ScaleAlpha(data.HighlightColor, lineAlpha * 0.86);
                }
                else
                {
                    noteColor = ScaleAlpha(data.StaffColor, lineAlpha * 0.34);
                }

                // Notehead
                output.DrawAttachedPath(
                    StaffOutput,
                    line.Target,
                    data.NoteHead.Transform(new Affine2(headRx * scale, 0.0, 0.0, headRy * scale, noteX, ny)),
                    noteColor,
                    GlyphAnchor.Layout,
                    GeometryFollow.Full,
                    inheritOpacity: true);

                // Stem (up on right when below middle line, down on left when on/above middle line).
                bool stemUp = slotStep <= 0;
                double curStemW = stemW * scale;
                double curStemH = stemH * scale;
                double stemX = stemUp ? (noteX + headRx * scale * 0.78 - curStemW) : (noteX - headRx * scale * 0.78);
                double stemY = stemUp ? (ny - curStemH) : ny;

                PutRect(output, line.Target, data.UnitRect, stemX, stemY, curStemW, curStemH, noteColor);

                // Alternating eighth-note flag for musical rhythm variety.
                if ((tokenOrder & 1) == 0)
                {
                    double flagW = headRx * 1.65 * scale;
                    double flagH = curStemH * 0.70;
                    if (stemUp)
                    {
                        output.DrawAttachedPath(
                            StaffOutput,
                            line.Target,
                            data.FlagUp.Transform(new Affine2(flagW, 0.0, 0.0, flagH, stemX + curStemW * 0.5, stemY)),
                            noteColor,
                            GlyphAnchor.Layout,
                            GeometryFollow.Full,
                            inheritOpacity: true);
                    }
                    else
                    {
                        output.DrawAttachedPath(
                            StaffOutput,
                            line.Target,
                            data.FlagDown.Transform(new Affine2(flagW, 0.0, 0.0, flagH, stemX + curStemW * 0.5, stemY + curStemH - flagH)),
                            noteColor,
                            GlyphAnchor.Layout,
                            GeometryFollow.Full,
                            inheritOpacity: true);
                    }
                }

                tokenOrder++;
            }
        }
    }

    private static Mesh2D BuildScoreBandMesh(
        double x0, double x1, double x2, double x3,
        double y0, double y1, double y2, double y3,
        double sweepX,
        ColorRgba bandColor,
        ColorRgba highlightColor,
        double baseAlpha)
    {
        // 16 x 4 grid so the sung highlight wash follows sweepX smoothly along the ribbon.
        const int cols = 16;
        const int rows = 4;
        var verts = ImmutableArray.CreateBuilder<Vertex2>(cols * rows);

        double totalW = Math.Max(1.0, x3 - x0);
        for (int r = 0; r < rows; r++)
        {
            double v = r / (double)(rows - 1);
            double y = r switch { 0 => y0, 1 => y1, 2 => y2, _ => y3 };
            double wy = (r == 1 || r == 2) ? 1.0 : 0.0;

            for (int c = 0; c < cols; c++)
            {
                double u = c / (double)(cols - 1);
                double x;
                double wx;
                if (c <= 2)
                {
                    double t = c / 2.0;
                    x = x0 + (x1 - x0) * t;
                    wx = t * t * (3.0 - 2.0 * t);
                }
                else if (c >= cols - 3)
                {
                    double t = (cols - 1 - c) / 2.0;
                    x = x3 - (x3 - x2) * t;
                    wx = t * t * (3.0 - 2.0 * t);
                }
                else
                {
                    double t = (c - 2) / (double)(cols - 5);
                    x = x1 + (x2 - x1) * t;
                    wx = 1.0;
                }

                // Soft warm highlight wash behind sung area, fading smoothly across sweepX.
                double sungMix = Math.Clamp(1.0 - (x - sweepX) / Math.Max(28.0, totalW * 0.08), 0.0, 1.0);
                double tintRatio = sungMix * 0.14;
                double cr = bandColor.Red + (highlightColor.Red - bandColor.Red) * tintRatio;
                double cg = bandColor.Green + (highlightColor.Green - bandColor.Green) * tintRatio;
                double cb = bandColor.Blue + (highlightColor.Blue - bandColor.Blue) * tintRatio;

                // Subtle vertical sheen at the center of the parchment band.
                double centerLift = (r == 1 || r == 2) ? 1.0 : 0.0;
                double a = Math.Clamp(bandColor.Alpha * baseAlpha * wx * wy * (0.94 + 0.06 * centerLift), 0.0, 1.0);

                verts.Add(new Vertex2(
                    new Vector2(x, y),
                    new Vector2(u, v),
                    new ColorRgba(cr, cg, cb, a)));
            }
        }

        var indices = ImmutableArray.CreateBuilder<int>((cols - 1) * (rows - 1) * 6);
        for (int r = 0; r < rows - 1; r++)
        {
            for (int c = 0; c < cols - 1; c++)
            {
                int i0 = r * cols + c;
                int i1 = i0 + 1;
                int i2 = (r + 1) * cols + c;
                int i3 = i2 + 1;
                indices.Add(i0);
                indices.Add(i1);
                indices.Add(i3);
                indices.Add(i0);
                indices.Add(i3);
                indices.Add(i2);
            }
        }

        return new Mesh2D(verts.MoveToImmutable(), indices.MoveToImmutable());
    }

    private static double ComputeSweepX(
        in VisualFrame frame,
        LineGeometrySample line,
        ImmutableArray<TokenGeometrySample> geomTokens,
        ImmutableArray<FrameToken> perfTokens,
        double staffLeft,
        double staffRight)
    {
        double lastSungRight = staffLeft;
        bool anySung = false;

        for (int t = 0; t < geomTokens.Length; t++)
        {
            var gt = geomTokens[t];
            if (gt.WithRuby.BindingId != line.Target.BindingId)
                continue;

            for (int p = 0; p < perfTokens.Length; p++)
            {
                var pt = perfTokens[p];
                if (pt.WithRuby != gt.WithRuby)
                    continue;

                Rect2 adv = gt.BaseGeometry.AdvanceBounds;
                if (pt.Performance.IsCurrent)
                {
                    double prog = Math.Clamp(pt.Performance.Progress ?? 0.0, 0.0, 1.0);
                    return adv.Left + adv.Width * prog;
                }
                if (pt.Performance.IsSung)
                {
                    anySung = true;
                    if (adv.Right > lastSungRight)
                        lastSungRight = adv.Right;
                }
                break;
            }
        }

        if (anySung)
            return Math.Clamp(lastSungRight, staffLeft, staffRight);

        var contentLine = frame.Content.GetLine(line.Target.LineId);
        if (contentLine.TimeRange is { } span && span.DurationUs > 0)
        {
            double u = Math.Clamp((frame.TimeUs - span.StartUs) / (double)span.DurationUs, 0.0, 1.0);
            return staffLeft + (staffRight - staffLeft) * u;
        }

        return staffLeft;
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

    private static void PutRect(
        VisualOutput output,
        LineTarget line,
        Path2 unitRect,
        double x,
        double y,
        double w,
        double h,
        ColorRgba color)
    {
        if (w < 0.25 || h < 0.25 || color.Alpha < 0.003)
            return;

        output.DrawAttachedPath(
            StaffOutput,
            line,
            unitRect.Transform(new Affine2(w, 0.0, 0.0, h, x, y)),
            color,
            GlyphAnchor.Layout,
            GeometryFollow.Full,
            inheritOpacity: true);
    }

    private static ColorRgba ScaleAlpha(ColorRgba c, double alphaMul)
        => new(c.Red, c.Green, c.Blue, Math.Clamp(c.Alpha * alphaMul, 0.0, 1.0));

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new ColorRgba(
            a.Red + (b.Red - a.Red) * t,
            a.Green + (b.Green - a.Green) * t,
            a.Blue + (b.Blue - a.Blue) * t,
            Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * t, 0.0, 1.0));
    }

    private static Path2 BuildNoteHead()
    {
        // Tilted oval notehead centered at (0, 0) within [-1, 1] x [-1, 1].
        const int segs = 20;
        const double tilt = -0.44;
        double cosT = Math.Cos(tilt);
        double sinT = Math.Sin(tilt);

        var b = new Path2Builder();
        for (int i = 0; i < segs; i++)
        {
            double a = (i / (double)segs) * Math.PI * 2.0;
            double lx = Math.Cos(a);
            double ly = Math.Sin(a) * 0.78;
            double rx = lx * cosT - ly * sinT;
            double ry = lx * sinT + ly * cosT;
            if (i == 0)
                b.MoveTo(new Point2(rx, ry));
            else
                b.LineTo(new Point2(rx, ry));
        }
        return b.Close().Build();
    }

    private static Path2 BuildFlag(bool up)
    {
        var b = new Path2Builder();
        if (up)
        {
            b.MoveTo(new Point2(0.0, 0.0))
             .CubicTo(new Point2(0.28, 0.20), new Point2(1.00, 0.36), new Point2(0.84, 0.86))
             .CubicTo(new Point2(0.80, 0.96), new Point2(0.66, 0.98), new Point2(0.70, 0.84))
             .CubicTo(new Point2(0.82, 0.48), new Point2(0.26, 0.36), new Point2(0.0, 0.24))
             .Close();
        }
        else
        {
            b.MoveTo(new Point2(0.0, 1.0))
             .CubicTo(new Point2(0.28, 0.80), new Point2(1.00, 0.64), new Point2(0.84, 0.14))
             .CubicTo(new Point2(0.80, 0.04), new Point2(0.66, 0.02), new Point2(0.70, 0.16))
             .CubicTo(new Point2(0.82, 0.52), new Point2(0.26, 0.64), new Point2(0.0, 0.76))
             .Close();
        }
        return b.Build();
    }

    private static Path2 BuildTrebleClef()
    {
        // Trace the calligraphic G-clef centerline inside [0, 1] x [0, 1] and expand into a clean closed stroke.
        Path2 centerline = new Path2Builder()
            .MoveTo(new Point2(0.56, 0.56))
            .CubicTo(new Point2(0.42, 0.56), new Point2(0.37, 0.70), new Point2(0.50, 0.76))
            .CubicTo(new Point2(0.66, 0.83), new Point2(0.86, 0.72), new Point2(0.84, 0.55))
            .CubicTo(new Point2(0.81, 0.38), new Point2(0.56, 0.34), new Point2(0.34, 0.44))
            .CubicTo(new Point2(0.14, 0.54), new Point2(0.15, 0.79), new Point2(0.44, 0.82))
            .CubicTo(new Point2(0.68, 0.84), new Point2(0.78, 0.66), new Point2(0.72, 0.42))
            .CubicTo(new Point2(0.64, 0.16), new Point2(0.70, 0.05), new Point2(0.58, 0.04))
            .CubicTo(new Point2(0.44, 0.03), new Point2(0.42, 0.24), new Point2(0.48, 0.48))
            .LineTo(new Point2(0.54, 0.86))
            .CubicTo(new Point2(0.56, 0.96), new Point2(0.42, 0.99), new Point2(0.32, 0.94))
            .CubicTo(new Point2(0.24, 0.90), new Point2(0.26, 0.83), new Point2(0.34, 0.85))
            .Build();

        ImmutableArray<PathSample> samples = centerline.Resample(96);
        var builder = new Path2Builder();

        var leftPts = ImmutableArray.CreateBuilder<Point2>(samples.Length);
        var rightPts = ImmutableArray.CreateBuilder<Point2>(samples.Length);

        for (int i = 0; i < samples.Length; i++)
        {
            double t = i / (double)(samples.Length - 1);
            // Calligraphic width modulation along the clef curve.
            double hw = 0.022 + 0.020 * Math.Sin(Math.PI * t) + 0.012 * Math.Sin(Math.PI * 3.0 * t) * Math.Sin(Math.PI * 3.0 * t);
            if (i < 6)
                hw *= (0.35 + 0.65 * (i / 6.0));
            if (i > samples.Length - 7)
                hw *= (0.45 + 0.55 * ((samples.Length - 1 - i) / 6.0));

            Point2 p = samples[i].Position;
            Vector2 n = samples[i].Normal;
            leftPts.Add(new Point2(p.X + n.X * hw, p.Y + n.Y * hw));
            rightPts.Add(new Point2(p.X - n.X * hw, p.Y - n.Y * hw));
        }

        builder.MoveTo(leftPts[0]);
        for (int i = 1; i < leftPts.Count; i++)
            builder.LineTo(leftPts[i]);
        for (int i = rightPts.Count - 1; i >= 0; i--)
            builder.LineTo(rightPts[i]);
        builder.Close();

        // Add terminal dot at the bottom tail curl.
        const double cx = 0.33;
        const double cy = 0.87;
        const double r = 0.052;
        builder.MoveTo(new Point2(cx + r, cy));
        for (int k = 1; k < 12; k++)
        {
            double ang = (k / 12.0) * Math.PI * 2.0;
            builder.LineTo(new Point2(cx + Math.Cos(ang) * r, cy + Math.Sin(ang) * r));
        }
        builder.Close();

        return builder.Build();
    }
}
