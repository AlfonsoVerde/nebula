using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using static Nebula.Loc;

namespace Nebula
{
    public static class ClipboardUtil
    {
        /// The clipboard is shared: another app may hold it for a moment.
        public static T Retry<T>(Func<T> f)
        {
            for (int i = 0; ; i++)
            {
                try { return f(); }
                catch (COMException) when (i < 8) { System.Threading.Thread.Sleep(30); }
                catch (ExternalException) when (i < 8) { System.Threading.Thread.Sleep(30); }
            }
        }

        public static void Retry(Action a) => Retry(() => { a(); return true; });

        public static void SetText(string text) => Retry(() => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true));

        public static readonly string[] Concealed = { "ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore" };
    }

    /// A copy of everything on the clipboard, to put it back on undo or from Eco.
    public sealed class PasteboardSnapshot
    {
        public readonly Dictionary<string, object> Data = new Dictionary<string, object>();
        public bool IsEmpty => Data.Count == 0;

        public static PasteboardSnapshot Capture()
        {
            var snapshot = new PasteboardSnapshot();
            IDataObject obj;
            try { obj = ClipboardUtil.Retry(() => Clipboard.GetDataObject()); } catch { return snapshot; }
            if (obj == null) return snapshot;
            long total = 0;
            foreach (var format in obj.GetFormats(false))
            {
                try
                {
                    object value = obj.GetData(format, false);
                    switch (value)
                    {
                        case MemoryStream ms: var bytes = ms.ToArray(); total += bytes.Length; snapshot.Data[format] = bytes; break;
                        case string s: total += s.Length * 2; snapshot.Data[format] = s; break;
                        case string[] arr: snapshot.Data[format] = arr; break;
                        case BitmapSource bmp: if (bmp.CanFreeze) bmp.Freeze(); snapshot.Data[format] = bmp; break;
                    }
                }
                catch { }
                if (total > 60_000_000) break;
            }
            return snapshot;
        }

        public void Restore()
        {
            var data = new DataObject();
            foreach (var kv in Data)
            {
                try { data.SetData(kv.Key, kv.Value is byte[] b ? new MemoryStream(b) : kv.Value, false); } catch { }
            }
            try { ClipboardUtil.Retry(() => Clipboard.SetDataObject(data, true)); } catch { }
        }
    }

    // MARK: - Clipboard as a conversion source

    public static class ClipboardSource
    {
        public static string Directory => Path.Combine(AppPaths.Local, "Appunti");

        public static bool IsTemporary(string path)
            => Path.GetFullPath(path).StartsWith(Path.GetFullPath(Directory), StringComparison.OrdinalIgnoreCase);

        /// Copied files are used as they are; images and text are written to a temporary file.
        public static (List<string> files, bool temporary)? Materialize()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList().Cast<string>().Where(p => File.Exists(p) || System.IO.Directory.Exists(p)).ToList();
                    if (list.Count > 0) return (list, false);
                }
                try { System.IO.Directory.Delete(Directory, true); } catch { }
                System.IO.Directory.CreateDirectory(Directory);

                (List<string>, bool)? Save(byte[] data, string name)
                {
                    string path = Path.Combine(Directory, name);
                    File.WriteAllBytes(path, data);
                    return (new List<string> { path }, true);
                }

                var obj = Clipboard.GetDataObject();
                bool hasText = Clipboard.ContainsText() && Clipboard.GetText().Trim().Length > 0;
                if (obj != null && obj.GetDataPresent("PNG") && obj.GetData("PNG") is MemoryStream png)
                    return Save(png.ToArray(), tr("Immagine dagli appunti") + ".png");
                if (Clipboard.ContainsImage() && !hasText)
                {
                    var image = Clipboard.GetImage();
                    if (image != null)
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(image));
                        using var ms = new MemoryStream();
                        enc.Save(ms);
                        return Save(ms.ToArray(), tr("Immagine dagli appunti") + ".png");
                    }
                }
                if (Clipboard.ContainsData(DataFormats.Rtf) && Clipboard.GetData(DataFormats.Rtf) is string rtf)
                    return Save(Encoding.ASCII.GetBytes(rtf), tr("Testo dagli appunti") + ".rtf");
                if (Clipboard.ContainsData(DataFormats.Html) && Clipboard.GetData(DataFormats.Html) is string cfHtml)
                {
                    string html = HtmlFragment(cfHtml);
                    if (html.Length > 0) return Save(new UTF8Encoding(false).GetBytes(html), tr("Testo dagli appunti") + ".html");
                }
                if (hasText)
                {
                    string text = Clipboard.GetText();
                    bool md = text.Contains("\n# ") || text.StartsWith("# ") || text.Contains("**") || text.Contains("\n- ");
                    return Save(new UTF8Encoding(false).GetBytes(text), tr("Testo dagli appunti") + (md ? ".md" : ".txt"));
                }
            }
            catch { }
            return null;
        }

        /// CF_HTML has a header with byte offsets; keep only the HTML.
        static string HtmlFragment(string cf)
        {
            var m = Regex.Match(cf, "StartHTML:(\\d+)");
            int start = m.Success ? cf.IndexOf("<html", StringComparison.OrdinalIgnoreCase) : -1;
            if (start < 0) start = cf.IndexOf('<');
            return start >= 0 ? cf.Substring(start) : "";
        }
    }

    // MARK: - Results back to the clipboard

    public static class ClipboardWriter
    {
        public static void Put(IList<string> paths)
        {
            var data = new DataObject();
            var files = new StringCollection();
            files.AddRange(paths.ToArray());
            data.SetFileDropList(files);
            if (paths.Count == 1)
            {
                string p = paths[0];
                string ext = FileInspector.Ext(p);
                try
                {
                    if (FileInspector.Kind(p) == FileKind.Image && ext != "heic" && ext != "webp")
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(p);
                        bmp.EndInit();
                        bmp.Freeze();
                        data.SetImage(bmp);
                        if (ext == "png") data.SetData("PNG", new MemoryStream(File.ReadAllBytes(p)), false);
                    }
                    if (new[] { "md", "txt", "html", "csv", "json" }.Contains(ext))
                        data.SetText(File.ReadAllText(p), TextDataFormat.UnicodeText);
                    if (ext == "rtf") data.SetData(DataFormats.Rtf, File.ReadAllText(p));
                }
                catch { }
            }
            ClipboardUtil.Retry(() => Clipboard.SetDataObject(data, true));
        }
    }

    // MARK: - Eco: the last copied items

    public sealed class EcoEntry
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Label;
        public string Glyph;
        public BitmapSource Thumbnail;
        public PasteboardSnapshot Snapshot;
        public string Signature;
    }

    public static class ClipboardHistory
    {
        public static readonly List<EcoEntry> Entries = new List<EcoEntry>();
        const int Capacity = 3;
        static HwndSource source;
        static System.Windows.Threading.DispatcherTimer debounce;

        public static void Start()
        {
            var p = new HwndSourceParameters("NebulaClipboard") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) };
            source = new HwndSource(p);
            source.AddHook(Hook);
            Native.AddClipboardFormatListener(source.Handle);
            debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            debounce.Tick += (s, e) => { debounce.Stop(); Capture(); };
            Capture();
        }

        static IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_CLIPBOARDUPDATE) { debounce.Stop(); debounce.Start(); }
            return IntPtr.Zero;
        }

        /// Read the clipboard right away (after Nebula wrote to it).
        public static void Refresh() => Capture();

        static void Capture()
        {
            try
            {
                var obj = ClipboardUtil.Retry(() => Clipboard.GetDataObject());
                if (obj == null) return;
                var formats = obj.GetFormats(false);
                if (formats.Any(f => ClipboardUtil.Concealed.Contains(f))) return;

                string label, glyph, signature;
                BitmapSource thumb = null;
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                    if (files.Count == 0) return;
                    label = files.Count == 1 ? Path.GetFileName(files[0].TrimEnd('\\')) : tr("%d file", files.Count);
                    glyph = Nebula.Glyph.Document;
                    thumb = ShellIcon.For(files[0]);
                    signature = "f:" + string.Join("|", files);
                }
                else if (Clipboard.ContainsText() && Clipboard.GetText().Trim().Length > 0)
                {
                    string text = Clipboard.GetText();
                    string flat = Regex.Replace(text, "\\s+", " ").Trim();
                    label = flat.Length > 26 ? flat.Substring(0, 25) + "…" : flat;
                    glyph = Nebula.Glyph.Text;
                    signature = "t:" + (text.Length > 400 ? text.Substring(0, 400) : text);
                }
                else if (Clipboard.ContainsImage())
                {
                    var image = Clipboard.GetImage();
                    if (image == null) return;
                    label = tr("Immagine");
                    glyph = Nebula.Glyph.Photo;
                    double s = 64.0 / Math.Max(image.PixelWidth, image.PixelHeight);
                    thumb = s < 1 ? new TransformedBitmap(image, new System.Windows.Media.ScaleTransform(s, s)) : image;
                    if (thumb.CanFreeze) thumb.Freeze();
                    signature = "i:" + image.PixelWidth + "x" + image.PixelHeight + ":" + DateTime.Now.Ticks / 10_000_000;
                }
                else return;

                var snapshot = PasteboardSnapshot.Capture();
                if (snapshot.IsEmpty) return;
                Entries.RemoveAll(e => e.Signature == signature);
                Entries.Insert(0, new EcoEntry { Label = label, Glyph = glyph, Thumbnail = thumb, Snapshot = snapshot, Signature = signature });
                if (Entries.Count > Capacity) Entries.RemoveRange(Capacity, Entries.Count - Capacity);
            }
            catch { }
        }

        public static void Remove(IEnumerable<string> paths)
        {
            var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            Entries.RemoveAll(e => e.Signature.StartsWith("f:") && e.Signature.Substring(2).Split('|').Any(set.Contains));
        }

        /// Puts the entry back on the clipboard and pastes it into the app in front,
        /// once the shortcut's keys have been let go.
        public static async void Paste(EcoEntry entry)
        {
            entry.Snapshot.Restore();
            for (int i = 0; i < 50 && (Native.IsDown(0x11) || Native.IsDown(0x12) || Native.IsDown(0x10) || Native.IsDown(0x5B)); i++)
                await Task.Delay(20);
            await Task.Delay(60);
            Native.SendKeys((0x11, false), (0x56, false), (0x56, true), (0x11, true));
        }
    }

    public static class ShellIcon
    {
        public static BitmapSource For(string path)
        {
            try
            {
                var info = new Native.SHFILEINFO();
                Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_ICON | Native.SHGFI_LARGEICON);
                if (info.hIcon == IntPtr.Zero) return null;
                var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                Native.DestroyIcon(info.hIcon);
                source.Freeze();
                return source;
            }
            catch { return null; }
        }
    }
}
