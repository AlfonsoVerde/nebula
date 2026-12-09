using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static Nebula.Loc;

namespace Nebula
{
    public sealed class NebulaItem
    {
        public string Id, Label, Glyph;
        public ImageSource Thumb;
        public Target Target;
        public EcoEntry Eco;
        public Tool? Tool;
    }

    public enum Phase { Idle, Launching, Converting, Done, Failed }

    /// State + jelly physics of an open nebula (coordinates in DIPs, y down, origin at the center).
    public sealed class NebulaModel
    {
        public readonly NebulaKind Kind;
        public readonly List<NebulaItem> Items;
        public readonly List<string> Files;
        public readonly bool FromClipboard;
        public readonly ImageSource Icon;
        public readonly string Badge;
        public readonly bool CanCopy;
        public readonly string FavoriteId;
        public readonly string HabitKey;
        public readonly Dictionary<string, double> Emphasis = new Dictionary<string, double>();

        public Phase Phase = Phase.Idle;
        public int? Selected, LaunchedIndex;
        public double Progress;
        public string Message = "";
        public bool Holding;
        public bool CenterHover;
        public bool CanUndo;
        public double DoneAt;

        // Physics
        public double T, Spin, Scale, Size = 1;
        public Vector Bulge;
        Vector velocity;
        double scaleVelocity, sizeVelocity, launchTime;
        public bool Closing;
        readonly double[] selectAmount;

        // Flick detection
        bool gestureActive;
        Vector gestureStart, gestureLast;
        double gestureTime, gesturePath;

        public Action OnClose = delegate { };
        public Action<EcoEntry> OnPaste = delegate { };
        public Action<Tool, List<string>> OnPanel = delegate { };
        List<string> outputs = new List<string>();

        public const double Radius = 88, Deadzone = 26, FlickReach = Radius + 14;
        const int MaxItems = 8;

        public NebulaModel(List<string> files, bool fromClipboard, bool holding)
        {
            Kind = NebulaKind.Nebula;
            Files = files; FromClipboard = fromClipboard; Holding = holding;
            HabitKey = Habits.Key(files);
            var targets = ConversionCatalog.TargetsFor(files);
            var order = Habits.Arrange(targets.Select(t => t.Id).ToList(), HabitKey);
            targets = targets.OrderBy(t => order.IndexOf(t.Id)).ToList();
            Items = targets.Take(MaxItems).Select(t => new NebulaItem { Id = t.Id, Label = t.Label, Glyph = t.Glyph, Target = t }).ToList();
            CanCopy = !fromClipboard;
            Icon = ShellIcon.For(files[0]);
            Badge = BadgeFor(files);
            FavoriteId = Habits.Favorite(HabitKey);
            Emphasize();
            selectAmount = new double[Items.Count];
        }

        public NebulaModel(List<Tool> tools, List<string> files, NebulaKind kind, bool holding)
        {
            Kind = kind; Files = files; Holding = holding;
            HabitKey = (kind == NebulaKind.Pulsar ? "pulsar:" : "bh:") + Habits.Key(files);
            var order = Habits.Arrange(tools.Select(t => t.ToString()).ToList(), HabitKey);
            Items = tools.OrderBy(t => order.IndexOf(t.ToString())).Take(MaxItems)
                .Select(t => new NebulaItem { Id = t.ToString(), Label = ToolInfo.Label(t), Glyph = ToolInfo.Glyph(t), Tool = t }).ToList();
            Icon = ShellIcon.For(files[0]);
            Badge = BadgeFor(files);
            FavoriteId = Habits.Favorite(HabitKey);
            Emphasize();
            selectAmount = new double[Items.Count];
        }

        public NebulaModel(List<EcoEntry> entries, bool holding)
        {
            Kind = NebulaKind.Eco; Files = new List<string>(); Holding = holding;
            Items = entries.Select(e => new NebulaItem { Id = e.Id, Label = e.Label, Glyph = e.Glyph, Thumb = e.Thumbnail, Eco = e }).ToList();
            Badge = tr("Eco").ToUpperInvariant();
            HabitKey = "";
            double[] sizes = { 1.16, 1.0, 0.86 };
            for (int i = 0; i < Items.Count; i++) Emphasis[Items[i].Id] = sizes[Math.Min(i, 2)];
            selectAmount = new double[Items.Count];
        }

        static string BadgeFor(List<string> files)
        {
            if (files.Count != 1) return tr("%d file", files.Count).ToUpperInvariant();
            string ext = FileInspector.Ext(files[0]).ToUpperInvariant();
            return ext.Length == 0 ? FileInspector.Label(FileInspector.Kind(files[0])).ToUpperInvariant() : ext;
        }

        void Emphasize()
        {
            var p = Habits.Likelihood(HabitKey, Items.Select(i => i.Id).ToList());
            if (p.Count == 0) return;
            double top = p.Values.Max();
            if (top <= 0) return;
            foreach (var kv in p) Emphasis[kv.Key] = 0.9 + 0.32 * kv.Value / top;
        }

        public double Angle(int i) => -Math.PI / 2 + (double)i / Math.Max(Items.Count, 1) * 2 * Math.PI;

        public double OptionRadius => Items.Count <= 3 ? 54 : Items.Count <= 5 ? 58 : 63;

        public double SelectAmount(int i) => i < selectAmount.Length ? selectAmount[i] : 0;

        // MARK: Loop

        public void Tick(double dt, Vector pointer)
        {
            T += dt;
            Spin += dt * (Phase == Phase.Converting ? 1.8 : Kind == NebulaKind.BlackHole ? 0.5 : 0.14);
            double distance = pointer.Length;
            var target = new Vector();
            double sizeGoal = 1;

            switch (Phase)
            {
                case Phase.Idle:
                    if (Closing || Items.Count == 0) break;
                    CenterHover = CanCopy && distance <= Deadzone;
                    if (distance <= Deadzone)
                    {
                        Selected = null;
                        gestureActive = true; gestureStart = gestureLast = pointer; gestureTime = T; gesturePath = 0;
                    }
                    else
                    {
                        int index = Nearest(Math.Atan2(pointer.Y, pointer.X));
                        Selected = index;
                        double amount = Math.Min(1, (distance - Deadzone) / 90);
                        double strength = 0.07 + 0.2 * amount;
                        double a = Angle(index);
                        target = new Vector(Math.Cos(a) * strength, Math.Sin(a) * strength);
                        if (DetectFlick(pointer, distance)) Launch(index);
                    }
                    break;
                case Phase.Launching:
                    if (LaunchedIndex is int li)
                    {
                        double a = Angle(li);
                        target = new Vector(Math.Cos(a) * 0.55, Math.Sin(a) * 0.55);
                    }
                    sizeGoal = 0.62;
                    if (T - launchTime > 0.3) FinishLaunch();
                    break;
                case Phase.Converting:
                case Phase.Done:
                    sizeGoal = 0.5;
                    break;
            }

            // Under-damped springs = jelly.
            double k = Phase == Phase.Launching ? 260 : 170, c = Phase == Phase.Launching ? 12 : 9;
            velocity += ((target - Bulge) * k - velocity * c) * dt;
            Bulge += velocity * dt;

            sizeVelocity += ((sizeGoal - Size) * 200 - sizeVelocity * 17) * dt;
            Size = Math.Max(0.2, Size + sizeVelocity * dt);

            double goal = Closing ? 0 : 1, sk = Closing ? 420 : 240, sc = Closing ? 41 : 15;
            scaleVelocity += ((goal - Scale) * sk - scaleVelocity * sc) * dt;
            Scale = Math.Max(0, Scale + scaleVelocity * dt);

            for (int i = 0; i < selectAmount.Length; i++)
            {
                double want = Selected == i ? 1 : 0;
                selectAmount[i] += (want - selectAmount[i]) * Math.Min(1, dt * 14);
            }

            if (Closing && Scale < 0.04) OnClose();
        }

        /// A flick is deliberate: it starts at rest in the center, goes out in an almost
        /// straight line, crosses the edge of the blob quickly and travels far enough.
        bool DetectFlick(Vector p, double distance)
        {
            if (!gestureActive) return false;
            gesturePath += (p - gestureLast).Length;
            gestureLast = p;
            double elapsed = T - gestureTime;
            if (distance >= FlickReach)
            {
                gestureActive = false;
                double displacement = (p - gestureStart).Length;
                double speed = displacement / Math.Max(elapsed, 0.001);
                double straightness = displacement / Math.Max(gesturePath, 1);
                bool flick = T > 0.25 && elapsed < 0.22 && displacement > 75 && straightness > 0.9 && speed > Habits.FlickThreshold;
                if (!flick) Habits.RecordSpeed(speed);
                return flick;
            }
            if (elapsed > 0.3) gestureActive = false;
            return false;
        }

        int Nearest(double phi)
        {
            int best = 0; double bestDelta = double.MaxValue;
            for (int i = 0; i < Items.Count; i++)
            {
                double a = Angle(i);
                double delta = Math.Abs(Math.Atan2(Math.Sin(phi - a), Math.Cos(phi - a)));
                if (delta < bestDelta) { bestDelta = delta; best = i; }
            }
            return best;
        }

        // MARK: Interaction

        /// Key released: launch the pointed option, or just vanish.
        public void Release()
        {
            if (!Holding) return;
            Holding = false;
            if (Phase != Phase.Idle) return;
            if (Selected is int s) Launch(s); else RequestClose();
        }

        public void CancelHold()
        {
            if (!Holding || Phase != Phase.Idle) return;
            Holding = false;
            RequestClose();
        }

        public void Click(Vector pointer)
        {
            switch (Phase)
            {
                case Phase.Idle:
                    if (CanCopy && pointer.Length <= Deadzone) CopyFiles();
                    else if (Selected is int s) Launch(s);
                    break;
                case Phase.Done: Reveal(); break;
                case Phase.Failed: RequestClose(); break;
            }
        }

        public void OutsideClick()
        {
            if (Phase != Phase.Converting && Phase != Phase.Launching) RequestClose();
        }

        public void RequestClose() => Closing = true;

        public bool HandleKey(int vk)
        {
            if (vk == 0x1B) { RequestClose(); return true; }
            if (vk == 0x0D) { Click(new Vector(999, 999)); return true; }
            if (Phase != Phase.Idle) return false;
            int n = vk >= 0x30 && vk <= 0x39 ? vk - 0x30 : vk >= 0x60 && vk <= 0x69 ? vk - 0x60 : -1;
            if (n < 0) return false;
            int index = n == 0 ? 9 : n - 1;
            if (index >= Items.Count) return false;
            Launch(index);
            return true;
        }

        /// Center click: copy the file(s), like Ctrl+C in Explorer.
        void CopyFiles()
        {
            if (Phase != Phase.Idle || !CanCopy || Closing) return;
            var before = PasteboardSnapshot.Capture();
            var data = new DataObject();
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(Files.ToArray());
            data.SetFileDropList(list);
            ClipboardUtil.Retry(() => Clipboard.SetDataObject(data, true));
            UndoCenter.Register(new RestoreClipboard(before));
            CanUndo = true;
            Selected = null;
            Message = Files.Count == 1 ? tr("Copiato") : tr("%d copiati", Files.Count);
            Phase = Phase.Done;
            DoneAt = T;
            Delay(0.9, RequestClose);
        }

        void Launch(int index)
        {
            if (Phase != Phase.Idle || Closing || index >= Items.Count) return;
            Selected = index;
            LaunchedIndex = index;
            launchTime = T;
            Phase = Phase.Launching;
            if (Kind != NebulaKind.Eco) Habits.Record(Items[index].Id, HabitKey, Items.Select(i => i.Id).ToList());
        }

        void FinishLaunch()
        {
            if (LaunchedIndex is not int index) return;
            var item = Items[index];
            if (item.Eco != null)
            {
                Phase = Phase.Done;
                DoneAt = T;
                OnPaste(item.Eco);
                RequestClose();
            }
            else if (item.Tool is Tool tool)
            {
                if (ToolInfo.NeedsPanel(tool))
                {
                    Phase = Phase.Done;
                    OnPanel(tool, Files);
                    RequestClose();
                }
                else StartTool(tool);
            }
            else StartConversion(item.Target);
        }

        void Bump(double p) => UI.Post(() => { if (Phase == Phase.Converting) Progress = Math.Max(Progress, p); });

        async void StartConversion(Target target)
        {
            Progress = 0;
            Phase = Phase.Converting;
            try
            {
                var outs = await ConversionEngine.Run(target, Files, Bump);
                // From the clipboard: the result becomes what you paste (Eco #1),
                // the original moves to #2, what you copied before to #3.
                PasteboardSnapshot before = null;
                if (FromClipboard)
                {
                    before = PasteboardSnapshot.Capture();
                    ClipboardWriter.Put(outs);
                    ClipboardHistory.Refresh();
                }
                UndoCenter.Register(new CreatedFiles(outs, before));
                Finish(outs, FromClipboard ? tr("Pronto da incollare") : tr("Mostra"), true);
            }
            catch (Exception e) { Fail(e); }
        }

        async void StartTool(Tool tool)
        {
            Progress = 0;
            Phase = Phase.Converting;
            try
            {
                var result = await Tools.Run(tool, Files, Bump);
                UndoCenter.Register(result.Undo);
                Finish(result.Outputs, result.Message, result.Undo != null);
            }
            catch (Exception e) { Fail(e); }
        }

        void Finish(List<string> outs, string message, bool undoable)
        {
            outputs = outs;
            Progress = 1;
            CanUndo = undoable;
            Message = message;
            Phase = Phase.Done;
            DoneAt = T;
            Delay(2.2, () => { if (Phase == Phase.Done) RequestClose(); });
        }

        void Fail(Exception e)
        {
            Message = e is NebulaException ? tr(e.Message) : e.Message;
            Phase = Phase.Failed;
            System.Media.SystemSounds.Exclamation.Play();
            Delay(4.5, RequestClose);
        }

        static async void Delay(double seconds, Action a)
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            a();
        }

        void Reveal()
        {
            if (outputs.Count > 0)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + outputs[0] + "\"") { UseShellExecute = true }); } catch { }
            }
            RequestClose();
        }
    }

    // MARK: - Drawing

    public sealed class NebulaCanvas : FrameworkElement
    {
        public NebulaModel Model;
        public const double Side = 300;

        protected override void OnRender(DrawingContext dc)
        {
            var m = Model;
            if (m == null) return;
            double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var center = new Point(Side / 2, Side / 2);
            var theme = NebulaTheme.Of(m.Kind);
            double R = NebulaModel.Radius * m.Size;
            var shift = BlobPainter.Shift(m.Bulge, R);
            bool idle = m.Phase == Phase.Idle;

            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(3, 0, 0, 0)), null, new Rect(0, 0, Side, Side));
            dc.PushOpacity(Math.Min(1, m.Scale * 1.6));
            dc.PushTransform(new ScaleTransform(Math.Max(m.Scale, 0.001), Math.Max(m.Scale, 0.001), center.X, center.Y));

            BlobPainter.DrawBlob(dc, center, R, m.Bulge, m.T, m.Spin, theme, m.Kind == NebulaKind.BlackHole ? 0.5 : 0.4);

            if (m.Phase == Phase.Done)
            {
                double p = Math.Min(1, (m.T - m.DoneAt) / 0.9);
                double r = R * (1 + 0.55 * p);
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(115 * (1 - p)), 255, 255, 255)), 1.5 - p), center + shift, r, r);
            }

            // Options: each on its own disc, pushed out by the squish.
            double launchP = m.Phase == Phase.Launching ? Math.Min(1, m.T) : 0;
            for (int i = 0; i < m.Items.Count; i++)
            {
                var item = m.Items[i];
                double a = m.Angle(i);
                double r = m.OptionRadius * (1 + 0.85 * BlobPainter.Factor(a, m.Bulge));
                var p = new Point(center.X + shift.X + Math.Cos(a) * r, center.Y + shift.Y + Math.Sin(a) * r);
                bool launched = m.LaunchedIndex == i && m.Phase == Phase.Launching;
                double emphasis = m.Emphasis.TryGetValue(item.Id, out var e) ? e : 1;
                double scale = emphasis * (1 + 0.18 * m.SelectAmount(i)) * (launched ? 1.5 : 1);
                double opacity = idle ? 1 : launched ? 0.9 : 0;
                BlobPainter.DrawOption(dc, p, item.Glyph, item.Thumb, item.Label, m.Selected == i, m.Selected != null && m.Selected != i,
                                       scale, item.Id == m.FavoriteId, theme.Glow, ppd, m.Kind == NebulaKind.Eco, opacity);
            }

            DrawCenter(dc, center + shift, ppd, theme);
            dc.Pop();
            dc.Pop();
        }

        void DrawCenter(DrawingContext dc, Point c, double ppd, NebulaTheme theme)
        {
            var m = Model;
            switch (m.Phase)
            {
                case Phase.Idle:
                case Phase.Launching:
                    if (m.Selected is int s && s < m.Items.Count)
                    {
                        BlobPainter.DrawLabel(dc, m.Kind == NebulaKind.Eco ? tr("Incolla") : m.Items[s].Label, new Point(c.X, c.Y - 13), 15, FontWeights.SemiBold, ppd, 120);
                        BlobPainter.DrawLabel(dc, m.Holding ? tr("rilascia") : tr("clic"), new Point(c.X, c.Y + 7), 8, FontWeights.Medium, ppd, 0, 1, 0.6);
                    }
                    else if (m.Kind == NebulaKind.Eco)
                    {
                        BlobPainter.DrawGlyph(dc, Glyph.Paste, new Point(c.X, c.Y - 6), 20, Colors.White, ppd);
                        BlobPainter.DrawLabel(dc, m.Badge, new Point(c.X, c.Y + 10), 7.5, FontWeights.Bold, ppd, 0, 1, 0.7);
                    }
                    else if (m.Kind == NebulaKind.Pulsar || m.Kind == NebulaKind.BlackHole)
                    {
                        if (m.Icon != null) dc.DrawImage(m.Icon, new Rect(c.X - 12, c.Y - 20, 24, 24));
                        BlobPainter.DrawLabel(dc, m.Kind == NebulaKind.Pulsar ? "PULSAR" : tr("Buco nero").ToUpperInvariant(), new Point(c.X, c.Y + 8), 7.5, FontWeights.Bold, ppd, 0, 1, 0.75);
                    }
                    else if (m.CanCopy)
                    {
                        double r = NebulaModel.Deadzone * (m.CenterHover ? 1.06 : 1);
                        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(m.CenterHover ? 51 : 26), 255, 255, 255)),
                                       new Pen(new SolidColorBrush(Color.FromArgb((byte)(m.CenterHover ? 166 : 72), 255, 255, 255)), 1), c, r, r);
                        if (m.Icon != null) dc.DrawImage(m.Icon, new Rect(c.X - 11, c.Y - 17, 22, 22));
                        BlobPainter.DrawLabel(dc, tr("Copia"), new Point(c.X, c.Y + 6), 8.5, FontWeights.Bold, ppd);
                    }
                    else
                    {
                        if (m.Icon != null) dc.DrawImage(m.Icon, new Rect(c.X - 13, c.Y - 20, 26, 26));
                        BlobPainter.DrawLabel(dc, tr("Appunti").ToUpperInvariant() + " · " + m.Badge, new Point(c.X, c.Y + 9), 7.5, FontWeights.Bold, ppd, 100, 1, 0.75);
                    }
                    break;
                case Phase.Converting:
                    BlobPainter.DrawRing(dc, c, 18, m.Progress, Colors.White, 2.5);
                    BlobPainter.DrawLabel(dc, ((int)(m.Progress * 100)).ToString(), new Point(c.X, c.Y - 8), 11, FontWeights.SemiBold, ppd);
                    break;
                case Phase.Done:
                    BlobPainter.DrawGlyph(dc, Glyph.Check, new Point(c.X, c.Y - 7), 16, Colors.White, ppd);
                    BlobPainter.DrawLabel(dc, m.Message, new Point(c.X, c.Y + 5), 7.5, FontWeights.SemiBold, ppd, 90, 1, 0.8);
                    if (m.CanUndo) BlobPainter.DrawLabel(dc, tr("Ctrl+Z annulla"), new Point(c.X, c.Y + 16), 6.5, FontWeights.Medium, ppd, 0, 1, 0.5);
                    break;
                case Phase.Failed:
                    BlobPainter.DrawGlyph(dc, Glyph.Warning, new Point(c.X, c.Y - 26), 16, Colors.White, ppd);
                    BlobPainter.DrawLabel(dc, m.Message, new Point(c.X, c.Y - 12), 8.5, FontWeights.Medium, ppd, 124, 4);
                    break;
            }
        }
    }

    /// Transparent, never-activating window that hosts a nebula.
    public sealed class OverlayWindow : Window
    {
        public OverlayWindow(bool clickThrough = false)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -30000; Top = -30000;
            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
                if (clickThrough) ex |= Native.WS_EX_TRANSPARENT;
                Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex);
            };
        }

        public IntPtr Handle => new WindowInteropHelper(this).Handle;

        /// Places the window (sideDip × sideDip) centred on a physical point, clamped to the screen.
        public void PlaceAt(Native.POINT p, double widthDip, double heightDip, double slackDip = 0)
        {
            double s = Native.ScaleAt(p);
            int w = (int)Math.Round(widthDip * s), h = (int)Math.Round(heightDip * s);
            int x = p.X - w / 2, y = p.Y - h / 2;
            if (slackDip >= 0)
            {
                var work = Native.WorkArea(p);
                int slack = (int)(slackDip * s);
                x = Math.Min(Math.Max(x, work.Left - slack), work.Right - w + slack);
                y = Math.Min(Math.Max(y, work.Top - slack), work.Bottom - h + slack);
            }
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);

        public Native.RECT ScreenRect
        {
            get { GetWindowRect(Handle, out var r); return r; }
        }
    }

    // MARK: - Controller

    public sealed class NebulaController
    {
        OverlayWindow window;
        NebulaCanvas canvas;
        NebulaModel model;
        readonly Stopwatch clock = new Stopwatch();
        double last;

        public Action<EcoEntry> OnPaste = delegate { };
        public Action<Tool, List<string>> OnPanel = delegate { };

        public bool IsVisible => window != null;
        public NebulaKind? Kind => model?.Kind;
        public bool IsHolding => model?.Holding ?? false;
        public bool IsIdle => model != null && model.Phase == Phase.Idle;

        public void PresentFiles(List<string> paths, bool fromClipboard, bool holding)
        {
            var files = paths.Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p)).ToList();
            if (files.Count == 0) { UI.Beep(); return; }
            Show(new NebulaModel(files, fromClipboard, holding));
        }

        public void PresentEco(List<EcoEntry> entries, bool holding) => Show(new NebulaModel(entries.ToList(), holding));

        public void PresentTools(List<Tool> tools, List<string> files, NebulaKind kind, bool holding)
        {
            if (files.Count == 0 || tools.Count == 0) { UI.Beep(); return; }
            Show(new NebulaModel(tools, files, kind, holding));
        }

        void Show(NebulaModel m)
        {
            Close();
            model = m;
            m.OnClose = () => { if (model == m) Close(); };
            m.OnPaste = e => OnPaste(e);
            m.OnPanel = (t, f) => OnPanel(t, f);

            canvas = new NebulaCanvas { Model = m, Width = NebulaCanvas.Side, Height = NebulaCanvas.Side };
            window = new OverlayWindow { Width = NebulaCanvas.Side, Height = NebulaCanvas.Side, Content = canvas };
            window.MouseLeftButtonUp += (s, e) => model?.Click(Pointer());
            window.Show();
            window.PlaceAt(Native.Cursor(), NebulaCanvas.Side, NebulaCanvas.Side, 50);
            clock.Restart();
            last = 0;
            CompositionTarget.Rendering += OnFrame;
        }

        /// Pointer relative to the nebula's center, in DIPs.
        Vector Pointer()
        {
            if (window == null) return new Vector();
            var r = window.ScreenRect;
            var p = Native.Cursor();
            double scale = (r.Right - r.Left) / NebulaCanvas.Side;
            if (scale <= 0) scale = 1;
            return new Vector((p.X - (r.Left + r.Right) / 2.0) / scale, (p.Y - (r.Top + r.Bottom) / 2.0) / scale);
        }

        void OnFrame(object sender, EventArgs e)
        {
            if (model == null) return;
            double now = clock.Elapsed.TotalSeconds;
            double dt = Math.Min(now - last, 1.0 / 30);
            last = now;
            if (dt <= 0) return;
            model.Tick(dt, Pointer());
            canvas?.InvalidateVisual();
        }

        public void Release() => model?.Release();
        public void CancelHold() => model?.CancelHold();
        public void Dismiss() => model?.RequestClose();
        public bool HandleKey(int vk) => model != null && model.HandleKey(vk);

        public void MouseDown(int x, int y)
        {
            if (window == null || model == null) return;
            var r = window.ScreenRect;
            if (x < r.Left || x > r.Right || y < r.Top || y > r.Bottom) model.OutsideClick();
        }

        public void Close()
        {
            CompositionTarget.Rendering -= OnFrame;
            window?.Close();
            window = null;
            canvas = null;
            model = null;
        }
    }
}
