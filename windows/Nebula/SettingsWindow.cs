using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Nebula.Loc;

namespace Nebula
{
    public sealed class SettingsWindow : Window
    {
        static readonly Brush Back = new SolidColorBrush(Color.FromRgb(22, 21, 30));
        static readonly Brush Card = new SolidColorBrush(Color.FromRgb(33, 31, 44));
        static readonly Brush Dim = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255));
        static readonly Brush Line = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));

        public SettingsWindow()
        {
            Title = tr("Impostazioni di Nebula");
            Width = 560;
            Height = 760;
            Background = Back;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/nebula.ico"));
            var s = Settings.Current;

            var root = new StackPanel { Margin = new Thickness(18) };

            root.Children.Add(Feature(NebulaKind.Nebula, "Nebula", tr("Converte"), () => s.NebulaOn, v => s.NebulaOn = v,
                tr("Tieni premuto il tasto: compare la Nebula con i formati possibili. Punta e rilascia per convertire, oppure dai uno strattone deciso dal centro. Clic al centro per copiare il file. Fuori da Esplora file lavora su ciò che hai copiato (premi due volte per fare prima)."),
                TriggerPicker(), Check(tr("Fuori da Esplora file usa gli appunti"), () => s.ClipboardOutsideExplorer, v => s.ClipboardOutsideExplorer = v)));

            root.Children.Add(Feature(NebulaKind.Pulsar, "Pulsar", tr("Modifica"), () => s.PulsarOn, v => s.PulsarOn = v,
                tr("Con file selezionati in Esplora file: Mini, unire, svuotare o proteggere PDF, tagliare e silenziare video, scontornare, estrarre testo, oscurare volti e targhe, raggruppare e rinominare il contenuto delle cartelle."),
                Recorder(() => s.Pulsar, v => s.Pulsar = v, Settings.PulsarDefault)));

            root.Children.Add(Feature(NebulaKind.BlackHole, tr("Buco nero"), tr("Scadenza e pulizia"), () => s.BlackHoleOn, v => s.BlackHoleOn = v,
                tr("Dai una scadenza ai file (1, 7 o 30 giorni, poi vanno nel Cestino) oppure cancella GPS, metadati e cronologia."),
                Recorder(() => s.BlackHole, v => s.BlackHole = v, Settings.BlackHoleDefault)));

            root.Children.Add(Feature(NebulaKind.Eco, tr("Eco"), tr("Incolla"), () => s.EcoOn, v => s.EcoOn = v,
                tr("Le ultime 3 cose copiate: la più recente è la più grande. Punta e rilascia per incollare. In Office Ctrl+Alt+V è Incolla speciale: se ti serve, cambia combinazione."),
                Recorder(() => s.Eco, v => s.Eco = v, Settings.EcoDefault)));

            // General
            var general = CardPanel();
            general.Children.Add(new TextBlock { Text = tr("Generale"), FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 10) });
            general.Children.Add(Check(tr("Apri all'accesso"), () => LoginItem.Enabled, v => LoginItem.Enabled = v));
            general.Children.Add(Check(tr("Aggiungi «Converti con Nebula» al menu del tasto destro"), () => s.ContextMenu, v => { s.ContextMenu = v; ShellMenu.Apply(v); }));
            general.Children.Add(Check(tr("Adatta alle mie abitudini"), () => s.Adaptive, v => s.Adaptive = v));
            var habits = new DockPanel { Margin = new Thickness(0, 2, 0, 10) };
            var reset = new Button { Content = tr("Azzera"), Padding = new Thickness(12, 3, 12, 3) };
            reset.Click += (o, e) => Habits.Reset();
            DockPanel.SetDock(reset, Dock.Right);
            habits.Children.Add(reset);
            habits.Children.Add(Note(tr("Le opzioni che usi di più diventano più grandi e salgono verso l'alto.")));
            general.Children.Add(habits);
            general.Children.Add(Note("MarkItDown (AI.md): " + (MarkItDown.IsAvailable ? tr("Attivo") : tr("Convertitore nativo"))));
            general.Children.Add(Note("FFmpeg: " + (FFmpeg.Path != null ? tr("Installato") : tr("Non installato") + " · winget install ffmpeg")));
            root.Children.Add(Wrap(general));

            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Closed += (o, e) => { Settings.Recording = false; Settings.Save(); };
        }

        static StackPanel CardPanel() => new StackPanel { Margin = new Thickness(16) };

        static Border Wrap(UIElement child) => new Border
        {
            Background = Card,
            CornerRadius = new CornerRadius(14),
            BorderBrush = Line,
            BorderThickness = new Thickness(0.8),
            Margin = new Thickness(0, 0, 0, 14),
            Child = child
        };

        static TextBlock Note(string text) => new TextBlock { Text = text, Foreground = Dim, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };

        static CheckBox Check(string text, Func<bool> get, Action<bool> set)
        {
            var c = new CheckBox
            {
                Content = new TextBlock { Text = text, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                IsChecked = get(),
                Margin = new Thickness(0, 4, 0, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            c.Checked += (o, e) => { set(true); Settings.Save(); };
            c.Unchecked += (o, e) => { set(false); Settings.Save(); };
            return c;
        }

        static UIElement Feature(NebulaKind kind, string title, string subtitle, Func<bool> get, Action<bool> set, string text, params UIElement[] controls)
        {
            var panel = CardPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var toggle = new CheckBox { IsChecked = get(), VerticalAlignment = VerticalAlignment.Center, ToolTip = tr("Attiva") };
            DockPanel.SetDock(toggle, Dock.Right);
            header.Children.Add(toggle);
            var titles = new StackPanel { Orientation = Orientation.Horizontal };
            titles.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            titles.Children.Add(new TextBlock { Text = "  " + subtitle, FontSize = 14, Foreground = Dim, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) });
            header.Children.Add(titles);
            panel.Children.Add(header);
            var demo = new DemoCanvas(kind) { Height = 150, Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(demo);
            panel.Children.Add(Note(text));
            var controlsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var c in controls) controlsPanel.Children.Add(c);
            panel.Children.Add(controlsPanel);
            void Apply(bool on)
            {
                demo.Opacity = on ? 1 : 0.35;
                controlsPanel.IsEnabled = on;
            }
            Apply(get());
            toggle.Checked += (o, e) => { set(true); Settings.Save(); Apply(true); };
            toggle.Unchecked += (o, e) => { set(false); Settings.Save(); Apply(false); };
            return Wrap(panel);
        }

        static UIElement TriggerPicker()
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
            var combo = new ComboBox { Width = 180, ItemsSource = new[] { tr("Alt sinistro"), tr("Ctrl destro") }, SelectedIndex = (int)Settings.Current.Trigger };
            combo.SelectionChanged += (o, e) => { Settings.Current.Trigger = (TriggerKey)combo.SelectedIndex; Settings.Save(); App.Current.ApplyTrigger(); };
            DockPanel.SetDock(combo, Dock.Right);
            row.Children.Add(combo);
            row.Children.Add(new TextBlock { Text = tr("Tasto"), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        static UIElement Recorder(Func<Shortcut> get, Action<Shortcut> set, Shortcut fallback)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
            var button = new Button { MinWidth = 180, Padding = new Thickness(10, 4, 10, 4), Content = get().Display };
            var reset = new Button { Content = tr("Ripristina"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0), Visibility = get().SameAs(fallback) ? Visibility.Collapsed : Visibility.Visible };
            bool listening = false;
            void Stop()
            {
                listening = false;
                Settings.Recording = false;
                button.Content = get().Display;
                reset.Visibility = get().SameAs(fallback) ? Visibility.Collapsed : Visibility.Visible;
            }
            button.Click += (o, e) =>
            {
                if (listening) { Stop(); return; }
                listening = true;
                Settings.Recording = true;
                button.Content = tr("Premi la combinazione…");
            };
            button.PreviewKeyDown += (o, e) =>
            {
                if (!listening) return;
                e.Handled = true;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape) { Stop(); return; }
                if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
                var mods = Keyboard.Modifiers;
                int vk = KeyInterop.VirtualKeyFromKey(key);
                bool fkey = vk >= 0x70 && vk <= 0x87;
                if (mods == ModifierKeys.None && !fkey) { UI.Beep(); return; }
                set(new Shortcut(vk, mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Alt), mods.HasFlag(ModifierKeys.Shift), mods.HasFlag(ModifierKeys.Windows)));
                Settings.Save();
                Stop();
            };
            button.LostFocus += (o, e) => { if (listening) Stop(); };
            reset.Click += (o, e) => { set(new Shortcut(fallback.Vk, fallback.Ctrl, fallback.Alt, fallback.Shift, fallback.Win)); Settings.Save(); Stop(); };
            DockPanel.SetDock(reset, Dock.Right);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(reset);
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = tr("Scorciatoia"), Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }
    }

    // MARK: - Animated demos

    /// A looping mini-film of the gesture: key down → blob pops → pointer moves →
    /// blob leans → key up → the option fires.
    public sealed class DemoCanvas : FrameworkElement
    {
        readonly NebulaKind kind;
        readonly Stopwatch clock = Stopwatch.StartNew();
        const double Cycle = 4.4, R = 46;

        string[] keys;
        readonly string source, result;
        readonly string[] icons;
        readonly int chosen;

        public DemoCanvas(NebulaKind k)
        {
            kind = k;
            switch (k)
            {
                case NebulaKind.Pulsar: source = Glyph.Video; result = Glyph.Cut; icons = new[] { Glyph.Cut, Glyph.Mute, Glyph.Mini }; chosen = 0; break;
                case NebulaKind.BlackHole: source = Glyph.Document; result = Glyph.Hourglass; icons = new[] { Glyph.Hourglass, Glyph.Hourglass, Glyph.Hourglass, Glyph.Filter }; chosen = 1; break;
                case NebulaKind.Eco: source = Glyph.Paste; result = Glyph.Text; icons = new[] { Glyph.Text, Glyph.Photo, Glyph.Document }; chosen = 0; break;
                default: source = Glyph.Document; result = Glyph.Text; icons = new[] { Glyph.Text, Glyph.Photo, Glyph.Robot, Glyph.Zip, Glyph.Document }; chosen = 0; break;
            }
            Loaded += (o, e) => CompositionTarget.Rendering += Tick;
            Unloaded += (o, e) => CompositionTarget.Rendering -= Tick;
        }

        void Tick(object sender, EventArgs e) => InvalidateVisual();

        string[] Keys()
        {
            var s = Settings.Current;
            Shortcut sc = kind switch { NebulaKind.Pulsar => s.Pulsar, NebulaKind.BlackHole => s.BlackHole, NebulaKind.Eco => s.Eco, _ => null };
            if (sc == null) return new[] { s.Trigger == TriggerKey.RightCtrl ? "Ctrl" : "Alt" };
            return sc.Display.Split(" + ");
        }

        static double Clamp(double x) => Math.Min(Math.Max(x, 0), 1);
        static double Out(double x) => 1 - (1 - x) * (1 - x);
        static double InOut(double x) => x < 0.5 ? 2 * x * x : 1 - Math.Pow(-2 * x + 2, 2) / 2;
        static double Back(double x) => 1 + 2.70158 * Math.Pow(x - 1, 3) + 1.70158 * Math.Pow(x - 1, 2);

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double t = clock.Elapsed.TotalSeconds;
            double p = t % Cycle;
            bool pressed = p > 0.25 && p < 2.6;
            double shrink = Out(Clamp((p - 2.6) / 0.35));
            double fade = 1 - Clamp((p - 3.7) / 0.5);
            double travel = InOut(Clamp((p - 0.9) / 0.8));
            double pop = p < 0.25 ? 0 : Back(Clamp((p - 0.25) / 0.45));
            double blobScale = pop * (1 - 0.5 * shrink) * fade;
            bool fired = p > 2.6, showResult = p > 2.9;
            int n = icons.Length;
            double Angle(int i) => -Math.PI / 2 + (double)i / n * 2 * Math.PI;
            double a = Angle(chosen);
            var bulge = new Vector(Math.Cos(a), Math.Sin(a)) * (0.22 * travel * (1 - shrink));
            bool selected = travel > 0.35 && !fired;

            var bg = new LinearGradientBrush(Color.FromRgb(43, 41, 52), Color.FromRgb(20, 19, 26), 90);
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), 12, 12);

            // File + keys on the left.
            var fileC = new Point(w * 0.18, h * 0.38);
            BlobPainter.DrawGlyph(dc, showResult ? result : source, fileC, 26, Color.FromArgb(220, 255, 255, 255), ppd);
            if (showResult) BlobPainter.DrawLabel(dc, "✓", new Point(fileC.X, fileC.Y + 18), 10, FontWeights.SemiBold, ppd, 0, 1, 1, false);
            keys = Keys();
            var texts = keys.Select(k => BlobPainter.Text(k, 11, FontWeights.SemiBold, Colors.White, ppd)).ToList();
            double total = texts.Sum(ft => Math.Max(24, ft.Width + 10)) + (texts.Count - 1) * 4;
            double x = w * 0.18 - total / 2, y = h * 0.74 + (pressed ? 1.5 : 0);
            foreach (var ft in texts)
            {
                double kw = Math.Max(24, ft.Width + 10);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(pressed ? 82 : 31), 255, 255, 255)),
                    new Pen(new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)), 0.7), new Rect(x, y, kw, 22), 5, 5);
                dc.DrawText(ft, new Point(x + (kw - ft.Width) / 2, y + (22 - ft.Height) / 2));
                x += kw + 4;
            }

            // The blob.
            var center = new Point(w * 0.62, h / 2);
            if (blobScale > 0.01)
            {
                dc.PushTransform(new ScaleTransform(blobScale, blobScale, center.X, center.Y));
                BlobPainter.DrawBlob(dc, center, R, bulge, t, t * 0.2, NebulaTheme.Of(kind), 0.35);
                var shift = BlobPainter.Shift(bulge, R);
                for (int i = 0; i < n; i++)
                {
                    double ai = Angle(i);
                    bool isChosen = i == chosen;
                    double lean = 1 + 0.85 * BlobPainter.Factor(ai, bulge);
                    var op = new Point(center.X + shift.X + Math.Cos(ai) * 31 * lean, center.Y + shift.Y + Math.Sin(ai) * 31 * lean);
                    double baseScale = kind == NebulaKind.Eco ? new[] { 1.15, 1.0, 0.86 }[Math.Min(i, 2)] : 1;
                    double active = isChosen && fired ? 1 + shrink * 0.8 : (selected && isChosen ? 1.18 : 1);
                    double visible = fired ? (isChosen ? 1 - shrink : 0) : 1;
                    if (visible <= 0.01) continue;
                    dc.PushOpacity(visible);
                    dc.PushTransform(new ScaleTransform(baseScale * active * 0.56, baseScale * active * 0.56, op.X, op.Y));
                    bool sel = isChosen && selected;
                    dc.DrawEllipse(new SolidColorBrush(sel ? Colors.White : Color.FromArgb(128, 0, 0, 0)), null, op, 16, 16);
                    BlobPainter.DrawGlyph(dc, icons[i], op, 14, sel ? Colors.Black : Colors.White, ppd);
                    dc.Pop();
                    dc.Pop();
                }
                if (fired) BlobPainter.DrawGlyph(dc, Glyph.Check, center + shift, 13, Hsv.WithAlpha(Colors.White, shrink), ppd);
                dc.Pop();
            }

            // Pointer.
            double reach = 46 * travel;
            var pt = new Point(center.X + Math.Cos(a) * reach, center.Y + Math.Sin(a) * reach);
            if (fade > 0.01)
            {
                var arrow = new StreamGeometry();
                using (var ctx = arrow.Open())
                {
                    ctx.BeginFigure(pt, true, true);
                    ctx.LineTo(new Point(pt.X, pt.Y + 15), true, false);
                    ctx.LineTo(new Point(pt.X + 4, pt.Y + 11), true, false);
                    ctx.LineTo(new Point(pt.X + 7, pt.Y + 17), true, false);
                    ctx.LineTo(new Point(pt.X + 9, pt.Y + 16), true, false);
                    ctx.LineTo(new Point(pt.X + 6.5, pt.Y + 10.5), true, false);
                    ctx.LineTo(new Point(pt.X + 11, pt.Y + 10.5), true, false);
                }
                dc.PushOpacity(fade);
                dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1), arrow);
                dc.Pop();
            }
        }
    }
}
