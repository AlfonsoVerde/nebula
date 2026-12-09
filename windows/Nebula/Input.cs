using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Nebula
{
    public struct Modifiers
    {
        public bool Ctrl, Alt, Shift, Win;
        public bool Matches(Shortcut s) => s != null && s.Ctrl == Ctrl && s.Alt == Alt && s.Shift == Shift && s.Win == Win;
        public bool None => !Ctrl && !Alt && !Shift && !Win;
    }

    /// System-wide low-level keyboard and mouse hooks.
    /// - trigger: the chosen modifier held on its own (press / release / interrupted when
    ///   used with another key or the mouse, e.g. Alt+Tab, Alt-click);
    /// - combos: Pulsar, Buco nero, Eco, Ctrl+Z; swallowed only when Nebula uses them;
    /// - while a nebula is open: Esc, Enter and digits.
    public sealed class InputHook
    {
        public Action TriggerPress = delegate { };
        public Action TriggerRelease = delegate { };
        public Action TriggerInterrupt = delegate { };
        public Action ModifiersChanged = delegate { };
        public Func<Modifiers, int, bool> Combo = (m, vk) => false;
        public Func<int, bool> NebulaKey = vk => false;
        public Action<int, int> MouseDown = delegate { };

        public int TriggerVk = 0xA4;
        public bool TriggerHeld => triggerDown;
        public int MouseButtonsDown { get; private set; }

        readonly bool[] down = new bool[256];
        readonly HashSet<int> swallowed = new HashSet<int>();
        bool triggerDown, interrupted;
        IntPtr keyHook, mouseHook;
        Native.HookProc keyProc, mouseProc; // kept alive for the GC

        public void Start()
        {
            keyProc = KeyProc;
            mouseProc = MouseProc;
            IntPtr module = Native.GetModuleHandle(null);
            keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyProc, module, 0);
            mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, module, 0);
        }

        public void Stop()
        {
            if (keyHook != IntPtr.Zero) Native.UnhookWindowsHookEx(keyHook);
            if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
            keyHook = mouseHook = IntPtr.Zero;
        }

        public Modifiers Current => new Modifiers
        {
            Ctrl = down[0xA2] || down[0xA3],
            Alt = down[0xA4] || down[0xA5],
            Shift = down[0xA0] || down[0xA1],
            Win = down[0x5B] || down[0x5C]
        };

        static bool IsModifier(int vk) => vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x10 or 0x11 or 0x12;

        bool OthersDown()
        {
            for (int vk = 0; vk < 256; vk++)
                if (down[vk] && vk != TriggerVk) return true;
            return false;
        }

        void Interrupt()
        {
            if (triggerDown && !interrupted)
            {
                interrupted = true;
                Safe(TriggerInterrupt);
            }
        }

        static void Safe(Action a)
        {
            try { a(); } catch { }
        }

        IntPtr KeyProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0) return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (k.dwExtraInfo == Native.InjectedTag) return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
            int vk = (int)(k.vkCode & 0xFF);
            int msg = wParam.ToInt32();
            bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;

            if (isDown)
            {
                bool repeat = down[vk];
                down[vk] = true;
                if (swallowed.Contains(vk)) return new IntPtr(1);

                if (vk == TriggerVk)
                {
                    if (!repeat)
                    {
                        triggerDown = true;
                        interrupted = OthersDown();
                        if (!interrupted) Safe(TriggerPress);
                    }
                    Safe(ModifiersChanged);
                }
                else if (IsModifier(vk))
                {
                    Interrupt();
                    Safe(ModifiersChanged);
                }
                else
                {
                    bool nebulaKey = false;
                    try { nebulaKey = NebulaKey(vk); } catch { }
                    if (nebulaKey) { swallowed.Add(vk); return new IntPtr(1); }
                    Interrupt();
                    bool combo = false;
                    if (!repeat) { try { combo = Combo(Current, vk); } catch { } }
                    if (combo) { swallowed.Add(vk); return new IntPtr(1); }
                }
            }
            else
            {
                down[vk] = false;
                if (swallowed.Remove(vk)) return new IntPtr(1);
                if (vk == TriggerVk && triggerDown)
                {
                    triggerDown = false;
                    if (!interrupted) Safe(TriggerRelease);
                    interrupted = false;
                }
                if (IsModifier(vk)) Safe(ModifiersChanged);
            }
            return Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
        }

        IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN)
                {
                    MouseButtonsDown++;
                    Interrupt();
                    var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    Safe(() => MouseDown(m.pt.X, m.pt.Y));
                }
                else if (msg is Native.WM_LBUTTONUP or Native.WM_RBUTTONUP or Native.WM_MBUTTONUP or Native.WM_XBUTTONUP)
                {
                    MouseButtonsDown = Math.Max(0, MouseButtonsDown - 1);
                }
            }
            return Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        /// Pressing Alt alone and releasing it opens the menu bar in many apps.
        /// An unassigned key (vkE8) in between cancels that, like AutoHotkey's "menu mask".
        public static void MaskMenu() => Native.SendKeys((0xE8, false), (0xE8, true));
    }

    /// File Explorer: is it in front, is the file list focused, what is selected.
    public static class Explorer
    {
        public static bool IsExplorer(IntPtr hwnd)
        {
            string cls = Native.ClassOf(hwnd);
            return cls == "CabinetWClass" || cls == "ExploreWClass";
        }

        public static bool InFront => IsExplorer(Native.GetForegroundWindow());

        /// False while renaming a file or typing in the address / search box.
        public static bool FocusOnFiles
        {
            get
            {
                var fg = Native.GetForegroundWindow();
                uint tid = Native.GetWindowThreadProcessId(fg, out _);
                var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
                if (!Native.GetGUIThreadInfo(tid, ref info)) return true;
                string cls = Native.ClassOf(info.hwndFocus);
                return cls == "" || cls == "DirectUIHWND" || cls == "SysTreeView32" || cls == "SHELLDLL_DefView";
            }
        }

        /// Selected items of the Explorer window in front (the visible tab on Windows 11).
        public static List<string> Selection()
        {
            var result = new List<string>();
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (!IsExplorer(fg)) return result;
                string title = Native.TitleOf(fg);
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic windows = shell.Windows();
                int count = windows.Count;
                dynamic best = null;
                int bestScore = -1;
                for (int i = 0; i < count; i++)
                {
                    dynamic w = windows.Item(i);
                    if (w == null) continue;
                    long hwnd;
                    try { hwnd = Convert.ToInt64(w.HWND); } catch { continue; }
                    if (hwnd != fg.ToInt64()) continue;
                    string name = "";
                    try { name = w.LocationName; } catch { }
                    int score = !string.IsNullOrEmpty(name) && title.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    if (score > bestScore) { best = w; bestScore = score; }
                }
                if (best == null) return result;
                dynamic items = best.Document.SelectedItems();
                int n = items.Count;
                for (int i = 0; i < n; i++)
                {
                    dynamic item = items.Item(i);
                    string path = item.Path;
                    if (!string.IsNullOrEmpty(path) && (System.IO.File.Exists(path) || System.IO.Directory.Exists(path))) result.Add(path);
                }
            }
            catch { }
            return result;
        }
    }
}
