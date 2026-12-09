using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Nebula
{
    public enum NebulaKind { Nebula, Eco, Pulsar, BlackHole }

    /// Each mode has its own sky: Nebula violet, Eco icy teal, Pulsar cyan with
    /// rotating beams, Buco nero dark with a warm accretion ring.
    public sealed class NebulaTheme
    {
        public double[] Clouds;
        public double Glow;
        public Color Base0, Base1;
        public double DustStart, DustSpan;
        public bool Beams, Accretion;
        public Brush[] DustBrushes;

        static readonly Dictionary<NebulaKind, NebulaTheme> cache = new Dictionary<NebulaKind, NebulaTheme>();

        public static NebulaTheme Of(NebulaKind kind)
        {
            if (cache.TryGetValue(kind, out var t)) return t;
            t = kind switch
            {
                NebulaKind.Eco => new NebulaTheme { Clouds = new[] { 0.50, 0.56, 0.62 }, Glow = 0.52, Base0 = Color.FromRgb(10, 31, 41), Base1 = Color.FromRgb(3, 10, 15), DustStart = 0.48, DustSpan = 0.16 },
                NebulaKind.Pulsar => new NebulaTheme { Clouds = new[] { 0.52, 0.47, 0.58 }, Glow = 0.50, Base0 = Color.FromRgb(8, 26, 46), Base1 = Color.FromRgb(3, 8, 18), DustStart = 0.50, DustSpan = 0.12, Beams = true },
                NebulaKind.BlackHole => new NebulaTheme { Clouds = new[] { 0.06, 0.98, 0.03 }, Glow = 0.05, Base0 = Color.FromRgb(15, 8, 5), Base1 = Color.FromRgb(0, 0, 0), DustStart = 0.02, DustSpan = 0.10, Accretion = true },
                _ => new NebulaTheme { Clouds = new[] { 0.76, 0.92, 0.60 }, Glow = 0.72, Base0 = Color.FromRgb(28, 15, 61), Base1 = Color.FromRgb(5, 5, 18), DustStart = 0.58, DustSpan = 0.36 }
            };
            t.DustBrushes = Sky.Dust.Select(d =>
            {
                var b = new SolidColorBrush(Hsv.Color(t.DustStart + d.Radius * t.DustSpan, 0.35, 1, d.Alpha));
                b.Freeze();
                return (Brush)b;
            }).ToArray();
            cache[kind] = t;
            return t;
        }
    }

    /// Fixed random sky (same every time).
    public static class Sky
    {
        public struct Cloud { public double Size, Distance, Speed, Phase; }
        public struct DustDot { public double Radius, Angle, Size, Alpha; }
        public struct Star { public double X, Y, Size, Alpha, Speed, Phase; }

        public static readonly Cloud[] Clouds =
        {
            new Cloud { Size = 0.95, Distance = 0.35, Speed = 0.11, Phase = 0.0 },
            new Cloud { Size = 0.70, Distance = 0.55, Speed = -0.08, Phase = 2.1 },
            new Cloud { Size = 0.80, Distance = 0.45, Speed = 0.06, Phase = 4.2 }
        };

        public static readonly DustDot[] Dust = MakeDust();
        public static readonly Star[] Stars = MakeStars();

        static DustDot[] MakeDust()
        {
            var rng = new Random(11);
            var list = new DustDot[300];
            for (int k = 0; k < list.Length; k++)
            {
                double arm = k % 2;
                double u = rng.NextDouble();
                double r = 0.06 + Math.Pow(u, 0.85) * 0.94;
                double spread = (rng.NextDouble() * 0.8 - 0.4) * (0.3 + r);
                list[k] = new DustDot
                {
                    Radius = r,
                    Angle = arm * Math.PI + Math.Log(r / 0.06) * 1.9 + spread,
                    Size = 0.35 + rng.NextDouble() * 0.75,
                    Alpha = 0.2 + rng.NextDouble() * 0.4
                };
            }
            return list;
        }

        static Star[] MakeStars()
        {
            var rng = new Random(5);
            var list = new Star[26];
            for (int i = 0; i < list.Length; i++)
            {
                double r = Math.Sqrt(rng.NextDouble()), a = rng.NextDouble() * Math.PI * 2;
                list[i] = new Star
                {
                    X = Math.Cos(a) * r, Y = Math.Sin(a) * r,
                    Size = 0.5 + rng.NextDouble() * 0.7, Alpha = 0.5 + rng.NextDouble() * 0.5,
                    Speed = 1 + rng.NextDouble() * 2, Phase = rng.NextDouble() * 6.28
                };
            }
            return list;
        }
    }

    public static class BlobPainter
    {
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily TextFont = new FontFamily("Segoe UI Variable Text, Segoe UI");

        /// Radial deformation at angle theta for a squish vector: a smooth bulge towards
        /// the selection, slight compression on the sides.
        public static double Factor(double theta, Vector bulge)
        {
            double strength = bulge.Length;
            if (strength < 0.0001) return 0;
            double x = theta - Math.Atan2(bulge.Y, bulge.X);
            double forward = Math.Max(0, Math.Cos(x));
            return strength * (1.15 * forward * forward * forward - 0.12 * Math.Sin(x) * Math.Sin(x));
        }

        /// The whole blob leans a little towards the selection.
        public static Vector Shift(Vector bulge, double radius) => bulge * radius * 0.18;

        public static Geometry Blob(Point center, double radius, Vector bulge, double t)
        {
            var c = center + Shift(bulge, radius);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                const int steps = 120;
                for (int i = 0; i <= steps; i++)
                {
                    double th = (double)i / steps * 2 * Math.PI;
                    double breathe = 0.011 * Math.Sin(3 * th + t * 1.7) + 0.007 * Math.Sin(5 * th - t * 2.3);
                    double r = radius * (1 + Factor(th, bulge) + breathe);
                    var p = new Point(c.X + Math.Cos(th) * r, c.Y + Math.Sin(th) * r);
                    if (i == 0) ctx.BeginFigure(p, true, true); else ctx.LineTo(p, true, false);
                }
            }
            g.Freeze();
            return g;
        }

        public static RadialGradientBrush Radial(Point c, double r, params (Color color, double offset)[] stops)
        {
            var b = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = c, GradientOrigin = c, RadiusX = Math.Max(r, 0.01), RadiusY = Math.Max(r, 0.01) };
            foreach (var s in stops) b.GradientStops.Add(new GradientStop(s.color, s.offset));
            b.Freeze();
            return b;
        }

        static Color A(Color c, double a) => Hsv.WithAlpha(c, a);

        public static void DrawBlob(DrawingContext dc, Point center, double R, Vector bulge, double t, double spin, NebulaTheme theme, double darkness = 0.38)
        {
            var geometry = Blob(center, R, bulge, t);
            var c = center + Shift(bulge, R);

            // Halo behind.
            var glow = Hsv.Color(theme.Glow, 0.75, 0.95);
            dc.DrawEllipse(Radial(c, R * 1.45, (A(glow, 0.22), 0), (A(glow, 0.10), 0.6), (A(glow, 0), 1)), null, c, R * 1.45, R * 1.45);

            // Smoked glass.
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(darkness * 255), 0, 0, 0)), null, geometry);

            dc.PushClip(geometry);
            dc.DrawEllipse(Radial(c, R * 1.35, (A(theme.Base0, 0.34), 0), (A(theme.Base1, 0.40), 1)), null, c, R * 1.6, R * 1.6);

            for (int i = 0; i < Sky.Clouds.Length; i++)
            {
                var cl = Sky.Clouds[i];
                var color = Hsv.Color(theme.Clouds[i % theme.Clouds.Length], 0.75, 0.95);
                double a = t * cl.Speed + cl.Phase;
                var p = new Point(c.X + Math.Cos(a) * R * cl.Distance, c.Y + Math.Sin(a) * R * cl.Distance);
                dc.DrawEllipse(Radial(p, R * cl.Size, (A(color, 0.26), 0), (A(color, 0), 1)), null, p, R * cl.Size, R * cl.Size);
            }

            // Light leaking in the direction you're selecting.
            double strength = bulge.Length;
            if (strength > 0.005)
            {
                var dir = bulge / strength;
                var p = c + dir * R * 0.85;
                double k = Math.Min(1, strength * 3.2);
                dc.DrawEllipse(Radial(p, R, (Hsv.Color(theme.Glow, 0.4, 1, 0.55 * k), 0), (Hsv.Color(theme.Clouds[0], 0.7, 1, 0.28 * k), 0.5), (Colors.Transparent, 1)), null, p, R, R);
            }

            if (theme.Beams)
            {
                for (int k = 0; k < 2; k++)
                {
                    double a = t * 2.4 + k * Math.PI;
                    var beam = new StreamGeometry();
                    using (var ctx = beam.Open())
                    {
                        ctx.BeginFigure(c, true, true);
                        ctx.LineTo(new Point(c.X + Math.Cos(a - 0.06) * R * 1.4, c.Y + Math.Sin(a - 0.06) * R * 1.4), false, false);
                        ctx.LineTo(new Point(c.X + Math.Cos(a + 0.06) * R * 1.4, c.Y + Math.Sin(a + 0.06) * R * 1.4), false, false);
                    }
                    beam.Freeze();
                    dc.DrawGeometry(Radial(c, R * 1.3, (Hsv.Color(0.52, 0.3, 1, 0.35), 0), (Colors.Transparent, 1)), null, beam);
                }
            }

            if (theme.Accretion)
            {
                dc.DrawEllipse(Radial(c, R * 0.62, (Colors.Transparent, 0), (Colors.Transparent, 0.5), (Hsv.Color(0.07, 0.8, 1, 0.45), 0.62), (Hsv.Color(0.95, 0.7, 0.9, 0.15), 0.85), (Colors.Transparent, 1)), null, c, R * 0.62, R * 0.62);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(217, 0, 0, 0)), null, c, R * 0.34, R * 0.34);
            }

            // Star dust in two spiral arms + twinkles.
            for (int i = 0; i < Sky.Dust.Length; i++)
            {
                var d = Sky.Dust[i];
                double a = d.Angle + spin * (0.5 + 0.9 / (1 + d.Radius * 3));
                double r = d.Radius * R * 1.2;
                dc.DrawEllipse(theme.DustBrushes[i], null, new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r), d.Size, d.Size);
            }
            foreach (var s in Sky.Stars)
            {
                double o = s.Alpha * (0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(t * s.Speed + s.Phase)));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(o * 255), 255, 255, 255)), null, new Point(c.X + s.X * R * 1.3, c.Y + s.Y * R * 1.3), s.Size, s.Size);
            }
            dc.Pop();

            var stroke = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            stroke.GradientStops.Add(new GradientStop(Color.FromArgb(115, 255, 255, 255), 0));
            stroke.GradientStops.Add(new GradientStop(Color.FromArgb(20, 255, 255, 255), 0.5));
            stroke.GradientStops.Add(new GradientStop(Color.FromArgb(51, 255, 255, 255), 1));
            dc.DrawGeometry(null, new Pen(stroke, 0.8), geometry);
        }

        public static FormattedText Text(string text, double size, FontWeight weight, Color color, double ppd, FontFamily family = null)
        {
            return new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(family ?? TextFont, FontStyles.Normal, weight, FontStretches.Normal), size, new SolidColorBrush(color), ppd);
        }

        /// Text centred horizontally at `top`, with a soft dark outline so it reads on any background.
        public static void DrawLabel(DrawingContext dc, string text, Point topCenter, double size, FontWeight weight, double ppd,
                                     double maxWidth = 0, int maxLines = 1, double opacity = 1, bool shadow = true, FontFamily family = null, Color? color = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            FormattedText Make(Color c)
            {
                var ft = Text(text, size, weight, c, ppd, family);
                ft.TextAlignment = TextAlignment.Center;
                if (maxWidth > 0) { ft.MaxTextWidth = maxWidth; ft.MaxLineCount = maxLines; ft.Trimming = TextTrimming.CharacterEllipsis; }
                return ft;
            }
            var main = Make(Hsv.WithAlpha(color ?? Colors.White, opacity));
            double x = maxWidth > 0 ? topCenter.X - maxWidth / 2 : topCenter.X;
            if (shadow)
            {
                var sh = Make(Color.FromArgb((byte)(110 * opacity), 0, 0, 0));
                foreach (var (dx, dy) in new[] { (0.0, 1.0), (0.7, 0.7), (-0.7, 0.7), (0.0, -0.6) })
                    dc.DrawText(sh, new Point(x + dx, topCenter.Y + dy));
            }
            dc.DrawText(main, new Point(x, topCenter.Y));
        }

        public static void DrawGlyph(DrawingContext dc, string glyph, Point center, double size, Color color, double ppd)
        {
            var ft = Text(glyph, size, FontWeights.Normal, color, ppd, IconFont);
            dc.DrawText(ft, new Point(center.X - ft.WidthIncludingTrailingWhitespace / 2, center.Y - ft.Height / 2));
        }

        public static void DrawOption(DrawingContext dc, Point p, string glyph, ImageSource thumb, string label, bool selected, bool dimmed,
                                      double scale, bool favorite, double accent, double ppd, bool wide, double opacity)
        {
            if (opacity <= 0.01) return;
            dc.PushOpacity(opacity * (dimmed ? 0.62 : 1));
            dc.PushTransform(new ScaleTransform(scale, scale, p.X, p.Y));
            if (selected)
                dc.DrawEllipse(Radial(p, 26, (Hsv.Color(accent, 0.6, 1, 0.75), 0), (Hsv.Color(accent, 0.6, 1, 0), 1)), null, p, 26, 26);
            else
                dc.DrawEllipse(Radial(p, 22, (Color.FromArgb(70, 0, 0, 0), 0.6), (Colors.Transparent, 1)), null, p, 22, 22);
            dc.DrawEllipse(new SolidColorBrush(selected ? Colors.White : Color.FromArgb(118, 0, 0, 0)),
                           selected ? null : new Pen(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)), 0.8), p, 16, 16);
            if (thumb != null)
            {
                dc.PushClip(new EllipseGeometry(p, 15, 15));
                dc.DrawImage(thumb, new Rect(p.X - 15, p.Y - 15, 30, 30));
                dc.Pop();
            }
            else
            {
                DrawGlyph(dc, glyph, p, 14, selected ? Colors.Black : Colors.White, ppd);
            }
            if (favorite)
            {
                var dot = new Point(p.X + 12, p.Y - 12);
                dc.DrawEllipse(Radial(dot, 6, (Hsv.Color(accent, 0.6, 1, 0.7), 0), (Colors.Transparent, 1)), null, dot, 6, 6);
                dc.DrawEllipse(new SolidColorBrush(Hsv.Color(accent, 0.5, 1)), null, dot, 2.5, 2.5);
            }
            DrawLabel(dc, label, new Point(p.X, p.Y + 18), wide ? 8.5 : 9, FontWeights.Bold, ppd, wide ? 74 : 0, wide ? 2 : 1);
            dc.Pop();
            dc.Pop();
        }

        public static void DrawRing(DrawingContext dc, Point c, double r, double fraction, Color color, double thickness)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), thickness), c, r, r);
            fraction = Math.Clamp(fraction, 0, 1);
            if (fraction <= 0) return;
            var pen = new Pen(new SolidColorBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (fraction >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
            double a = -Math.PI / 2 + fraction * 2 * Math.PI;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
                ctx.ArcTo(new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r), new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }
}
