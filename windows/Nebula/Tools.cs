using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ImageMagick;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PdfSharp.Pdf.AcroForms;
using PdfSharp.Pdf.IO;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Media.MediaProperties;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using static Nebula.Loc;
using SharpPdf = PdfSharp.Pdf;

namespace Nebula
{
    /// Pulsar (edit) and Buco nero (expire / clean) actions.
    public enum Tool
    {
        Mini, PdfMerge, PdfBlank, PdfLock,
        GroupType, GroupDate, RenameSequence, RenameDate, RenameCustom,
        Trim, Mute,
        Cutout, Ocr, Redact,
        Expire1, Expire7, Expire30, Unexpire, Clean
    }

    public static class ToolInfo
    {
        public static string Label(Tool t) => t switch
        {
            Tool.Mini => tr("Mini"), Tool.PdfMerge => tr("Unisci"), Tool.PdfBlank => tr("Svuota"), Tool.PdfLock => tr("Password"),
            Tool.GroupType => tr("Per tipo"), Tool.GroupDate => tr("Per mese"), Tool.RenameSequence => tr("Numera"),
            Tool.RenameDate => tr("Per data"), Tool.RenameCustom => tr("Rinomina…"), Tool.Trim => tr("Taglia"), Tool.Mute => tr("Muto"),
            Tool.Cutout => tr("Scontorna"), Tool.Ocr => tr("Testo"), Tool.Redact => tr("Oscura"),
            Tool.Expire1 => tr("1 giorno"), Tool.Expire7 => tr("7 giorni"), Tool.Expire30 => tr("30 giorni"),
            Tool.Unexpire => tr("Annulla scad."), Tool.Clean => tr("Pulisci"), _ => t.ToString()
        };

        public static string Glyph(Tool t) => t switch
        {
            Tool.Mini => Nebula.Glyph.Mini, Tool.PdfMerge => Nebula.Glyph.Copy, Tool.PdfBlank => Nebula.Glyph.Clear, Tool.PdfLock => Nebula.Glyph.Lock,
            Tool.GroupType => Nebula.Glyph.Grid, Tool.GroupDate => Nebula.Glyph.Calendar, Tool.RenameSequence => Nebula.Glyph.List,
            Tool.RenameDate => Nebula.Glyph.Recent, Tool.RenameCustom => Nebula.Glyph.Rename, Tool.Trim => Nebula.Glyph.Cut, Tool.Mute => Nebula.Glyph.Mute,
            Tool.Cutout => Nebula.Glyph.Person, Tool.Ocr => Nebula.Glyph.Font, Tool.Redact => Nebula.Glyph.Hide,
            Tool.Expire1 or Tool.Expire7 or Tool.Expire30 => Nebula.Glyph.Hourglass, Tool.Unexpire => Nebula.Glyph.Restore,
            Tool.Clean => Nebula.Glyph.Filter, _ => Nebula.Glyph.Document
        };

        public static bool NeedsPanel(Tool t) => t == Tool.PdfLock || t == Tool.RenameCustom || t == Tool.Trim;

        public static List<Tool> Pulsar(IList<string> paths)
        {
            var kinds = paths.Select(FileInspector.Kind).Distinct().ToList();
            bool single = paths.Count == 1;
            bool Only(FileKind k) => kinds.Count == 1 && kinds[0] == k;
            var tools = new List<Tool>();
            if (Only(FileKind.Pdf)) { if (single) { tools.Add(Tool.PdfBlank); tools.Add(Tool.PdfLock); } else tools.Add(Tool.PdfMerge); tools.Add(Tool.Mini); }
            else if (Only(FileKind.Folder)) tools.AddRange(new[] { Tool.GroupType, Tool.GroupDate, Tool.RenameSequence, Tool.RenameDate, Tool.RenameCustom });
            else if (Only(FileKind.Video) && paths.All(FileInspector.IsNativeMedia)) { if (single) tools.Add(Tool.Trim); tools.Add(Tool.Mute); tools.Add(Tool.Mini); }
            else if (Only(FileKind.Audio) && paths.All(FileInspector.IsNativeMedia)) { if (single) tools.Add(Tool.Trim); tools.Add(Tool.Mini); }
            else if (Only(FileKind.Image)) tools.AddRange(new[] { Tool.Cutout, Tool.Ocr, Tool.Redact, Tool.Mini });
            else tools.Add(Tool.Mini);
            return tools;
        }

        public static List<Tool> BlackHole(IList<string> paths)
        {
            var tools = new List<Tool> { Tool.Expire1, Tool.Expire7, Tool.Expire30, Tool.Clean };
            if (paths.Any(ExpiryStore.HasExpiry)) tools.Add(Tool.Unexpire);
            return tools;
        }
    }

    public sealed class ToolResult
    {
        public List<string> Outputs = new List<string>();
        public UndoAction Undo;
        public string Message;
    }

    public static class Tools
    {
        public static async Task<ToolResult> Run(Tool tool, IList<string> files, ProgressHandler progress)
        {
            switch (tool)
            {
                case Tool.Mini:
                    {
                        var outs = new List<string>();
                        for (int i = 0; i < files.Count; i++) { int k = i; outs.Add(await Miniaturizer.Run(files[i], p => progress((k + p) / files.Count))); }
                        return new ToolResult { Outputs = outs, Undo = new CreatedFiles(outs), Message = tr("Ridotto") };
                    }
                case Tool.PdfMerge:
                    { var o = await Task.Run(() => MergePdfs(files)); return new ToolResult { Outputs = { o }, Undo = new CreatedFiles(new[] { o }), Message = tr("Uniti") }; }
                case Tool.PdfBlank:
                    { var o = await Task.Run(() => BlankPdf(files[0])); return new ToolResult { Outputs = { o }, Undo = new CreatedFiles(new[] { o }), Message = tr("Svuotato") }; }
                case Tool.GroupType:
                case Tool.GroupDate:
                    {
                        var (moves, created) = await Task.Run(() => Group(files, tool == Tool.GroupDate));
                        return new ToolResult { Undo = new MovedFiles(moves, created), Message = tr("%d spostati", moves.Count) };
                    }
                case Tool.RenameSequence:
                case Tool.RenameDate:
                    {
                        var moves = await Task.Run(() => Rename(files, null, 1, tool == Tool.RenameDate));
                        return new ToolResult { Undo = new MovedFiles(moves, new List<string>()), Message = tr("%d rinominati", moves.Count) };
                    }
                case Tool.Mute:
                    {
                        var outs = new List<string>();
                        foreach (var f in files) outs.Add(await Mute(f, progress));
                        return new ToolResult { Outputs = outs, Undo = new CreatedFiles(outs), Message = tr("Muto") };
                    }
                case Tool.Cutout:
                    {
                        var outs = new List<string>();
                        foreach (var f in files) outs.Add(await Task.Run(() => Cutout(f)));
                        return new ToolResult { Outputs = outs, Undo = new CreatedFiles(outs), Message = tr("Scontornato") };
                    }
                case Tool.Redact:
                    {
                        var outs = new List<string>();
                        foreach (var f in files) outs.Add(await Redact(f));
                        return new ToolResult { Outputs = outs, Undo = new CreatedFiles(outs), Message = tr("Oscurato") };
                    }
                case Tool.Ocr:
                    {
                        var parts = new List<string>();
                        foreach (var f in files) parts.Add(await RecognizeText(f));
                        string text = string.Join("\n\n", parts).Trim();
                        if (text.Length == 0) throw new NebulaException("Nessun testo trovato nell'immagine");
                        var before = await UI.Run(() => Task.FromResult(PasteboardSnapshot.Capture()));
                        await UI.Run(() => { ClipboardUtil.SetText(text); return Task.CompletedTask; });
                        return new ToolResult { Undo = new RestoreClipboard(before), Message = tr("Testo copiato") };
                    }
                case Tool.Expire1:
                case Tool.Expire7:
                case Tool.Expire30:
                    {
                        int days = tool == Tool.Expire1 ? 1 : tool == Tool.Expire7 ? 7 : 30;
                        ExpiryStore.Set(files, days);
                        return new ToolResult { Undo = new ExpirySet(files.ToList()), Message = tr("Scade tra %d g", days) };
                    }
                case Tool.Unexpire:
                    ExpiryStore.Remove(files);
                    return new ToolResult { Message = tr("Scadenza tolta") };
                case Tool.Clean:
                    {
                        var pairs = await MetadataCleaner.Clean(files, progress);
                        return new ToolResult { Undo = new ReplacedFiles(pairs), Message = tr("Pulito") };
                    }
                default:
                    throw new NebulaException("Conversione non supportata per questo file");
            }
        }

        // MARK: PDF

        public static string MergePdfs(IList<string> files)
        {
            var sorted = files.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();
            var merged = new SharpPdf.PdfDocument();
            foreach (var f in sorted)
            {
                using var input = PdfReader.Open(f, PdfDocumentOpenMode.Import);
                foreach (SharpPdf.PdfPage page in input.Pages) merged.AddPage(page);
            }
            string output = OutputPath.Unique(OutputPath.Directory(sorted[0]), tr("Unito"), "pdf");
            merged.Save(output);
            return output;
        }

        /// Clears what was typed into a fillable PDF form.
        public static string BlankPdf(string file)
        {
            var doc = PdfReader.Open(file, PdfDocumentOpenMode.Modify);
            var form = doc.AcroForm;
            int count = 0;
            void Clear(PdfAcroField.PdfAcroFieldCollection fields)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    var field = fields[i];
                    if (field.HasKids) { Clear(field.Fields); continue; }
                    count++;
                    if (field is PdfTextField text) text.Text = "";
                    else if (field is PdfCheckBoxField box) box.Checked = false;
                    else field.Elements.Remove("/V");
                }
            }
            if (form != null) Clear(form.Fields);
            if (count == 0) throw new NebulaException("Questo PDF non ha campi compilabili da svuotare");
            form.Elements.SetBoolean("/NeedAppearances", true);
            string output = OutputPath.Make(file, "pdf", tr(" (vuoto)"));
            doc.Save(output);
            return output;
        }

        public static string LockPdf(string file, string password)
        {
            var doc = PdfReader.Open(file, PdfDocumentOpenMode.Modify);
            doc.SecuritySettings.UserPassword = password;
            doc.SecuritySettings.OwnerPassword = password;
            string output = OutputPath.Make(file, "pdf", tr(" (protetto)"));
            doc.Save(output);
            return output;
        }

        public static string CompressPdf(string file)
        {
            var doc = PdfReader.Open(file, PdfDocumentOpenMode.Modify);
            doc.Options.CompressContentStreams = true;
            doc.Options.NoCompression = false;
            doc.Options.FlateEncodeMode = SharpPdf.PdfFlateEncodeMode.BestCompression;
            string output = OutputPath.Make(file, "pdf", tr(" (mini)"));
            doc.Save(output);
            return output;
        }

        // MARK: Folders

        static List<string> Contents(string folder) => Directory.EnumerateFiles(folder)
            .Where(f => (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0).ToList();

        static string GroupName(string file) => FileInspector.Kind(file) switch
        {
            FileKind.Image => tr("Immagini"), FileKind.Video => tr("Video"), FileKind.Audio => tr("Audio"), FileKind.Pdf => "PDF",
            FileKind.RichDocument or FileKind.Office => tr("Documenti"), FileKind.Markdown or FileKind.PlainText => tr("Testi"),
            FileKind.Json or FileKind.Csv => tr("Dati"), FileKind.Archive => tr("Archivi"), _ => tr("Altro")
        };

        static DateTime Created(string f) => File.GetCreationTime(f);

        /// Moves the files inside each folder into sub-folders (by type or by month).
        public static (List<(string from, string to)>, List<string>) Group(IList<string> folders, bool byDate)
        {
            var moves = new List<(string, string)>();
            var created = new List<string>();
            foreach (var folder in folders)
            {
                foreach (var file in Contents(folder))
                {
                    string name = byDate
                        ? CultureInfo.CurrentCulture.TextInfo.ToTitleCase(Created(file).ToString("yyyy-MM MMMM", CultureInfo.CurrentCulture))
                        : GroupName(file);
                    string sub = Path.Combine(folder, name);
                    if (!Directory.Exists(sub)) { Directory.CreateDirectory(sub); created.Add(sub); }
                    string target = OutputPath.Unique(sub, Path.GetFileNameWithoutExtension(file), FileInspector.Ext(file));
                    File.Move(file, target);
                    moves.Add((file, target));
                }
            }
            if (moves.Count == 0) throw new NebulaException("La cartella non contiene file da raggruppare");
            return (moves, created);
        }

        /// "Name 001.ext" (folder name by default) or "2026-12-09 001.ext".
        public static List<(string from, string to)> Rename(IList<string> folders, string baseName, int start, bool byDate)
        {
            var moves = new List<(string, string)>();
            foreach (var folder in folders)
            {
                var files = Contents(folder);
                files = byDate ? files.OrderBy(Created).ToList()
                               : files.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();
                int digits = Math.Max(3, (files.Count + start).ToString().Length);
                var counters = new Dictionary<string, int>();
                var plan = new List<(string from, string to)>();
                foreach (var file in files)
                {
                    string prefix = byDate ? Created(file).ToString("yyyy-MM-dd") : (baseName ?? Path.GetFileName(folder));
                    int n = counters.TryGetValue(prefix, out var c) ? c : start;
                    counters[prefix] = n + 1;
                    string ext = Path.GetExtension(file);
                    string target = Path.Combine(folder, prefix + " " + n.ToString("D" + digits) + ext);
                    if (!string.Equals(target, file, StringComparison.OrdinalIgnoreCase)) plan.Add((file, target));
                }
                // Two phases so names can swap without collisions.
                var temps = new List<(string from, string temp, string to)>();
                foreach (var step in plan)
                {
                    string temp = Path.Combine(folder, ".nebula-" + Guid.NewGuid().ToString("N"));
                    File.Move(step.from, temp);
                    temps.Add((step.from, temp, step.to));
                }
                foreach (var step in temps)
                {
                    string final = File.Exists(step.to)
                        ? OutputPath.Unique(folder, Path.GetFileNameWithoutExtension(step.to), FileInspector.Ext(step.to))
                        : step.to;
                    File.Move(step.temp, final);
                    moves.Add((step.from, final));
                }
            }
            if (moves.Count == 0) throw new NebulaException("Niente da rinominare");
            return moves;
        }

        // MARK: Video & audio

        static MediaEncodingProfile ProfileFor(string file, out string ext)
        {
            ext = FileInspector.Ext(file);
            if (FileInspector.Kind(file) == FileKind.Audio)
            {
                switch (ext)
                {
                    case "mp3": return MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High);
                    case "wav": return MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
                    case "wma": return MediaEncodingProfile.CreateWma(AudioEncodingQuality.High);
                    case "flac": return MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High);
                    default: ext = "m4a"; return MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High);
                }
            }
            if (ext == "wmv") return MediaEncodingProfile.CreateWmv(VideoEncodingQuality.Auto);
            ext = "mp4";
            return MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        }

        public static async Task<string> Trim(string file, double start, double end, ProgressHandler progress)
        {
            var profile = ProfileFor(file, out var ext);
            double duration = await MediaConverter.Duration(file);
            string output = OutputPath.Make(file, ext, tr(" (taglio)"));
            await MediaConverter.Transcode(file, output, profile, progress, start, Math.Max(0, duration - end));
            return output;
        }

        public static async Task<string> Mute(string file, ProgressHandler progress)
        {
            var profile = ProfileFor(file, out var ext);
            string output = OutputPath.Make(file, ext, tr(" (muto)"));
            await MediaConverter.Transcode(file, output, profile, progress, dropAudio: true);
            return output;
        }

        // MARK: Images

        /// Subject cut-out → transparent PNG (U²-Net, run locally with ONNX Runtime).
        public static string Cutout(string file)
        {
            string model = Path.Combine(AppPaths.AppDir, "models", "u2netp.onnx");
            if (!File.Exists(model)) throw new NebulaException("Modello per lo scontorno mancante");
            const int S = 320;
            using var image = new MagickImage(file);
            image.AutoOrient();
            using var small = (MagickImage)image.Clone();
            small.Alpha(AlphaOption.Off);
            small.Resize(new MagickGeometry(S, S) { IgnoreAspectRatio = true });
            byte[] rgb = small.GetPixels().ToByteArray(PixelMapping.RGB);

            var tensor = new DenseTensor<float>(new[] { 1, 3, S, S });
            float[] mean = { 0.485f, 0.456f, 0.406f }, std = { 0.229f, 0.224f, 0.225f };
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                    for (int c = 0; c < 3; c++)
                        tensor[0, c, y, x] = (rgb[(y * S + x) * 3 + c] / 255f - mean[c]) / std[c];

            using var session = new InferenceSession(model);
            string input = session.InputMetadata.Keys.First();
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(input, tensor) });
            var output = results.First().AsTensor<float>();
            float min = float.MaxValue, max = float.MinValue;
            for (int y = 0; y < S; y++) for (int x = 0; x < S; x++) { float v = output[0, 0, y, x]; min = Math.Min(min, v); max = Math.Max(max, v); }
            if (max - min < 1e-4) throw new NebulaException("Nessun soggetto riconosciuto");

            var maskBytes = new byte[S * S * 3];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    byte v = (byte)Math.Clamp((output[0, 0, y, x] - min) / (max - min) * 255, 0, 255);
                    int i = (y * S + x) * 3;
                    maskBytes[i] = maskBytes[i + 1] = maskBytes[i + 2] = v;
                }
            using var mask = new MagickImage();
            mask.ReadPixels(maskBytes, new PixelReadSettings(S, S, StorageType.Char, PixelMapping.RGB));
            mask.Resize(new MagickGeometry(image.Width, image.Height) { IgnoreAspectRatio = true });
            image.Alpha(AlphaOption.Set);
            image.Composite(mask, CompositeOperator.CopyAlpha);
            string path = OutputPath.Make(file, "png", tr(" (scontornata)"));
            image.Write(path, MagickFormat.Png);
            return path;
        }

        static async Task<(SoftwareBitmap bitmap, double scale)> LoadBitmap(string file, uint maxSide)
        {
            using var image = new MagickImage(file);
            image.AutoOrient();
            double scale = 1;
            uint side = Math.Max(image.Width, image.Height);
            if (side > maxSide)
            {
                scale = (double)maxSide / side;
                image.Resize(new MagickGeometry(maxSide, maxSide));
            }
            byte[] png = image.ToByteArray(MagickFormat.Png);
            var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            ras.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ras);
            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            return (bitmap, scale);
        }

        static OcrEngine Engine() => OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));

        public static async Task<string> RecognizeText(string file)
        {
            var engine = Engine() ?? throw new NebulaException("Riconoscimento del testo non disponibile");
            var (bitmap, _) = await LoadBitmap(file, OcrEngine.MaxImageDimension);
            var result = await engine.RecognizeAsync(bitmap);
            return string.Join("\n", result.Lines.Select(l => l.Text));
        }

        /// Blurs and pixelates faces and plate-like text.
        public static async Task<string> Redact(string file)
        {
            var regions = new List<(double x, double y, double w, double h)>();
            var (bitmap, scale) = await LoadBitmap(file, Math.Min(OcrEngine.MaxImageDimension, 2600u));
            if (FaceDetector.IsSupported)
            {
                var detector = await FaceDetector.CreateAsync();
                var gray = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Gray8);
                foreach (var face in await detector.DetectFacesAsync(gray))
                {
                    var b = face.FaceBox;
                    regions.Add((b.X - b.Width * 0.15, b.Y - b.Height * 0.2, b.Width * 1.3, b.Height * 1.4));
                }
            }
            var engine = Engine();
            if (engine != null)
            {
                var result = await engine.RecognizeAsync(bitmap);
                foreach (var line in result.Lines)
                {
                    if (!LooksLikePlate(line.Text) || line.Words.Count == 0) continue;
                    double x0 = line.Words.Min(w => w.BoundingRect.X), y0 = line.Words.Min(w => w.BoundingRect.Y);
                    double x1 = line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width), y1 = line.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height);
                    double padX = (x1 - x0) * 0.1, padY = (y1 - y0) * 0.35;
                    regions.Add((x0 - padX, y0 - padY, x1 - x0 + 2 * padX, y1 - y0 + 2 * padY));
                }
            }
            if (regions.Count == 0) throw new NebulaException("Nessun volto o targa trovati");

            return await Task.Run(() =>
            {
                using var image = new MagickImage(file);
                image.AutoOrient();
                foreach (var r in regions)
                {
                    int x = (int)Math.Max(0, r.x / scale), y = (int)Math.Max(0, r.y / scale);
                    int w = (int)Math.Min(image.Width - x, r.w / scale), h = (int)Math.Min(image.Height - y, r.h / scale);
                    if (w < 3 || h < 3) continue;
                    using var region = (MagickImage)image.Clone(new MagickGeometry(x, y, (uint)w, (uint)h));
                    int cell = Math.Max(8, Math.Max(w, h) / 10);
                    region.FilterType = FilterType.Point;
                    region.Resize(new MagickGeometry((uint)Math.Max(1, w / cell), (uint)Math.Max(1, h / cell)) { IgnoreAspectRatio = true });
                    region.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
                    region.Blur(0, Math.Max(2, Math.Max(w, h) / 40.0));
                    image.Composite(region, x, y, CompositeOperator.Over);
                }
                string ext = FileInspector.Ext(file);
                if (ext == "jpeg") ext = "jpg";
                if (!new[] { "jpg", "png", "heic", "tiff", "webp" }.Contains(ext)) ext = "jpg";
                string output = OutputPath.Make(file, ext, tr(" (oscurata)"));
                image.Quality = 92;
                image.Write(output, ImageConverter.Format(ext));
                return output;
            });
        }

        static bool LooksLikePlate(string text)
        {
            var compact = new string(text.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '·').ToArray());
            if (compact.Length < 5 || compact.Length > 9 || !compact.All(char.IsLetterOrDigit)) return false;
            return compact.Any(char.IsLetter) && compact.Any(char.IsDigit);
        }
    }

    // MARK: - Expiry ("scade tra 1 / 7 / 30 giorni")

    public static class ExpiryStore
    {
        public sealed class Record
        {
            public string Path { get; set; }
            public DateTime Expires { get; set; }
        }

        static List<Record> records;
        static System.Windows.Threading.DispatcherTimer timer;
        static string FilePath => System.IO.Path.Combine(AppPaths.Roaming, "scadenze.json");

        static List<Record> Records
        {
            get
            {
                if (records != null) return records;
                try { records = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Record>>(File.ReadAllText(FilePath)) : new List<Record>(); }
                catch { records = new List<Record>(); }
                return records ??= new List<Record>();
            }
        }

        static void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Records)); } catch { }
        }

        static string Norm(string p) => System.IO.Path.GetFullPath(p).TrimEnd('\\');

        public static void Start()
        {
            Sweep();
            timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
            timer.Tick += (s, e) => Sweep();
            timer.Start();
        }

        public static bool HasExpiry(string path) => Records.Any(r => string.Equals(r.Path, Norm(path), StringComparison.OrdinalIgnoreCase));

        public static void Set(IList<string> paths, int days)
        {
            Remove(paths, false);
            var expires = DateTime.Now.AddDays(days);
            foreach (var p in paths) Records.Add(new Record { Path = Norm(p), Expires = expires });
            Save();
        }

        public static void Remove(IList<string> paths, bool persist = true)
        {
            var set = new HashSet<string>(paths.Select(Norm), StringComparer.OrdinalIgnoreCase);
            Records.RemoveAll(r => set.Contains(r.Path));
            if (persist) Save();
        }

        /// Expired files → Recycle Bin.
        public static void Sweep()
        {
            var now = DateTime.Now;
            int removed = Records.RemoveAll(r =>
            {
                if (r.Expires > now) return false;
                RecycleBin.Send(r.Path);
                return true;
            });
            if (removed > 0) Save();
        }
    }

    public static class RecycleBin
    {
        public static void Send(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else if (File.Exists(path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch { }
        }
    }

    // MARK: - Metadata cleaner

    /// Removes GPS, camera/author info, document properties and the "downloaded from
    /// the internet" mark, in place. Originals are backed up so Ctrl+Z can restore them.
    public static class MetadataCleaner
    {
        public static async Task<List<(string original, string backup)>> Clean(IList<string> files, ProgressHandler progress)
        {
            string backupDir = Path.Combine(AppPaths.Local, "Backup", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backupDir);
            var pairs = new List<(string, string)>();
            for (int i = 0; i < files.Count; i++)
            {
                string file = files[i];
                if (Directory.Exists(file)) continue;
                string backup = Path.Combine(backupDir, i + "-" + Path.GetFileName(file));
                File.Copy(file, backup);
                pairs.Add((file, backup));
                await CleanOne(file);
                progress((double)(i + 1) / files.Count);
            }
            return pairs;
        }

        static string Temp(string file) => Path.Combine(Path.GetDirectoryName(file), ".nebula-" + Guid.NewGuid().ToString("N") + Path.GetExtension(file));

        static async Task CleanOne(string file)
        {
            var kind = FileInspector.Kind(file);
            string ext = FileInspector.Ext(file);
            switch (kind)
            {
                case FileKind.Image:
                    await Task.Run(() =>
                    {
                        using var image = new MagickImage(file);
                        uint quality = image.Quality;
                        image.AutoOrient();
                        image.Strip();
                        image.Quality = quality > 0 ? Math.Max(quality, 92u) : 92u;
                        string tmp = Temp(file);
                        image.Write(tmp, image.Format);
                        File.Move(tmp, file, true);
                    });
                    break;
                case FileKind.Pdf:
                    await Task.Run(() =>
                    {
                        var doc = PdfReader.Open(file, PdfDocumentOpenMode.Modify);
                        doc.Info.Elements.Clear();
                        doc.Internals.Catalog.Elements.Remove("/Metadata");
                        string tmp = Temp(file);
                        doc.Save(tmp);
                        File.Move(tmp, file, true);
                    });
                    break;
                case FileKind.Video:
                case FileKind.Audio:
                    if (FFmpeg.Path != null)
                    {
                        string tmp = Temp(file);
                        try { await FFmpeg.StripMetadata(file, tmp); File.Move(tmp, file, true); }
                        catch { try { File.Delete(tmp); } catch { } }
                    }
                    break;
                default:
                    if (ext == "docx" || ext == "xlsx" || ext == "pptx") await Task.Run(() => Office(file));
                    break;
            }
            Native.DeleteFile(file + ":Zone.Identifier");
        }

        /// Word / Excel / PowerPoint: blank author, company, dates, revision count, custom properties.
        static void Office(string file)
        {
            var replacements = new Dictionary<string, string>
            {
                ["docProps/core.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/>",
                ["docProps/app.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"/>",
                ["docProps/custom.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\"/>"
            };
            using var zip = ZipFile.Open(file, ZipArchiveMode.Update);
            foreach (var kv in replacements)
            {
                var entry = zip.GetEntry(kv.Key);
                if (entry == null) continue;
                entry.Delete();
                var fresh = zip.CreateEntry(kv.Key, CompressionLevel.Optimal);
                using var w = new StreamWriter(fresh.Open(), new UTF8Encoding(false));
                w.Write(kv.Value);
            }
        }
    }
}
