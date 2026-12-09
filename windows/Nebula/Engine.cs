using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static Nebula.Loc;

namespace Nebula
{
    /// Dispatches a conversion to the right converter and reports overall progress.
    public static class ConversionEngine
    {
        public static async Task<List<string>> Run(Target target, IList<string> files, ProgressHandler progress)
        {
            var outputs = new List<string>();
            if (target.Id == "any.mini")
            {
                for (int i = 0; i < files.Count; i++)
                {
                    int k = i;
                    outputs.Add(await Miniaturizer.Run(files[i], p => progress((k + p) / files.Count)));
                }
                return outputs;
            }
            if (target.Combines)
            {
                progress(0.3);
                outputs.Add(await Task.Run(() => Archiver.Zip(files)));
                progress(1);
                return outputs;
            }
            for (int i = 0; i < files.Count; i++)
            {
                int k = i;
                outputs.Add(await Convert(files[i], target, p => progress((k + Math.Clamp(p, 0, 1)) / files.Count)));
                progress((double)(i + 1) / files.Count);
            }
            return outputs;
        }

        public static async Task<string> Convert(string src, Target t, ProgressHandler progress)
        {
            var kind = FileInspector.Kind(src);
            if (t.Tag == "ai") return await MarkItDown.Convert(src, progress);
            if (t.NeedsFFmpeg) return await FFmpeg.Convert(src, t, progress);
            switch (kind)
            {
                case FileKind.Image:
                    return await Task.Run(() => ImageConverter.Convert(src, t));
                case FileKind.Video:
                case FileKind.Audio:
                    try { return await MediaConverter.Convert(src, t, kind, progress); }
                    catch when (FFmpeg.Path != null) { return await FFmpeg.Convert(src, t, progress); }
                case FileKind.Pdf:
                    if (t.Ext == "png" || t.Ext == "jpg") return await PdfConverter.RenderPages(src, t, progress);
                    return await DocumentConverter.Convert(src, kind, t);
                case FileKind.RichDocument:
                case FileKind.Markdown:
                case FileKind.PlainText:
                    return await DocumentConverter.Convert(src, kind, t);
                case FileKind.Json:
                case FileKind.Csv:
                    return await Task.Run(() => DataConverter.Convert(src, kind, t));
                case FileKind.Archive:
                    return await Archiver.Extract(src);
                default:
                    throw new NebulaException("Conversione non supportata per questo file");
            }
        }
    }

    public static class ProcessRunner
    {
        public static async Task<string> Run(string exe, IEnumerable<string> args, Action<string> onStdout = null, string workingDir = null)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (workingDir != null) psi.WorkingDirectory = workingDir;
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = new Process { StartInfo = psi };
            var err = new StringBuilder();
            var output = new StringBuilder();
            p.OutputDataReceived += (s, e) => { if (e.Data != null) { output.AppendLine(e.Data); onStdout?.Invoke(e.Data); } };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) err.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0)
            {
                string msg = err.ToString().Trim();
                if (msg.Length > 280) msg = msg.Substring(msg.Length - 280);
                throw new NebulaException(string.IsNullOrEmpty(msg) ? "Elaborazione del file non riuscita" : msg);
            }
            return output.ToString();
        }
    }

    public static class Archiver
    {
        public static string Zip(IList<string> files)
        {
            string first = files[0].TrimEnd('\\');
            string dir = OutputPath.Directory(first);
            string output = files.Count == 1
                ? OutputPath.Unique(dir, Path.GetFileName(first), "zip")
                : OutputPath.Unique(dir, tr("Archivio"), "zip");
            using var zip = ZipFile.Open(output, ZipArchiveMode.Create);
            foreach (var raw in files)
            {
                string f = raw.TrimEnd('\\');
                if (Directory.Exists(f))
                {
                    string root = Path.GetDirectoryName(f);
                    foreach (var file in Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileName(file);
                        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) continue;
                        zip.CreateEntryFromFile(file, Path.GetRelativePath(root, file).Replace('\\', '/'), CompressionLevel.Optimal);
                    }
                }
                else
                {
                    zip.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);
                }
            }
            return output;
        }

        public static async Task<string> Extract(string src)
        {
            string dest = OutputPath.Folder(src);
            try
            {
                if (FileInspector.Ext(src) == "zip")
                    await Task.Run(() => ZipFile.ExtractToDirectory(src, dest));
                else
                    await ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "tar.exe"), new[] { "-xf", src, "-C", dest });
                return dest;
            }
            catch
            {
                try { Directory.Delete(dest, true); } catch { }
                throw;
            }
        }
    }

    // MARK: - FFmpeg (optional)

    public static class FFmpeg
    {
        private static string cached;
        private static bool looked;

        public static string Path
        {
            get
            {
                if (looked) return cached;
                looked = true;
                var candidates = new List<string>();
                foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                    if (!string.IsNullOrWhiteSpace(dir)) candidates.Add(System.IO.Path.Combine(dir.Trim(), "ffmpeg.exe"));
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                candidates.Add(System.IO.Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
                candidates.Add(@"C:\ffmpeg\bin\ffmpeg.exe");
                candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "shims", "ffmpeg.exe"));
                cached = candidates.FirstOrDefault(File.Exists);
                return cached;
            }
        }

        static string[] Args(Target t) => t.Tag switch
        {
            "mp4" => new[] { "-c:v", "libx264", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart" },
            "hevc" => new[] { "-c:v", "libx265", "-crf", "26", "-tag:v", "hvc1", "-c:a", "aac" },
            "wmv" => new[] { "-c:v", "wmv2", "-b:v", "4M", "-c:a", "wmav2" },
            "webm" => new[] { "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", "32", "-c:a", "libopus" },
            "mkv" => new[] { "-c", "copy" },
            "gif" => new[] { "-t", "15", "-vf", "fps=12,scale=520:-1:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse", "-loop", "0" },
            "png" => new[] { "-frames:v", "1" },
            "m4a" => new[] { "-vn", "-c:a", "aac", "-b:a", "256k" },
            "mp3" => new[] { "-vn", "-c:a", "libmp3lame", "-q:a", "2" },
            "wav" => new[] { "-vn", "-c:a", "pcm_s16le" },
            "wma" => new[] { "-vn", "-c:a", "wmav2", "-b:a", "192k" },
            "flac" => new[] { "-vn", "-c:a", "flac" },
            "ogg" => new[] { "-vn", "-c:a", "libopus", "-b:a", "160k" },
            "mini" => new[] { "-c:v", "libx265", "-crf", "28", "-vf", "scale='min(1920,iw)':-2", "-tag:v", "hvc1", "-c:a", "aac", "-b:a", "128k" },
            "miniaudio" => new[] { "-vn", "-c:a", "aac", "-b:a", "128k" },
            _ => Array.Empty<string>()
        };

        public static async Task<string> Convert(string src, Target t, ProgressHandler progress)
        {
            if (Path == null) throw new NebulaException("Serve FFmpeg per questo formato: winget install ffmpeg");
            string output = OutputPath.Make(src, t.Ext, t.Suffix);
            double duration = await MediaConverter.Duration(src);
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", src };
            args.AddRange(Args(t));
            args.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
            try
            {
                await ProcessRunner.Run(Path, args, line =>
                {
                    if (duration > 0 && line.StartsWith("out_time_us=") && double.TryParse(line.Substring(12), out var us))
                        progress(Math.Min(us / 1_000_000 / duration, 0.99));
                });
            }
            catch
            {
                try { File.Delete(output); } catch { }
                throw;
            }
            return output;
        }

        /// Copies streams without metadata (used by the metadata cleaner).
        public static async Task StripMetadata(string src, string output)
        {
            await ProcessRunner.Run(Path, new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", src,
                "-map", "0", "-map_metadata", "-1", "-map_chapters", "-1", "-c", "copy", output });
        }
    }

    // MARK: - MarkItDown ("AI.md")

    public static class MarkItDown
    {
        public static string Executable
        {
            get
            {
                string bundled = Path.Combine(AppPaths.AppDir, "markitdown", "markitdown.exe");
                if (File.Exists(bundled)) return bundled;
                foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string p = Path.Combine(dir.Trim(), "markitdown.exe");
                    if (File.Exists(p)) return p;
                }
                return null;
            }
        }

        public static bool IsAvailable => Executable != null;

        public static async Task<string> Convert(string src, ProgressHandler progress)
        {
            string output = OutputPath.Make(src, "md", tr(" (AI)"));
            var kind = FileInspector.Kind(src);
            var exe = Executable;
            if (exe != null)
            {
                progress(0.15);
                try
                {
                    await ProcessRunner.Run(exe, new[] { src, "-o", output });
                    if (File.Exists(output)) return output;
                }
                catch
                {
                    try { File.Delete(output); } catch { }
                    if (kind == FileKind.Office) throw;
                }
            }
            string md = await NativeMarkdown.Convert(src, kind);
            await File.WriteAllTextAsync(output, md, new UTF8Encoding(false));
            return output;
        }
    }

    public static class NativeMarkdown
    {
        public static async Task<string> Convert(string src, FileKind kind)
        {
            switch (kind)
            {
                case FileKind.Markdown:
                    return DocumentConverter.ReadText(src);
                case FileKind.PlainText:
                    {
                        string text = DocumentConverter.ReadText(src);
                        string ext = FileInspector.Ext(src);
                        return ext == "txt" || ext == "log" ? text : "```" + ext + "\n" + text + "\n```\n";
                    }
                case FileKind.Json:
                    return "```json\n" + DocumentConverter.ReadText(src) + "\n```\n";
                case FileKind.Csv:
                    {
                        var rows = DataConverter.ParseCsv(DocumentConverter.ReadText(src));
                        if (rows.Count == 0) return "";
                        var header = rows[0];
                        string Row(List<string> cells) => "| " + string.Join(" | ", header.Select((_, i) => i < cells.Count ? cells[i].Replace("|", "\\|") : "")) + " |";
                        var lines = new List<string> { Row(header), "| " + string.Join(" | ", header.Select(_ => "---")) + " |" };
                        lines.AddRange(rows.Skip(1).Select(Row));
                        return string.Join("\n", lines) + "\n";
                    }
                case FileKind.Pdf:
                case FileKind.RichDocument:
                    return DocWriter.Markdown(await DocReader.Read(src, kind));
                default:
                    throw new NebulaException("Per questo formato serve MarkItDown");
            }
        }
    }
}
