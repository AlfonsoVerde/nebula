using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using static Nebula.Loc;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace Nebula
{
    public static class Program
    {
        const string MutexName = "Local\\NebulaFileConverter";

        [STAThread]
        public static void Main(string[] args)
        {
            using var mutex = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                SingleInstance.Send(args);
                return;
            }
            var app = new App(args);
            app.Run();
            GC.KeepAlive(mutex);
        }
    }

    /// Second launches (right-click → "Converti con Nebula", files dropped on the icon)
    /// hand their paths to the running Nebula through a named pipe.
    public static class SingleInstance
    {
        static string PipeName => "NebulaPipe-" + Environment.UserName;

        public static void Send(string[] args)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(2000);
                var bytes = Encoding.UTF8.GetBytes(string.Join("\n", args));
                client.Write(bytes, 0, bytes.Length);
            }
            catch { }
        }

        public static void Listen(Action<string[]> received)
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                        server.WaitForConnection();
                        using var reader = new StreamReader(server, Encoding.UTF8);
                        var text = reader.ReadToEnd();
                        received(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                    }
                    catch { Thread.Sleep(200); }
                }
            }) { IsBackground = true, Name = "NebulaPipe" };
            thread.Start();
        }
    }

    public static class LoginItem
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Enabled
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue("Nebula") != null;
            }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(Key);
                if (value) k.SetValue("Nebula", "\"" + Environment.ProcessPath + "\" --background");
                else k.DeleteValue("Nebula", false);
            }
        }
    }

    /// Right click in Explorer → "Converti con Nebula" (on Windows 11 under "Show more options").
    public static class ShellMenu
    {
        static readonly string[] Roots = { @"Software\Classes\*\shell\Nebula", @"Software\Classes\Directory\shell\Nebula" };

        public static void Apply(bool on)
        {
            foreach (var root in Roots)
            {
                try
                {
                    if (!on) { Registry.CurrentUser.DeleteSubKeyTree(root, false); continue; }
                    using var k = Registry.CurrentUser.CreateSubKey(root);
                    k.SetValue("MUIVerb", tr("Converti con Nebula"));
                    k.SetValue("Icon", Environment.ProcessPath);
                    k.SetValue("MultiSelectModel", "Player");
                    using var c = k.CreateSubKey("command");
                    c.SetValue("", "\"" + Environment.ProcessPath + "\" --open \"%1\"");
                }
                catch { }
            }
        }
    }

    public sealed class App : Application
    {
        public new static App Current => (App)Application.Current;

        readonly string[] startArgs;
        readonly InputHook hook = new InputHook();
        readonly NebulaController nebula = new NebulaController();
        readonly PointerLoader loader = new PointerLoader();
        WF.NotifyIcon tray;
        SettingsWindow settingsWindow;
        DispatcherTimer pendingShow;
        DateTime lastTriggerUp = DateTime.MinValue;
        readonly List<string> queued = new List<string>();
        DispatcherTimer queueTimer;

        const double LoaderSeconds = 1.5;

        public App(string[] args)
        {
            startArgs = args;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Loc.Load();
            Settings.Load();
            DispatcherUnhandledException += (s, ex) => { ex.Handled = true; };

            BuildTray();
            ClipboardHistory.Start();
            ExpiryStore.Start();
            ShellMenu.Apply(Settings.Current.ContextMenu);

            nebula.OnPaste = ClipboardHistory.Paste;
            nebula.OnPanel = (tool, files) => ToolPanels.Open(tool, files);

            hook.TriggerPress = TriggerDown;
            hook.TriggerRelease = TriggerUp;
            hook.TriggerInterrupt = TriggerInterrupted;
            hook.ModifiersChanged = ModifiersChanged;
            hook.Combo = Combo;
            hook.NebulaKey = NebulaKey;
            hook.MouseDown = (x, y) => nebula.MouseDown(x, y);
            ApplyTrigger();
            hook.Start();

            queueTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            queueTimer.Tick += (s, ev) => { queueTimer.Stop(); var list = queued.ToList(); queued.Clear(); if (list.Count > 0) nebula.PresentFiles(list, false, false); };
            SingleInstance.Listen(args => UI.Post(() => Open(args)));
            Open(startArgs);

            if (!Settings.Current.FirstLaunchDone)
            {
                Settings.Current.FirstLaunchDone = true;
                Settings.Save();
                if (!LoginItem.Enabled) LoginItem.Enabled = true;
                OpenSettings();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            hook.Stop();
            if (tray != null) tray.Visible = false;
            base.OnExit(e);
        }

        public void ApplyTrigger() => hook.TriggerVk = Settings.Current.Trigger == TriggerKey.RightCtrl ? 0xA3 : 0xA4;

        /// "--open path" from the context menu, or paths dropped on the icon.
        void Open(string[] args)
        {
            var paths = args.Where(a => !a.StartsWith("--")).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (paths.Count == 0) return;
            queued.AddRange(paths.Where(p => !queued.Contains(p)));
            queueTimer.Stop();
            queueTimer.Start();
        }

        // MARK: Trigger key

        void TriggerDown()
        {
            var s = Settings.Current;
            if (!s.NebulaOn || Settings.Recording || nebula.IsVisible || loader.IsActive || hook.MouseButtonsDown > 0) return;
            bool doubleTap = (DateTime.Now - lastTriggerUp).TotalSeconds < 0.4;

            if (Explorer.InFront && Explorer.FocusOnFiles)
            {
                // Short grace so Alt+key combos and Alt-clicks don't flash the nebula.
                pendingShow?.Stop();
                pendingShow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                pendingShow.Tick += (o, e) =>
                {
                    pendingShow?.Stop();
                    if (!hook.TriggerHeld || hook.MouseButtonsDown > 0) return;
                    var files = Explorer.Selection();
                    if (files.Count > 0)
                    {
                        MaskMenu();
                        nebula.PresentFiles(files, false, true);
                    }
                    else if (s.ClipboardOutsideExplorer)
                    {
                        loader.Start(doubleTap ? LoaderSeconds / 2 : LoaderSeconds, ShowClipboard);
                    }
                };
                pendingShow.Start();
                return;
            }
            if (!s.ClipboardOutsideExplorer) return;
            loader.Start(doubleTap ? LoaderSeconds / 2 : LoaderSeconds, ShowClipboard);
        }

        void ShowClipboard()
        {
            if (!hook.TriggerHeld) return;
            var source = ClipboardSource.Materialize();
            if (source == null) { UI.Beep(); return; }
            MaskMenu();
            nebula.PresentFiles(source.Value.files, source.Value.temporary, true);
        }

        void MaskMenu()
        {
            if (Settings.Current.Trigger == TriggerKey.LeftAlt || hook.Current.Alt) InputHook.MaskMenu();
        }

        void TriggerUp()
        {
            lastTriggerUp = DateTime.Now;
            pendingShow?.Stop();
            loader.Cancel();
            if (nebula.Kind == NebulaKind.Nebula) nebula.Release();
        }

        void TriggerInterrupted()
        {
            pendingShow?.Stop();
            loader.Cancel();
            if (nebula.Kind == NebulaKind.Nebula) nebula.CancelHold();
        }

        /// Eco lives while its modifiers are held; Pulsar and Buco nero while Alt is held.
        void ModifiersChanged()
        {
            if (!nebula.IsVisible || !nebula.IsHolding) return;
            var m = hook.Current;
            var s = Settings.Current;
            Shortcut sc = nebula.Kind switch { NebulaKind.Eco => s.Eco, NebulaKind.Pulsar => s.Pulsar, NebulaKind.BlackHole => s.BlackHole, _ => null };
            if (sc == null) return;
            bool held = (!sc.Ctrl || m.Ctrl) && (!sc.Alt || m.Alt) && (!sc.Shift || m.Shift) && (!sc.Win || m.Win);
            if (!sc.HasModifier || !held) UI.Post(nebula.Release);
        }

        // MARK: Combos (called inside the keyboard hook: must be quick)

        bool Combo(Modifiers m, int vk)
        {
            if (Settings.Recording) return false;
            var s = Settings.Current;
            if (vk == 0x5A && m.Ctrl && !m.Alt && !m.Shift && !m.Win && UndoCenter.OwnsCtrlZ)
            {
                UI.Post(() => UndoCenter.Undo());
                return true;
            }
            if (s.EcoOn && vk == s.Eco.Vk && m.Matches(s.Eco) && ClipboardHistory.Entries.Count > 0)
            {
                UI.Post(ShowEco);
                return true;
            }
            if (Explorer.InFront && Explorer.FocusOnFiles)
            {
                if (s.PulsarOn && vk == s.Pulsar.Vk && m.Matches(s.Pulsar)) { UI.Post(() => ShowTools(NebulaKind.Pulsar)); return true; }
                if (s.BlackHoleOn && vk == s.BlackHole.Vk && m.Matches(s.BlackHole)) { UI.Post(() => ShowTools(NebulaKind.BlackHole)); return true; }
            }
            return false;
        }

        bool NebulaKey(int vk)
        {
            if (!nebula.IsVisible) return false;
            bool relevant = vk == 0x1B || vk == 0x0D || (vk >= 0x30 && vk <= 0x39) || (vk >= 0x60 && vk <= 0x69);
            if (!relevant) return false;
            if (vk != 0x1B && vk != 0x0D && !nebula.IsIdle) return false;
            UI.Post(() => nebula.HandleKey(vk));
            return true;
        }

        void ShowEco()
        {
            pendingShow?.Stop();
            loader.Cancel();
            MaskMenu();
            nebula.PresentEco(ClipboardHistory.Entries, true);
        }

        void ShowTools(NebulaKind kind)
        {
            var files = Explorer.Selection();
            if (files.Count == 0) { UI.Beep(); return; }
            pendingShow?.Stop();
            loader.Cancel();
            MaskMenu();
            var tools = kind == NebulaKind.Pulsar ? ToolInfo.Pulsar(files) : ToolInfo.BlackHole(files);
            var sc = kind == NebulaKind.Pulsar ? Settings.Current.Pulsar : Settings.Current.BlackHole;
            var m = hook.Current;
            bool holding = sc.HasModifier && (!sc.Alt || m.Alt) && (!sc.Ctrl || m.Ctrl);
            nebula.PresentTools(tools, files, kind, holding);
        }

        // MARK: Tray

        void BuildTray()
        {
            tray = new WF.NotifyIcon
            {
                Text = "Nebula",
                Icon = SD.Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? SD.SystemIcons.Application,
                Visible = true,
                ContextMenuStrip = new WF.ContextMenuStrip()
            };
            var menu = tray.ContextMenuStrip;
            menu.Items.Add(tr("Apri file…"), null, (s, e) => OpenFiles());
            var undo = new WF.ToolStripMenuItem(tr("Annulla ultima azione di Nebula"), null, (s, e) => UndoCenter.Undo());
            menu.Items.Add(undo);
            menu.Items.Add(tr("Impostazioni…"), null, (s, e) => OpenSettings());
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(tr("Esci da Nebula"), null, (s, e) => Shutdown());
            menu.Opening += (s, e) => undo.Enabled = UndoCenter.CanUndo;
            tray.MouseDoubleClick += (s, e) => OpenSettings();
        }

        void OpenFiles()
        {
            var dialog = new OpenFileDialog { Multiselect = true, Title = tr("Scegli i file da convertire") };
            if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
                nebula.PresentFiles(dialog.FileNames.ToList(), false, false);
        }

        public void OpenSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsWindow();
                settingsWindow.Closed += (s, e) => settingsWindow = null;
                settingsWindow.Show();
            }
            settingsWindow.Activate();
        }
    }
}
