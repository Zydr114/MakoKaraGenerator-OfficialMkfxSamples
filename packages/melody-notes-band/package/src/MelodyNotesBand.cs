using System;
using System.Collections.Immutable;
using MakoKaraGenerator.Scripting;
using MakoKaraGenerator.Scripting.V2;

public sealed record MelodyNotesBandData(
    ColorRgba BandColor,
    double BandOpacity,
    ColorRgba NotePrimaryColor,
    ColorRgba NoteSecondaryColor,
    double NoteSize,
    double BounceAmp,
    double FeatherX,
    Path2 UnitRect,
    Path2 EighthNote,
    Path2 DoubleSixteenthNote) : PreparedEffect;

public sealed class MelodyNotesBand
    : IPureKaraokeEffect<MelodyNotesBandData>,
      IPureVisualEffect<MelodyNotesBandData>
{
    private const long EnterFadeUs = 220_000L;
    private const long ExitFadeUs = 240_000L;
    private const double NoteLifetimeSec = 1.65;
    private const int MaxLines = 6;

    private static readonly OutputId BandOutput = new("01-band");
    private static readonly OutputId MelodyOutput = new("02-melody");
    private static readonly EmitterId SparksEmitter = new("noteSparks");

    public MelodyNotesBandData Declare(DeclareContext source)
    {
        ColorRgba bandColor = source.Parameters.GetColor("bandColor");
        double bandOpacity = Math.Clamp(source.Parameters.GetNumber("bandOpacity"), 0.05, 0.95);
        ColorRgba notePrimary = source.Parameters.GetColor("notePrimaryColor");
        ColorRgba noteSecondary = source.Parameters.GetColor("noteSecondaryColor");
        double noteSize = Math.Clamp(source.Parameters.GetNumber("noteSize"), 12.0, 42.0);
        double bounceAmp = Math.Clamp(source.Parameters.GetNumber("bounceAmp"), 8.0, 60.0);
        double featherX = Math.Clamp(source.Parameters.GetNumber("featherX"), 16.0, 160.0);

        Path2 unitRect = new Path2Builder()
            .MoveTo(new Point2(0.0, 0.0))
            .LineTo(new Point2(1.0, 0.0))
            .LineTo(new Point2(1.0, 1.0))
            .LineTo(new Point2(0.0, 1.0))
            .Close()
            .Build();

        Path2 eighthNote = BuildEighthNote();
        Path2 doubleSixteenth = BuildDoubleSixteenthNote();

        // Schedule delicate burst shimmer dots on every TokenStarted event.
        var range = new TimeRange(0, source.ProjectDurationUs ?? 60_000_000);
        var tokenStarts = source.Timeline.GetRange(
            new TimelineSelector(TimelineEventKind.TokenStarted), range);

        var primarySpec = new ParticleSpec
        {
            LifetimeUs = 850_000,
            SizePx = 6.5,
            Color = new ColorRgba(notePrimary.Red, notePrimary.Green, notePrimary.Blue, notePrimary.Alpha * 0.84),
            SeedStreamKey = "noteSparksPrimary",
            SpreadPx = 26.0,
            Velocity = new Vector2(0.0, -38.0),
            Layer = OverlayLayer.BehindText,
            Rendering = ParticleRenderMode.Dots,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, 16.0),
                Opacity = new ParticleAgeCurve(0.90, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        var secondarySpec = new ParticleSpec
        {
            LifetimeUs = 850_000,
            SizePx = 6.5,
            Color = new ColorRgba(noteSecondary.Red, noteSecondary.Green, noteSecondary.Blue, noteSecondary.Alpha * 0.84),
            SeedStreamKey = "noteSparksSecondary",
            SpreadPx = 26.0,
            Velocity = new Vector2(0.0, 34.0),
            Layer = OverlayLayer.BehindText,
            Rendering = ParticleRenderMode.Dots,
            Motion = new ParticleMotion
            {
                Acceleration = new Vector2(0.0, -14.0),
                Opacity = new ParticleAgeCurve(0.90, 0.0, Curves.EaseOutCurve),
                Size = new ParticleAgeCurve(1.0, 0.25, Curves.LinearCurve),
            },
        };

        var burstRows = ImmutableArray.CreateBuilder<BurstEventRow>(tokenStarts.Length);
        for (int i = 0; i < tokenStarts.Length; i++)
        {
            if (tokenStarts[i] is TokenPerformanceEvent tokEv)
            {
                burstRows.Add(new BurstEventRow(
                    tokEv.EventId,
                    Count: 5,
                    new BurstAnchor.SourceToken(tokEv.TokenId),
                    (i & 1) == 0 ? primarySpec : secondarySpec));
            }
        }

        var schedule = new ParticleSchedule(
            ImmutableArray<CursorEmissionPlan>.Empty,
            [new EventBurstPlan(SparksEmitter, new TimelineSelector(TimelineEventKind.TokenStarted), burstRows.ToImmutable())]);

        return new MelodyNotesBandData(
            bandColor,
            bandOpacity,
            notePrimary,
            noteSecondary,
            noteSize,
            bounceAmp,
            featherX,
            unitRect,
            eighthNote,
            doubleSixteenth)
        {
            Particles = schedule,
            VisualOutputs =
            [
                new VisualOutputDeclaration(BandOutput, VisualPrimitiveKind.Mesh2D, VisualLayer.BehindText, 8192),
                new VisualOutputDeclaration(MelodyOutput, VisualPrimitiveKind.DynamicPath, VisualLayer.BehindText, 32768),
            ],
        };
    }

    public void Evaluate(in TextFrame frame, MelodyNotesBandData data, TextOutput output)
    {
    }

    public void EvaluateVisuals(in VisualFrame frame, MelodyNotesBandData data, VisualOutput output)
    {
        var lines = frame.FinalGeometry.Lines;
        var geomTokens = frame.FinalGeometry.Tokens;
        var perfTokens = frame.FinalGeometry.Presentations.TokensInBinding;
        double timeSec = frame.TimeUs / 1_000_000.0;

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

            // Merge token family ink bounds (including ruby above base text) in layout coordinates.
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
            double padYTop = Math.Max(14.0, baseH * 0.18);
            double padYBottom = Math.Max(16.0, baseH * 0.22);

            double bandTop = mergedTop - padYTop;
            double bandBottom = mergedBottom + padYBottom;
            double innerLeft = mergedLeft - Math.Max(14.0, data.FeatherX * 0.22);
            double innerRight = mergedRight + Math.Max(14.0, data.FeatherX * 0.22);
            double outerLeft = innerLeft - data.FeatherX;
            double outerRight = innerRight + data.FeatherX;
            double featherY = Math.Clamp((bandBottom - bandTop) * 0.20, 10.0, 26.0);
            double outerTop = bandTop - featherY;
            double outerBottom = bandBottom + featherY;

            double sweepX = ComputeSweepX(in frame, line, geomTokens, perfTokens, innerLeft, innerRight);

            // 1. Soft feathered gradient band with subtle active melodic aura near sweepX.
            Mesh2D bandMesh = BuildMelodyBandMesh(
                outerLeft, innerLeft, innerRight, outerRight,
                outerTop, bandTop, bandBottom, outerBottom,
                sweepX,
                data.BandColor,
                data.NotePrimaryColor,
                data.NoteSecondaryColor,
                data.BandOpacity * lineAlpha,
                timeSec);
            output.DrawAttachedMesh2D(
                BandOutput, line.Target, bandMesh,
                GlyphAnchor.Layout, GeometryFollow.Full, inheritOpacity: true);

            // 2. Delicate wavy melodic contour polyline spanning the band.
            const int waveSegs = 48;
            double lineStart = innerLeft - data.FeatherX * 0.35;
            double lineEnd = innerRight + data.FeatherX * 0.35;
            double waveAmp = Math.Max(6.0, baseH * 0.16);
            double lineThick = Math.Clamp(baseH * 0.024, 1.4, 2.5);

            double prevX = lineStart;
            double prevY = baseCenterY + Math.Sin(-timeSec * 2.4 + i * 1.4) * waveAmp * 0.65
                         + Math.Cos(timeSec * 1.5) * waveAmp * 0.24;

            for (int s = 1; s <= waveSegs; s++)
            {
                double u = s / (double)waveSegs;
                double curX = lineStart + (lineEnd - lineStart) * u;
                double curY = baseCenterY
                    + Math.Sin(u * Math.PI * 3.0 - timeSec * 2.4 + i * 1.4) * waveAmp * 0.65
                    + Math.Cos(u * Math.PI * 5.0 + timeSec * 1.5) * waveAmp * 0.24;

                double endFade = Math.Sin(u * Math.PI);
                double edgeAlpha = Math.Clamp(endFade * 2.4, 0.0, 1.0);
                double sungBlend = Math.Clamp(1.0 - (curX - sweepX) / 48.0, 0.0, 1.0);

                ColorRgba waveCol = LerpColor(
                    ScaleAlpha(data.NotePrimaryColor, lineAlpha * 0.28 * edgeAlpha),
                    ScaleAlpha(data.NoteSecondaryColor, lineAlpha * 0.68 * edgeAlpha),
                    sungBlend);

                DrawSegmentRect(output, line.Target, data.UnitRect, prevX, prevY, curX, curY, lineThick, waveCol);
                prevX = curX;
                prevY = curY;
            }

            // 3. Leaping musical note silhouettes driven by Token.Performance.
            int tokenOrder = 0;
            for (int t = 0; t < geomTokens.Length; t++)
            {
                var gt = geomTokens[t];
                if (gt.WithRuby.BindingId != line.Target.BindingId)
                    continue;

                Rect2 adv = gt.BaseGeometry.AdvanceBounds;
                if (adv.Width < 1.0)
                    continue;

                long? elapsedUs = null;
                bool isCurrent = false;
                double tokProg = 0.0;

                for (int p = 0; p < perfTokens.Length; p++)
                {
                    var pt = perfTokens[p];
                    if (pt.WithRuby == gt.WithRuby)
                    {
                        elapsedUs = pt.Performance.ElapsedUs;
                        isCurrent = pt.Performance.IsCurrent;
                        tokProg = Math.Clamp(pt.Performance.Progress ?? 0.0, 0.0, 1.0);
                        break;
                    }
                }

                if (elapsedUs is { } elUs && elUs >= 0)
                {
                    double ageSec = elUs / 1_000_000.0;
                    if (ageSec <= NoteLifetimeSec)
                    {
                        double lifeU = Math.Clamp(ageSec / NoteLifetimeSec, 0.0, 1.0);
                        double launch = 1.0 - Math.Exp(-8.5 * ageSec) * Math.Cos(ageSec * 7.5);
                        launch = Math.Clamp(launch, 0.0, 1.25);

                        double fadeIn = Math.Clamp(ageSec / 0.07, 0.0, 1.0);
                        double fadeOut = lifeU < 0.55 ? 1.0 : Math.Clamp(1.0 - (lifeU - 0.55) / 0.45, 0.0, 1.0);
                        double noteAlpha = lineAlpha * fadeIn * fadeOut * fadeOut;

                        if (noteAlpha > 0.008)
                        {
                            bool goUp = (tokenOrder & 1) == 0;
                            double dir = goUp ? -1.0 : 1.0;
                            double phase = tokenOrder * 1.37 + i * 2.11;

                            double swayX = Math.Sin(ageSec * 4.6 + phase) * 7.5;
                            double bobY = Math.Cos(ageSec * 5.4 + phase) * 4.0;
                            double anchorY = goUp ? (mergedTop - 4.0) : (mergedBottom + 4.0);

                            double leapDist = data.BounceAmp * (0.72 + 0.32 * (0.5 + 0.5 * Math.Sin(phase))) * launch;
                            double noteX = adv.Center.X + swayX;
                            double noteY = anchorY + dir * leapDist + bobY;

                            double rot = Math.Sin(ageSec * 4.8 + phase) * 0.24;
                            double scalePulse = isCurrent ? (1.0 + 0.20 * Math.Sin(tokProg * Math.PI)) : (0.94 + 0.08 * (1.0 - lifeU));
                            double size = data.NoteSize * scalePulse;

                            ColorRgba baseNoteCol = (tokenOrder % 3 == 0) ? data.NoteSecondaryColor : data.NotePrimaryColor;
                            ColorRgba mainCol = ScaleAlpha(baseNoteCol, noteAlpha * 0.94);
                            ColorRgba haloCol = ScaleAlpha(baseNoteCol, noteAlpha * 0.28);

                            Path2 noteShape = (tokenOrder & 1) == 0 ? data.EighthNote : data.DoubleSixteenthNote;
                            double aspectW = (tokenOrder & 1) == 0 ? size : size * 1.24;

                            // Soft halo glow silhouette + crisp foreground note silhouette.
                            Affine2 haloXform = BuildRotScaleTranslate(aspectW * 1.42, size * 1.42, rot, noteX, noteY);
                            output.DrawAttachedPath(
                                MelodyOutput, line.Target, noteShape.Transform(haloXform), haloCol,
                                GlyphAnchor.Layout, GeometryFollow.Full, inheritOpacity: true);

                            Affine2 mainXform = BuildRotScaleTranslate(aspectW, size, rot, noteX, noteY);
                            output.DrawAttachedPath(
                                MelodyOutput, line.Target, noteShape.Transform(mainXform), mainCol,
                                GlyphAnchor.Layout, GeometryFollow.Full, inheritOpacity: true);
                        }
                    }
                }

                tokenOrder++;
            }
        }
    }

    private static Mesh2D BuildMelodyBandMesh(
        double x0, double x1, double x2, double x3,
        double y0, double y1, double y2, double y3,
        double sweepX,
        ColorRgba bandColor,
        ColorRgba primaryAccent,
        ColorRgba secondaryAccent,
        double baseAlpha,
        double timeSec)
    {
        const int cols = 20;
        const int rows = 5;
        var verts = ImmutableArray.CreateBuilder<Vertex2>(cols * rows);
        double totalW = Math.Max(1.0, x3 - x0);

        for (int r = 0; r < rows; r++)
        {
            double v = r / (double)(rows - 1);
            double y = r switch
            {
                0 => y0,
                1 => y1,
                2 => 0.5 * (y1 + y2),
                3 => y2,
                _ => y3
            };
            double wy = r switch
            {
                0 => 0.0,
                1 => 0.88,
                2 => 1.0,
                3 => 0.88,
                _ => 0.0
            };

            for (int c = 0; c < cols; c++)
            {
                double u = c / (double)(cols - 1);
                double x;
                double wx;
                if (c <= 3)
                {
                    double t = c / 3.0;
                    x = x0 + (x1 - x0) * t;
                    wx = t * t * (3.0 - 2.0 * t);
                }
                else if (c >= cols - 4)
                {
                    double t = (cols - 1 - c) / 3.0;
                    x = x3 - (x3 - x2) * t;
                    wx = t * t * (3.0 - 2.0 * t);
                }
                else
                {
                    double t = (c - 3) / (double)(cols - 7);
                    x = x1 + (x2 - x1) * t;
                    wx = 1.0;
                }

                // Subtle dual-tone gradient shimmer across the band + gentle bloom at sweepX.
                double gradMix = 0.5 + 0.5 * Math.Sin(u * Math.PI * 1.4 - timeSec * 1.3);
                ColorRgba accent = LerpColor(primaryAccent, secondaryAccent, gradMix);

                double distSweep = Math.Abs(x - sweepX) / Math.Max(40.0, totalW * 0.14);
                double sweepGlow = Math.Exp(-distSweep * distSweep);
                double tintRatio = 0.10 + 0.18 * sweepGlow;

                double cr = bandColor.Red + (accent.Red - bandColor.Red) * tintRatio;
                double cg = bandColor.Green + (accent.Green - bandColor.Green) * tintRatio;
                double cb = bandColor.Blue + (accent.Blue - bandColor.Blue) * tintRatio;

                double a = Math.Clamp(bandColor.Alpha * baseAlpha * wx * wy * (0.94 + 0.12 * sweepGlow), 0.0, 1.0);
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
        double left,
        double right)
    {
        double lastRight = left;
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
                    if (adv.Right > lastRight)
                        lastRight = adv.Right;
                }
                break;
            }
        }

        if (anySung)
            return Math.Clamp(lastRight, left, right);

        var contentLine = frame.Content.GetLine(line.Target.LineId);
        if (contentLine.TimeRange is { } span && span.DurationUs > 0)
        {
            double u = Math.Clamp((frame.TimeUs - span.StartUs) / (double)span.DurationUs, 0.0, 1.0);
            return left + (right - left) * u;
        }

        return left;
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

    private static void DrawSegmentRect(
        VisualOutput output,
        LineTarget line,
        Path2 unitRect,
        double x0,
        double y0,
        double x1,
        double y1,
        double thickness,
        ColorRgba color)
    {
        if (color.Alpha < 0.003)
            return;

        double dx = x1 - x0;
        double dy = y1 - y0;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.25)
            return;

        double nx = -dy / len;
        double ny = dx / len;
        double ox = x0 - nx * (thickness * 0.5);
        double oy = y0 - ny * (thickness * 0.5);

        Affine2 m = new(dx, dy, nx * thickness, ny * thickness, ox, oy);
        output.DrawAttachedPath(
            MelodyOutput, line, unitRect.Transform(m), color,
            GlyphAnchor.Layout, GeometryFollow.Full, inheritOpacity: true);
    }

    private static Affine2 BuildRotScaleTranslate(double sx, double sy, double rad, double tx, double ty)
    {
        double c = Math.Cos(rad);
        double s = Math.Sin(rad);
        return new Affine2(sx * c, sx * s, -sy * s, sy * c, tx, ty);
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

    private static Path2 BuildEighthNote()
    {
        // Centered at (0, 0) within [-0.5, 0.5] x [-0.5, 0.5].
        var b = new Path2Builder();
        AddTiltedOval(b, cx: -0.14, cy: 0.28, rx: 0.22, ry: 0.16, tilt: -0.42);
        // Vertical stem
        b.MoveTo(new Point2(0.01, 0.26))
         .LineTo(new Point2(0.09, 0.26))
         .LineTo(new Point2(0.09, -0.44))
         .LineTo(new Point2(0.01, -0.44))
         .Close();
        // Curved eighth flag
        b.MoveTo(new Point2(0.05, -0.44))
         .CubicTo(new Point2(0.18, -0.30), new Point2(0.46, -0.20), new Point2(0.36, 0.08))
         .CubicTo(new Point2(0.34, 0.14), new Point2(0.27, 0.14), new Point2(0.29, 0.06))
         .CubicTo(new Point2(0.35, -0.12), new Point2(0.14, -0.20), new Point2(0.05, -0.28))
         .Close();
        return b.Build();
    }

    private static Path2 BuildDoubleSixteenthNote()
    {
        // Two beamed sixteenth notes centered around (0, 0) within [-0.5, 0.5] x [-0.5, 0.5].
        var b = new Path2Builder();
        AddTiltedOval(b, cx: -0.30, cy: 0.30, rx: 0.17, ry: 0.13, tilt: -0.40);
        AddTiltedOval(b, cx: 0.20, cy: 0.20, rx: 0.17, ry: 0.13, tilt: -0.40);
        // Left stem
        b.MoveTo(new Point2(-0.18, 0.28))
         .LineTo(new Point2(-0.11, 0.28))
         .LineTo(new Point2(-0.11, -0.36))
         .LineTo(new Point2(-0.18, -0.36))
         .Close();
        // Right stem
        b.MoveTo(new Point2(0.32, 0.18))
         .LineTo(new Point2(0.39, 0.18))
         .LineTo(new Point2(0.39, -0.46))
         .LineTo(new Point2(0.32, -0.46))
         .Close();
        // Top beam
        b.MoveTo(new Point2(-0.18, -0.36))
         .LineTo(new Point2(0.39, -0.46))
         .LineTo(new Point2(0.39, -0.35))
         .LineTo(new Point2(-0.18, -0.25))
         .Close();
        // Second (lower) beam
        b.MoveTo(new Point2(-0.18, -0.20))
         .LineTo(new Point2(0.39, -0.30))
         .LineTo(new Point2(0.39, -0.20))
         .LineTo(new Point2(-0.18, -0.10))
         .Close();
        return b.Build();
    }

    private static void AddTiltedOval(Path2Builder b, double cx, double cy, double rx, double ry, double tilt)
    {
        const int segs = 16;
        double cosT = Math.Cos(tilt);
        double sinT = Math.Sin(tilt);
        for (int i = 0; i < segs; i++)
        {
            double a = (i / (double)segs) * Math.PI * 2.0;
            double lx = Math.Cos(a) * rx;
            double ly = Math.Sin(a) * ry;
            double px = cx + lx * cosT - ly * sinT;
            double py = cy + lx * sinT + ly * cosT;
            if (i == 0)
                b.MoveTo(new Point2(px, py));
            else
                b.LineTo(new Point2(px, py));
        }
        b.Close();
    }
}
