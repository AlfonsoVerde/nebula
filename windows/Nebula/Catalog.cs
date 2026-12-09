using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Nebula.Loc;

namespace Nebula
{
    public enum FileKind { Image, Video, Audio, Pdf, RichDocument, Office, Markdown, PlainText, Json, Csv, Archive, Folder, Other }

    public static class FileInspector
    {
        static readonly HashSet<string> Images = Set("png jpg jpeg jpe jfif gif bmp tif tiff webp heic heif avif ico svg psd tga dng cr2 cr3 nef arw raf orf rw2");
        static readonly HashSet<string> Videos = Set("mp4 m4v mov avi wmv mkv webm flv mpg mpeg ts mts m2ts 3gp ogv vob");
        static readonly HashSet<string> Audios = Set("mp3 m4a aac wav wma flac ogg opus aiff aif amr mka");
        static readonly HashSet<string> Rich = Set("docx rtf html htm");
        static readonly HashSet<string> Office = Set("pptx ppt xlsx xls epub msg");
        static readonly HashSet<string> Markdown = Set("md markdown mdown mkd");
        static readonly HashSet<string> Archives = Set("zip 7z rar tar gz tgz bz2 xz tbz cab iso");
        static readonly HashSet<string> Texts = Set("txt log ini cfg conf yaml yml xml toml cs py js ts tsx jsx java c cpp h hpp swift go rs rb php sh bat ps1 sql css scss kt m r tex lua dart vue");
        /// What Media Foundation reads without extra codecs.
        static readonly HashSet<string> NativeMedia = Set("mp4 m4v mov avi wmv mkv 3gp mp3 m4a aac wav wma flac aiff aif");

        static HashSet<string> Set(string s) => new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase);

        public static string Ext(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

        public static FileKind Kind(string path)
        {
            if (Directory.Exists(path)) return FileKind.Folder;
            string e = Ext(path);
            if (e == "pdf") return FileKind.Pdf;
            if (Images.Contains(e)) return FileKind.Image;
            if (Videos.Contains(e)) return FileKind.Video;
            if (Audios.Contains(e)) return FileKind.Audio;
            if (Markdown.Contains(e)) return FileKind.Markdown;
            if (Rich.Contains(e)) return FileKind.RichDocument;
            if (Office.Contains(e)) return FileKind.Office;
            if (e == "json") return FileKind.Json;
            if (e == "csv" || e == "tsv") return FileKind.Csv;
            if (Archives.Contains(e)) return FileKind.Archive;
            if (Texts.Contains(e)) return FileKind.PlainText;
            return FileKind.Other;
        }

        public static bool IsNativeMedia(string path) => NativeMedia.Contains(Ext(path));

        public static string Label(FileKind k) => k switch
        {
            FileKind.Image => tr("Immagine"),
            FileKind.Video => tr("Video"),
            FileKind.Audio => tr("Audio"),
            FileKind.Pdf => "PDF",
            FileKind.RichDocument => tr("Documento"),
            FileKind.Office => "Office",
            FileKind.Markdown => "Markdown",
            FileKind.PlainText => tr("Testo"),
            FileKind.Json => "JSON",
            FileKind.Csv => "CSV",
            FileKind.Archive => tr("Archivio"),
            FileKind.Folder => tr("Cartella"),
            _ => tr("File")
        };

        public static long Size(string path)
        {
            try { return new FileInfo(path).Length; } catch { return -1; }
        }
    }

    /// Glyphs from Segoe Fluent Icons / Segoe MDL2 Assets.
    public static class Glyph
    {
        public const string Photo = "", Camera = "", Globe = "", Picture = "", Library = "",
            Play = "", Grid = "", Document = "", Video = "", Movies = "", Tv = "",
            Audio = "", Music = "", Volume = "", Frame = "", Package = "", Text = "",
            Font = "", Code = "", Robot = "", Zip = "", Folder = "", Mini = "",
            Copy = "", Paste = "", Lock = "", Clear = "", Calendar = "", List = "",
            Recent = "", Rename = "", Cut = "", Mute = "", Person = "", Scan = "",
            Hide = "", Hourglass = "", Filter = "", Restore = "", Check = "",
            Warning = "", Undo = "", Table = "", Braces = "", Merge = "";
    }

    public sealed class Target
    {
        public string Id, Label, Ext, Glyph, Suffix = "";
        public bool Combines, NeedsFFmpeg, NeedsMarkItDown;
        public string Tag => Id.Substring(Id.IndexOf('.') + 1);
        public Target Clone() => (Target)MemberwiseClone();
    }

    public static class ConversionCatalog
    {
        static Target T(string id, string label, string ext, string glyph, string suffix = "", bool ff = false)
            => new Target { Id = id, Label = label, Ext = ext, Glyph = glyph, Suffix = suffix, NeedsFFmpeg = ff };

        public static Target Zip => new Target { Id = "any.zip", Label = "ZIP", Ext = "zip", Glyph = Nebula.Glyph.Zip, Combines = true };
        public static Target Mini => new Target { Id = "any.mini", Label = tr("Mini"), Ext = "", Glyph = Nebula.Glyph.Mini, Suffix = tr(" (mini)") };
        static Target Ai => T("doc.ai", "AI.md", "md", Nebula.Glyph.Robot, tr(" (AI)"));

        static List<Target> Options(FileKind kind)
        {
            switch (kind)
            {
                case FileKind.Image:
                    return new List<Target> {
                        T("image.png", "PNG", "png", Glyph.Photo), T("image.jpg", "JPEG", "jpg", Glyph.Camera),
                        T("image.webp", "WebP", "webp", Glyph.Globe), T("image.heic", "HEIC", "heic", Glyph.Picture),
                        T("image.tiff", "TIFF", "tiff", Glyph.Library), T("image.gif", "GIF", "gif", Glyph.Play),
                        T("image.ico", "ICO", "ico", Glyph.Grid), T("image.pdf", "PDF", "pdf", Glyph.Document) };
                case FileKind.Video:
                    return new List<Target> {
                        T("video.mp4", "MP4", "mp4", Glyph.Video), T("video.hevc", "HEVC", "mp4", Glyph.Movies, " HEVC"),
                        T("video.gif", "GIF", "gif", Glyph.Play), T("video.m4a", "M4A", "m4a", Glyph.Audio),
                        T("video.mp3", "MP3", "mp3", Glyph.Music), T("video.png", tr("Frame"), "png", Glyph.Frame, tr(" frame")),
                        T("video.wmv", "WMV", "wmv", Glyph.Tv), T("video.webm", "WebM", "webm", Glyph.Globe, ff: true),
                        T("video.mkv", "MKV", "mkv", Glyph.Package, ff: true) };
                case FileKind.Audio:
                    return new List<Target> {
                        T("audio.mp3", "MP3", "mp3", Glyph.Music), T("audio.m4a", "M4A", "m4a", Glyph.Audio),
                        T("audio.wav", "WAV", "wav", Glyph.Volume), T("audio.flac", "FLAC", "flac", Glyph.Music),
                        T("audio.wma", "WMA", "wma", Glyph.Audio), T("audio.ogg", "OGG", "ogg", Glyph.Music, ff: true) };
                case FileKind.Pdf:
                    return new List<Target> { Ai,
                        T("pdf.png", "PNG", "png", Glyph.Photo), T("pdf.jpg", "JPEG", "jpg", Glyph.Camera),
                        T("pdf.txt", "TXT", "txt", Glyph.Text), T("pdf.docx", "DOCX", "docx", Glyph.Document),
                        T("pdf.html", "HTML", "html", Glyph.Code), T("pdf.rtf", "RTF", "rtf", Glyph.Font) };
                case FileKind.RichDocument:
                    return new List<Target> { Ai,
                        T("doc.pdf", "PDF", "pdf", Glyph.Document), T("doc.docx", "DOCX", "docx", Glyph.Document),
                        T("doc.rtf", "RTF", "rtf", Glyph.Font), T("doc.html", "HTML", "html", Glyph.Code),
                        T("doc.txt", "TXT", "txt", Glyph.Text) };
                case FileKind.Office:
                    { var a = Ai; a.NeedsMarkItDown = true; return new List<Target> { a }; }
                case FileKind.Markdown:
                    return new List<Target> { Ai,
                        T("md.html", "HTML", "html", Glyph.Code), T("md.pdf", "PDF", "pdf", Glyph.Document),
                        T("md.docx", "DOCX", "docx", Glyph.Document), T("md.rtf", "RTF", "rtf", Glyph.Font),
                        T("md.txt", "TXT", "txt", Glyph.Text) };
                case FileKind.PlainText:
                    return new List<Target> { Ai,
                        T("text.pdf", "PDF", "pdf", Glyph.Document), T("text.docx", "DOCX", "docx", Glyph.Document),
                        T("text.rtf", "RTF", "rtf", Glyph.Font), T("text.html", "HTML", "html", Glyph.Code) };
                case FileKind.Json:
                    return new List<Target> { Ai, T("json.csv", "CSV", "csv", Glyph.Table) };
                case FileKind.Csv:
                    return new List<Target> { Ai, T("csv.json", "JSON", "json", Glyph.Braces), T("csv.html", "HTML", "html", Glyph.Table) };
                case FileKind.Archive:
                    return new List<Target> { T("archive.extract", tr("Estrai"), "", Glyph.Folder) };
                default:
                    return new List<Target>();
            }
        }

        static readonly Dictionary<string, string> Equivalent = new Dictionary<string, string>
        {
            ["jpeg"] = "jpg", ["jpe"] = "jpg", ["jfif"] = "jpg", ["tif"] = "tiff", ["htm"] = "html", ["heif"] = "heic", ["markdown"] = "md", ["m4v"] = "mp4"
        };

        static string Normalized(string ext) => Equivalent.TryGetValue(ext, out var n) ? n : ext;

        static List<Target> TargetsFor(string path)
        {
            var kind = FileInspector.Kind(path);
            string src = Normalized(FileInspector.Ext(path));
            var list = Options(kind).Where(t => !(t.Suffix.Length == 0 && Normalized(t.Ext) == src)).ToList();
            if ((kind == FileKind.Video || kind == FileKind.Audio) && !FileInspector.IsNativeMedia(path))
                list = list.Select(t => { var c = t.Clone(); c.NeedsFFmpeg = true; return c; }).ToList();
            return list;
        }

        /// Intersection of what every selected file supports, plus ZIP.
        public static List<Target> TargetsFor(IList<string> paths)
        {
            var common = paths.Count > 0 ? TargetsFor(paths[0]) : new List<Target>();
            foreach (var p in paths.Skip(1))
            {
                var ids = new HashSet<string>(TargetsFor(p).Select(t => t.Id));
                common = common.Where(t => ids.Contains(t.Id)).ToList();
            }
            common = common.Where(t => (!t.NeedsFFmpeg || FFmpeg.Path != null) && (!t.NeedsMarkItDown || MarkItDown.IsAvailable)).ToList();
            common.Add(Zip);
            return common;
        }
    }

    // MARK: - Output paths

    public static class OutputPath
    {
        public static string Directory(string src)
        {
            if (ClipboardSource.IsTemporary(src)) return AppPaths.Downloads;
            string dir = System.IO.Path.GetDirectoryName(src.TrimEnd('\\'));
            try
            {
                string probe = System.IO.Path.Combine(dir, ".nebula-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch { return AppPaths.Downloads; }
        }

        public static string Unique(string dir, string baseName, string ext)
        {
            string Make(string n) => System.IO.Path.Combine(dir, string.IsNullOrEmpty(ext) ? n : n + "." + ext);
            string path = Make(baseName);
            int i = 2;
            while (File.Exists(path) || System.IO.Directory.Exists(path)) path = Make(baseName + " " + i++);
            return path;
        }

        public static string Make(string src, string ext, string suffix = "")
            => Unique(Directory(src), System.IO.Path.GetFileNameWithoutExtension(src.TrimEnd('\\')) + suffix, ext);

        public static string Folder(string src, string suffix = "")
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(src);
            if (name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            string path = Unique(Directory(src), name + suffix, "");
            System.IO.Directory.CreateDirectory(path);
            return path;
        }
    }
}
