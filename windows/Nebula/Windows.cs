using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Nebula.Loc;

namespace Nebula
{
    // MARK: - Loader around the pointer

    /// Small circular loader that follows the pointer; fires the completion when full.
    /// Progress comes from the start time, so it always lasts exactly `duration`.
    public sealed class PointerLoader
    {
        sealed class Ring : FrameworkElement
        {
            public double Value;
            public double Pop;
            protected override void OnRender(DrawingContext dc)
            {
                var c = new Point(32, 32);
                dc.PushTransform(new ScaleTransform(Pop, Pop, 32, 32));
                dc.PushOpacity(Math.Min(1, Pop));
                dc.DrawEllipse(BlobPainter.Radial(c, 24, (Color.FromArgb(90, 0, 0, 0), 0.5), (Colors.Transparent, 1)), null, c, 24, 24);
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(51, 255, 255, 255)), 3), c, 17, 17);
                var color = Hsv.Color(0.55 + 0.37 * Value, 0.6, 1);
                dc.DrawEllipse(BlobPainter.Radial(c, 22, (Hsv.WithAlpha(color, 0.25 * Value), 0.6), (Colors.Transparent, 1)), null, c, 22, 22);
                BlobPainter.DrawRing(dc, c, 17, Value, color, 3);
                dc.Pop();
                dc.Pop();
            }
        }

        OverlayWindow window;
        Ring ring;
        readonly Stopwatch clock = new Stopwatch();
        double duration;
        Action completion;

        public bool IsActive => window != null;

        public void Start(double seconds, Action done)
        {
            Cancel();
            duration = seconds;
            completion = done;
            ring = new Ring { Width = 64, Height = 64 };
            window = new OverlayWindow(clickThrough: true) { Width = 64, Height = 64, Content = ring };
            window.Show();
            window.PlaceAt(Native.Cursor(), 64, 64, -1);
            clock.Restart();
            CompositionTarget.Rendering += OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            if (window == null) return;
            window.PlaceAt(Native.Cursor(), 64, 64, -1);
            double t = clock.Elapsed.TotalSeconds;
            ring.Value = Math.Min(1, t / duration);
            double x = Math.Min(1, t / 0.3);
            ring.Pop = 1 + 2.70158 * Math.Pow(x - 1, 3) + 1.70158 * Math.Pow(x - 1, 2);
            ring.InvalidateVisual();
            if (ring.Value >= 1)
            {
                var done = completion;
                Cancel();
                done?.Invoke();
            }
        }

        public void Cancel()
        {
            CompositionTarget.Rendering -= OnFrame;
            window?.Close();
            window = null;
            completion = null;
        }
    }

    // MARK: - Toast

    public static class Toast
    {
        static OverlayWindow window;

        public static void Show(string text, string glyph)
        {
            window?.Close();
            var content = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(Color.FromArgb(225, 24, 22, 34)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                BorderThickness = new Thickness(0.8),
                Padding = new Thickness(14, 7, 14, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = glyph, FontFamily = BlobPainter.IconFont, FontSize = 12, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) },
                        new TextBlock { Text = text, FontFamily = BlobPainter.TextFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            var w = new OverlayWindow(clickThrough: true) { Width = 340, Height = 56, Content = content };
            window = w;
            w.Show();
            var p = Native.Cursor();
            p.Y -= (int)(40 * Native.ScaleAt(p));
            w.PlaceAt(p, 340, 56, 0);
            w.Opacity = 0;
            w.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            Task.Delay(1500).ContinueWith(_ => UI.Post(() => { if (window == w) { w.Close(); window = null; } }));
        }
    }

    // MARK: - Pulsar panels (password, rename, trim)

    public static class PanelStyle
    {
        public static readonly Brush Back = new SolidColorBrush(Color.FromRgb(28, 26, 38));
        public static readonly Brush Field = new SolidColorBrush(Color.FromRgb(44, 42, 56));
        public static readonly Brush Line = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255));
        public static readonly Brush Dim = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255));
        public static readonly Brush Accent = new SolidColorBrush(Hsv.Color(0.72, 0.5, 0.95));

        public static Window Make(string title, string glyph, UIElement body, out StackPanel buttons)
        {
            buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock { Text = glyph, FontFamily = BlobPainter.IconFont, FontSize = 15, Foreground = Brushes.White, Margin = new Thickness(0, 1, 8, 0) });
            header.Children.Add(new TextBlock { Text = title, FontFamily = BlobPainter.TextFont, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            var stack = new StackPanel { Margin = new Thickness(20) };
            stack.Children.Add(header);
            stack.Children.Add(body);
            stack.Children.Add(buttons);
            var w = new Window
            {
                Title = "Nebula",
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(18),
                    Background = Back,
                    BorderBrush = Line,
                    BorderThickness = new Thickness(0.8),
                    Margin = new Thickness(12),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, Opacity = 0.45, ShadowDepth = 4 },
                    Child = stack
                }
            };
            w.MouseLeftButtonDown += (s, e) => { try { w.DragMove(); } catch { } };
            w.KeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };
            return w;
        }

        public static Button MakeButton(string text, bool primary, Action click)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 96,
                Height = 32,
                Margin = new Thickness(8, 0, 0, 0),
                Foreground = primary ? Brushes.Black : Brushes.White,
                Background = primary ? Brushes.White : Field,
                BorderBrush = Line,
                FontFamily = BlobPainter.TextFont,
                FontWeight = FontWeights.SemiBold,
                IsDefault = primary,
                IsCancel = !primary
            };
            b.Click += (s, e) => click();
            return b;
        }

        public static void ShowAtPointer(Window w)
        {
            var p = Native.Cursor();
            double s = Native.ScaleAt(p);
            w.Left = p.X / s - 190;
            w.Top = p.Y / s - 120;
            w.Show();
            w.Activate();
        }

        public static T Styled<T>(T box) where T : Control
        {
            box.Background = Field;
            box.Foreground = Brushes.White;
            box.BorderBrush = Line;
            box.Padding = new Thickness(8, 6, 8, 6);
            box.FontSize = 13;
            box.Margin = new Thickness(0, 0, 0, 8);
            return box;
        }
    }

    public static class ToolPanels
    {
        public static void Open(Tool tool, List<string> files)
        {
            switch (tool)
            {
                case Tool.PdfLock: Password(files[0]); break;
                case Tool.RenameCustom: Rename(files); break;
                case Tool.Trim: Trim(files[0]); break;
            }
        }

        static void Done(string message, UndoAction undo)
        {
            UndoCenter.Register(undo);
            Toast.Show(message + " · " + tr("Ctrl+Z annulla"), Glyph.Check);
        }

        static void Failed(Exception e) => Toast.Show(e is NebulaException ? tr(e.Message) : e.Message, Glyph.Warning);

        static void Password(string file)
        {
            var a = PanelStyle.Styled(new PasswordBox());
            var b = PanelStyle.Styled(new PasswordBox());
            var hint = new TextBlock { Foreground = Brushes.Orange, FontSize = 11, Visibility = Visibility.Collapsed, Text = tr("Le password non coincidono") };
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = tr("Password"), Foreground = PanelStyle.Dim, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(a);
            body.Children.Add(new TextBlock { Text = tr("Ripeti la password"), Foreground = PanelStyle.Dim, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(b);
            body.Children.Add(hint);
            var w = PanelStyle.Make(tr("Proteggi con password"), Glyph.Lock, body, out var buttons);
            buttons.Children.Add(PanelStyle.MakeButton(tr("Annulla"), false, w.Close));
            buttons.Children.Add(PanelStyle.MakeButton(tr("Proteggi"), true, async () =>
            {
                if (a.Password.Length == 0 || a.Password != b.Password) { hint.Visibility = Visibility.Visible; return; }
                string pw = a.Password;
                w.Close();
                try { var o = await Task.Run(() => Tools.LockPdf(file, pw)); Done(tr("Protetto"), new CreatedFiles(new[] { o })); }
                catch (Exception e) { Failed(e); }
            }));
            PanelStyle.ShowAtPointer(w);
            a.Focus();
        }

        static void Rename(List<string> folders)
        {
            var name = PanelStyle.Styled(new TextBox { Text = Path.GetFileName(folders[0].TrimEnd('\\')) });
            var start = PanelStyle.Styled(new TextBox { Text = "1", Width = 80, HorizontalAlignment = HorizontalAlignment.Left });
            var example = new TextBlock { Foreground = PanelStyle.Dim, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            void Update()
            {
                int.TryParse(start.Text, out int n);
                string b = name.Text.Trim().Length == 0 ? tr("Nome") : name.Text.Trim();
                example.Text = $"{b} {n:D3}.jpg, {b} {n + 1:D3}.jpg…";
            }
            name.TextChanged += (s, e) => Update();
            start.TextChanged += (s, e) => Update();
            Update();
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = tr("Nome"), Foreground = PanelStyle.Dim, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(name);
            body.Children.Add(new TextBlock { Text = tr("Numero iniziale"), Foreground = PanelStyle.Dim, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(start);
            body.Children.Add(example);
            var w = PanelStyle.Make(tr("Rinomina i file della cartella"), Glyph.Rename, body, out var buttons);
            buttons.Children.Add(PanelStyle.MakeButton(tr("Annulla"), false, w.Close));
            buttons.Children.Add(PanelStyle.MakeButton(tr("Rinomina"), true, async () =>
            {
                string b = name.Text.Trim();
                if (b.Length == 0) return;
                int.TryParse(start.Text, out int n);
                w.Close();
                try
                {
                    var moves = await Task.Run(() => Tools.Rename(folders, b, Math.Max(0, n), false));
                    Done(tr("Rinominati"), new MovedFiles(moves, new List<string>()));
                }
                catch (Exception e) { Failed(e); }
            }));
            PanelStyle.ShowAtPointer(w);
            name.Focus();
            name.SelectAll();
        }

        /// Filmstrip with two handles to choose the part to keep.
        static async void Trim(string file)
        {
            double duration = await MediaConverter.Duration(file);
            if (duration <= 0) { Failed(new NebulaException("File non leggibile")); return; }
            const double W = 316, H = 48;
            double lower = 0, upper = 1;
            var strip = new Canvas { Width = W, Height = H, ClipToBounds = false, Background = new LinearGradientBrush(Hsv.Color(0.52, 0.5, 0.5), Hsv.Color(0.75, 0.5, 0.45), 0) };
            var images = new StackPanel { Orientation = Orientation.Horizontal, Width = W, Height = H };
            strip.Children.Add(new Border { Width = W, Height = H, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = images });
            var dimL = new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), Height = H };
            var dimR = new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), Height = H };
            var frame = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(6), Height = H, IsHitTestVisible = false };
            var handleL = new Border { Width = 9, Height = H + 12, CornerRadius = new CornerRadius(4.5), Background = Brushes.White, Cursor = Cursors.SizeWE };
            var handleR = new Border { Width = 9, Height = H + 12, CornerRadius = new CornerRadius(4.5), Background = Brushes.White, Cursor = Cursors.SizeWE };
            foreach (var el in new UIElement[] { dimL, dimR, frame, handleL, handleR }) strip.Children.Add(el);
            var times = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            var tStart = new TextBlock { Foreground = Brushes.White, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Left };
            var tLen = new TextBlock { Foreground = PanelStyle.Dim, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            var tEnd = new TextBlock { Foreground = Brushes.White, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
            times.Children.Add(tStart); times.Children.Add(tLen); times.Children.Add(tEnd);
            string Time(double f) { double t = f * duration; return $"{(int)t / 60}:{t % 60:00.0}"; }
            void Layout()
            {
                Canvas.SetLeft(dimL, 0); dimL.Width = W * lower;
                Canvas.SetLeft(dimR, W * upper); dimR.Width = W * (1 - upper);
                Canvas.SetLeft(frame, W * lower); frame.Width = Math.Max(8, W * (upper - lower));
                Canvas.SetLeft(handleL, W * lower - 4.5); Canvas.SetTop(handleL, -6);
                Canvas.SetLeft(handleR, W * upper - 4.5); Canvas.SetTop(handleR, -6);
                tStart.Text = Time(lower); tEnd.Text = Time(upper);
                tLen.Text = tr("durata %@", Time(upper - lower));
            }
            void Drag(Border handle, bool isLower)
            {
                handle.MouseLeftButtonDown += (s, e) => { handle.CaptureMouse(); e.Handled = true; };
                handle.MouseLeftButtonUp += (s, e) => { handle.ReleaseMouseCapture(); e.Handled = true; };
                handle.MouseMove += (s, e) =>
                {
                    if (!handle.IsMouseCaptured) return;
                    double x = Math.Clamp(e.GetPosition(strip).X / W, 0, 1);
                    if (isLower) lower = Math.Min(x, upper - 0.01); else upper = Math.Max(x, lower + 0.01);
                    Layout();
                };
            }
            Drag(handleL, true);
            Drag(handleR, false);
            Layout();
            var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            body.Children.Add(strip);
            body.Children.Add(times);
            var w = PanelStyle.Make(tr("Taglia"), Glyph.Cut, body, out var buttons);
            buttons.Children.Add(PanelStyle.MakeButton(tr("Annulla"), false, w.Close));
            buttons.Children.Add(PanelStyle.MakeButton(tr("Taglia"), true, async () =>
            {
                double from = lower * duration, to = upper * duration;
                w.Close();
                Toast.Show(tr("Taglia") + "…", Glyph.Cut);
                try { var o = await Tools.Trim(file, from, to, _ => { }); Done(tr("Tagliato"), new CreatedFiles(new[] { o })); }
                catch (Exception e) { Failed(e); }
            }));
            PanelStyle.ShowAtPointer(w);
            if (FileInspector.Kind(file) == FileKind.Video)
            {
                try
                {
                    foreach (var img in await MediaConverter.Filmstrip(file, 8))
                        images.Children.Add(new Image { Source = img, Width = W / 8, Height = H, Stretch = Stretch.UniformToFill });
                }
                catch { }
            }
        }
    }
}
