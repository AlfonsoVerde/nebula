using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static Nebula.Loc;

namespace Nebula
{
    // MARK: - Undo (Ctrl+Z)

    public abstract class UndoAction { public abstract void Execute(); }

    /// Created files → Recycle Bin (and the clipboard as it was, if Nebula changed it).
    public sealed class CreatedFiles : UndoAction
    {
        readonly List<string> paths; readonly PasteboardSnapshot restore;
        public CreatedFiles(IEnumerable<string> p, PasteboardSnapshot r = null) { paths = p.ToList(); restore = r; }
        public override void Execute()
        {
            foreach (var p in paths) RecycleBin.Send(p);
            ClipboardHistory.Remove(paths);
            restore?.Restore();
        }
    }

    public sealed class RestoreClipboard : UndoAction
    {
        readonly PasteboardSnapshot snapshot;
        public RestoreClipboard(PasteboardSnapshot s) { snapshot = s; }
        public override void Execute() => snapshot.Restore();
    }

    public sealed class MovedFiles : UndoAction
    {
        readonly List<(string from, string to)> moves; readonly List<string> created;
        public MovedFiles(List<(string from, string to)> m, List<string> c) { moves = m; created = c; }
        public override void Execute()
        {
            for (int i = moves.Count - 1; i >= 0; i--) { try { File.Move(moves[i].to, moves[i].from); } catch { } }
            foreach (var dir in created)
            {
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any(e => !Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))) Directory.Delete(dir, true); }
                catch { }
            }
        }
    }

    public sealed class ReplacedFiles : UndoAction
    {
        readonly List<(string original, string backup)> pairs;
        public ReplacedFiles(List<(string original, string backup)> p) { pairs = p; }
        public override void Execute()
        {
            foreach (var p in pairs) { try { File.Copy(p.backup, p.original, true); } catch { } }
        }
    }

    public sealed class ExpirySet : UndoAction
    {
        readonly List<string> paths;
        public ExpirySet(List<string> p) { paths = p; }
        public override void Execute() => ExpiryStore.Remove(paths);
    }

    /// Right after an action Ctrl+Z belongs to Nebula for 10 seconds (then it goes back
    /// to the apps); the tray menu item works at any time.
    public static class UndoCenter
    {
        static UndoAction pending;
        static DateTime windowEnd;
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

        public static bool CanUndo => pending != null;
        public static bool OwnsCtrlZ => pending != null && DateTime.Now < windowEnd;

        public static void Register(UndoAction action)
        {
            if (action == null) return;
            pending = action;
            windowEnd = DateTime.Now + Window;
        }

        public static bool Undo()
        {
            var action = pending;
            if (action == null) return false;
            pending = null;
            try { action.Execute(); } catch { }
            Toast.Show(tr("Annullato"), Glyph.Undo);
            return true;
        }
    }

    // MARK: - Habits

    /// Learns how you use Nebula, per type of file: often-used options drift to the first
    /// slots one step at a time, get bigger, and the favourite gets a dot.
    /// The flick threshold adapts to how fast you normally move the pointer.
    public static class Habits
    {
        public sealed class Store
        {
            public Dictionary<string, Dictionary<string, double>> Scores { get; set; } = new();
            public Dictionary<string, List<string>> Orders { get; set; } = new();
            public List<double> Speeds { get; set; } = new();
        }

        static Store store;
        static string FilePath => Path.Combine(AppPaths.Local, "habits.json");
        static bool Enabled => Settings.Current.Adaptive;

        static Store S
        {
            get
            {
                if (store != null) return store;
                try { store = File.Exists(FilePath) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) : null; } catch { }
                return store ??= new Store();
            }
        }

        static void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(S)); } catch { }
        }

        public static string Key(IEnumerable<string> paths)
            => string.Join("+", paths.Select(p => { var e = FileInspector.Ext(p); return e.Length == 0 ? FileInspector.Kind(p).ToString() : e; }).Distinct().OrderBy(x => x));

        public static List<string> Arrange(List<string> ids, string key)
        {
            if (!Enabled || !S.Orders.TryGetValue(key, out var saved)) return ids;
            var order = saved.Where(ids.Contains).ToList();
            order.AddRange(ids.Where(i => !order.Contains(i)));
            return order;
        }

        public static void Record(string id, string key, List<string> shown)
        {
            if (!Enabled) return;
            if (!S.Scores.TryGetValue(key, out var scores)) S.Scores[key] = scores = new Dictionary<string, double>();
            foreach (var k in scores.Keys.ToList()) scores[k] *= 0.97;
            scores[id] = (scores.TryGetValue(id, out var v) ? v : 0) + 1;
            var order = Arrange(shown, key);
            for (int i = 1; i < order.Count; i++)
            {
                double above = scores.TryGetValue(order[i - 1], out var a) ? a : 0;
                double here = scores.TryGetValue(order[i], out var h) ? h : 0;
                if (here > above * 1.5 + 0.5) (order[i - 1], order[i]) = (order[i], order[i - 1]);
            }
            S.Orders[key] = order;
            Save();
        }

        public static string Favorite(string key)
        {
            if (!Enabled || !S.Scores.TryGetValue(key, out var scores) || scores.Count == 0) return null;
            var best = scores.OrderByDescending(kv => kv.Value).First();
            return best.Value >= 3 ? best.Key : null;
        }

        /// Share of recent picks per option, once there's enough history.
        public static Dictionary<string, double> Likelihood(string key, List<string> ids)
        {
            var result = new Dictionary<string, double>();
            if (!Enabled || !S.Scores.TryGetValue(key, out var scores)) return result;
            var shown = ids.Select(i => scores.TryGetValue(i, out var v) ? v : 0).ToList();
            double total = shown.Sum();
            if (total < 3) return result;
            for (int i = 0; i < ids.Count; i++) result[ids[i]] = shown[i] / total;
            return result;
        }

        public static void RecordSpeed(double speed)
        {
            if (!Enabled || double.IsNaN(speed) || double.IsInfinity(speed)) return;
            S.Speeds.Add(speed);
            if (S.Speeds.Count > 120) S.Speeds.RemoveRange(0, S.Speeds.Count - 120);
            Save();
        }

        /// Average speed (DIP/s) a move from the center must exceed to count as a flick.
        public static double FlickThreshold
        {
            get
            {
                const double baseline = 1100;
                if (!Enabled || S.Speeds.Count < 8) return baseline;
                var sorted = S.Speeds.OrderBy(x => x).ToList();
                return Math.Max(baseline, sorted[(int)((sorted.Count - 1) * 0.9)] * 1.4);
            }
        }

        public static void Reset()
        {
            store = new Store();
            Save();
        }
    }
}
