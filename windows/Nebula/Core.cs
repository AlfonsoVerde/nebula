using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Nebula
{
    /// Localized text. Keys are the Italian strings (as in the Mac app); translations
    /// are embedded in strings.json and picked from the Windows display language.
    public static class Loc
    {
        private static Dictionary<string, string> map;

        public static void Load()
        {
            var culture = CultureInfo.CurrentUICulture;
            string code = culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : culture.TwoLetterISOLanguageName;
            if (code == "it") return;
            try
            {
                using var stream = typeof(Loc).Assembly.GetManifestResourceStream("strings.json");
                var all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream);
                if (!all.TryGetValue(code, out map)) map = all["en"];
            }
            catch { map = null; }
        }

        public static string tr(string key) => map != null && map.TryGetValue(key, out var v) ? v : key;

        /// printf-style placeholders (%@, %d, %03d), like the Mac strings.
        public static string tr(string key, params object[] args)
        {
            int i = 0;
            string fmt = tr(key).Replace("{", "{{").Replace("}", "}}");
            fmt = Regex.Replace(fmt, "%(0?\\d+)?[d@s]", m =>
            {
                string width = m.Groups[1].Value;
                string token = width.StartsWith("0") ? "{" + i + ":D" + width.TrimStart('0') + "}" : "{" + i + "}";
                i++;
                return token;
            });
            return string.Format(CultureInfo.CurrentCulture, fmt, args);
        }
    }

    public static class AppPaths
    {
        public static string Roaming => Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nebula"));
        public static string Local => Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nebula"));
        public static string AppDir => AppContext.BaseDirectory;

        public static string Downloads
        {
            get
            {
                var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (Native.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
                {
                    string s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }

        private static string Ensure(string dir)
        {
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    // MARK: - Shortcuts & settings

    public enum TriggerKey { LeftAlt, RightCtrl }

    public sealed class Shortcut
    {
        public int Vk { get; set; }
        public bool Ctrl { get; set; }
        public bool Alt { get; set; }
        public bool Shift { get; set; }
        public bool Win { get; set; }

        public Shortcut() { }
        public Shortcut(int vk, bool ctrl, bool alt, bool shift = false, bool win = false)
        {
            Vk = vk; Ctrl = ctrl; Alt = alt; Shift = shift; Win = win;
        }

        public bool SameAs(Shortcut o) => o != null && o.Vk == Vk && o.Ctrl == Ctrl && o.Alt == Alt && o.Shift == Shift && o.Win == Win;
        public bool HasModifier => Ctrl || Alt || Shift || Win;

        public string Display
        {
            get
            {
                var parts = new List<string>();
                if (Ctrl) parts.Add("Ctrl");
                if (Alt) parts.Add("Alt");
                if (Shift) parts.Add(Loc.tr("Maiusc"));
                if (Win) parts.Add("Win");
                parts.Add(KeyName(Vk));
                return string.Join(" + ", parts);
            }
        }

        public static string KeyName(int vk)
        {
            switch (vk)
            {
                case 0x20: return Loc.tr("Spazio");
                case 0x08: return "Backspace";
                case 0x2E: return Loc.tr("Canc");
                case 0x0D: return Loc.tr("Invio");
                case 0x09: return "Tab";
                case 0x25: return "←";
                case 0x26: return "↑";
                case 0x27: return "→";
                case 0x28: return "↓";
                case 0x24: return "Home";
                case 0x23: return "End";
            }
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            return System.Windows.Input.KeyInterop.KeyFromVirtualKey(vk).ToString();
        }
    }

    public sealed class SettingsData
    {
        public TriggerKey Trigger { get; set; } = TriggerKey.LeftAlt;
        public bool ClipboardOutsideExplorer { get; set; } = true;
        public Shortcut Pulsar { get; set; } = new Shortcut(0x20, false, true);
        public Shortcut BlackHole { get; set; } = new Shortcut(0x08, false, true);
        public Shortcut Eco { get; set; } = new Shortcut(0x56, true, true);
        public bool NebulaOn { get; set; } = true;
        public bool PulsarOn { get; set; } = true;
        public bool BlackHoleOn { get; set; } = true;
        public bool EcoOn { get; set; } = true;
        public bool Adaptive { get; set; } = true;
        public bool ContextMenu { get; set; } = true;
        public bool FirstLaunchDone { get; set; }
    }

    public static class Settings
    {
        public static readonly Shortcut PulsarDefault = new Shortcut(0x20, false, true);
        public static readonly Shortcut BlackHoleDefault = new Shortcut(0x08, false, true);
        public static readonly Shortcut EcoDefault = new Shortcut(0x56, true, true);

        public static SettingsData Current { get; private set; } = new SettingsData();
        /// True while a shortcut recorder is listening.
        public static bool Recording { get; set; }

        private static string FilePath => Path.Combine(AppPaths.Roaming, "settings.json");

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath)) ?? new SettingsData();
            }
            catch { Current = new SettingsData(); }
        }

        public static void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }

    // MARK: - Misc helpers

    public delegate void ProgressHandler(double fraction);

    public sealed class NebulaException : Exception
    {
        public NebulaException(string message) : base(message) { }
    }

    public static class UI
    {
        public static Dispatcher Dispatcher => Application.Current.Dispatcher;

        public static Task<T> Run<T>(Func<Task<T>> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();
        public static Task Run(Func<Task> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();
        public static void Post(Action a) => Dispatcher.BeginInvoke(a);

        public static void Beep() => System.Media.SystemSounds.Beep.Play();
    }

    /// HSV → WPF color, like SwiftUI's Color(hue:saturation:brightness:).
    public static class Hsv
    {
        public static System.Windows.Media.Color Color(double h, double s, double v, double a = 1)
        {
            h = ((h % 1) + 1) % 1 * 6;
            int i = (int)Math.Floor(h);
            double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            double r, g, b;
            switch (i)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return System.Windows.Media.Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255),
                (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
        }

        public static System.Windows.Media.Color WithAlpha(System.Windows.Media.Color c, double a)
            => System.Windows.Media.Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
    }
}
