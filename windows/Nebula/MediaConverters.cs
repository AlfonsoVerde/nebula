using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ImageMagick;
using PdfSharp.Drawing;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;
using static Nebula.Loc;
using SharpPdf = PdfSharp.Pdf;
using WinPdf = Windows.Data.Pdf;

namespace Nebula
{
    // MARK: - Images (Magick.NET)

    public static class ImageConverter
    {
        public static MagickFormat Format(string ext) => ext switch
        {
            "png" => MagickFormat.Png,
            "jpg" => MagickFormat.Jpeg,
            "webp" => MagickFormat.WebP,
            "heic" => MagickFormat.Heic,
            "tiff" => MagickFormat.Tiff,
            "gif" => MagickFormat.Gif,
            "bmp" => MagickFormat.Bmp,
            "ico" => MagickFormat.Ico,
            "avif" => MagickFormat.Avif,
            _ => MagickFormat.Png
        };

        public static string Convert(string src, Target t)
        {
            string output = OutputPath.Make(src, t.Ext, t.Suffix);
            if (t.Ext == "pdf")
            {
                ImagesToPdf(new[] { src }, output);
                return output;
            }
            try
            {
                using var frames = new MagickImageCollection(src);
                bool animated = frames.Count > 1 && (t.Ext == "gif" || t.Ext == "webp");
                if (animated)
                {
                    frames.Coalesce();
                    frames.Write(output, Format(t.Ext));
                    return output;
                }
                using var image = (MagickImage)frames[0].Clone();
                Prepare(image, t.Ext);
                image.Quality = 90;
                image.Write(output, Format(t.Ext));
                return output;
            }
            catch (MagickException e)
            {
                try { File.Delete(output); } catch { }
                throw new NebulaException(tr("Formato %@ non scrivibile su questo PC", t.Label) + " (" + e.Message.Split('\n')[0] + ")");
            }
        }

        /// Bakes the orientation in, flattens transparency for formats without alpha, fits icons.
        public static void Prepare(MagickImage image, string ext)
        {
            image.AutoOrient();
            if (ext == "jpg" || ext == "bmp")
            {
                image.BackgroundColor = MagickColors.White;
                image.Alpha(AlphaOption.Remove);
            }
            if (ext == "ico" && (image.Width > 256 || image.Height > 256))
                image.Resize(new MagickGeometry(256, 256));
        }

        /// "Mini": same format when it compresses well, smaller pixel size, lower quality.
        public static string Miniaturize(string src)
        {
            string ext = FileInspector.Ext(src);
            if (ext == "jpeg" || ext == "jfif") ext = "jpg";
            if (ext == "heif") ext = "heic";
            if (!new[] { "jpg", "heic", "png", "gif", "webp" }.Contains(ext)) ext = "jpg";
            uint limit = ext == "gif" ? 480u : (ext == "png" ? 2048u : 2560u);
            string output = OutputPath.Make(src, ext, tr(" (mini)"));
            using var frames = new MagickImageCollection(src);
            if (frames.Count > 1 && (ext == "gif" || ext == "webp"))
            {
                frames.Coalesce();
                foreach (var f in frames) f.Resize(new MagickGeometry(limit, limit) { Greater = true });
                frames.Optimize();
                frames.Write(output, Format(ext));
                return output;
            }
            using var image = (MagickImage)frames[0].Clone();
            Prepare(image, ext);
            image.Resize(new MagickGeometry(limit, limit) { Greater = true });
            image.Strip();
            image.Quality = 62;
            image.Write(output, Format(ext));
            return output;
        }

        public static void ImagesToPdf(IEnumerable<string> sources, string output)
        {
            var doc = new SharpPdf.PdfDocument();
            var temps = new List<string>();
            try
            {
                foreach (var src in sources)
                {
                    using var frames = new MagickImageCollection(src);
                    foreach (var frame in frames)
                    {
                        using var image = (MagickImage)frame.Clone();
                        image.AutoOrient();
                        bool alpha = image.HasAlpha;
                        string tmp = Path.Combine(Path.GetTempPath(), "nebula-" + Guid.NewGuid().ToString("N") + (alpha ? ".png" : ".jpg"));
                        image.Quality = 92;
                        image.Write(tmp, alpha ? MagickFormat.Png : MagickFormat.Jpeg);
                        temps.Add(tmp);
                        using var x = XImage.FromFile(tmp);
                        var page = doc.AddPage();
                        page.Width = XUnit.FromPoint(x.PointWidth);
                        page.Height = XUnit.FromPoint(x.PointHeight);
                        using var g = XGraphics.FromPdfPage(page);
                        g.DrawImage(x, 0, 0, x.PointWidth, x.PointHeight);
                    }
                }
                doc.Save(output);
            }
            finally
            {
                foreach (var t in temps) { try { File.Delete(t); } catch { } }
            }
        }
    }

    // MARK: - Video & audio (Media Foundation through Windows.Media)

    public static class MediaConverter
    {
        public static async Task<double> Duration(string src)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(src);
                if (FileInspector.Kind(src) == FileKind.Audio)
                    return (await file.Properties.GetMusicPropertiesAsync()).Duration.TotalSeconds;
                return (await file.Properties.GetVideoPropertiesAsync()).Duration.TotalSeconds;
            }
            catch { return 0; }
        }

        public static async Task<string> Convert(string src, Target t, FileKind kind, ProgressHandler progress)
        {
            string output = OutputPath.Make(src, t.Ext, t.Suffix);
            switch (t.Tag)
            {
                case "gif": await MakeGif(src, output, progress); return output;
                case "png": await Poster(src, output); return output;
            }
            MediaEncodingProfile profile = t.Tag switch
            {
                "mp4" => MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto),
                "hevc" => MediaEncodingProfile.CreateHevc(VideoEncodingQuality.Auto),
                "wmv" => MediaEncodingProfile.CreateWmv(VideoEncodingQuality.Auto),
                "m4a" => MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High),
                "mp3" => MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High),
                "wav" => MediaEncodingProfile.CreateWav(AudioEncodingQuality.High),
                "flac" => MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High),
                "wma" => MediaEncodingProfile.CreateWma(AudioEncodingQuality.High),
                _ => throw new NebulaException("Conversione non supportata per questo file")
            };
            await Transcode(src, output, profile, progress);
            return output;
        }

        public static async Task Transcode(string src, string output, MediaEncodingProfile profile, ProgressHandler progress,
                                           double trimStart = 0, double trimEnd = 0, bool dropAudio = false)
        {
            var input = await StorageFile.GetFileFromPathAsync(src);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(output));
            var file = await folder.CreateFileAsync(Path.GetFileName(output), CreationCollisionOption.ReplaceExisting);
            try
            {
                var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
                if (trimStart > 0) transcoder.TrimStartTime = TimeSpan.FromSeconds(trimStart);
                if (trimEnd > 0) transcoder.TrimStopTime = TimeSpan.FromSeconds(trimEnd);
                if (dropAudio) profile.Audio = null;
                var prepared = await transcoder.PrepareFileTranscodeAsync(input, file, profile);
                if (!prepared.CanTranscode)
                    throw new NebulaException(prepared.FailureReason == TranscodeFailureReason.CodecNotFound
                        ? "Codec non disponibile su questo PC"
                        : "Elaborazione del file non riuscita");
                var operation = prepared.TranscodeAsync();
                operation.Progress = (info, pct) => progress(pct / 100.0);
                await operation;
            }
            catch
            {
                try { await file.DeleteAsync(); } catch { }
                throw;
            }
        }

        static async Task<(MediaComposition comp, TimeSpan duration, int w, int h)> Compose(string src, int maxSide)
        {
            var input = await StorageFile.GetFileFromPathAsync(src);
            var clip = await MediaClip.CreateFromFileAsync(input);
            var comp = new MediaComposition();
            comp.Clips.Add(clip);
            var props = await input.Properties.GetVideoPropertiesAsync();
            double w = props.Width > 0 ? props.Width : 1280, h = props.Height > 0 ? props.Height : 720;
            var rotation = props.Orientation;
            if (rotation == Windows.Storage.FileProperties.VideoOrientation.Rotate90 || rotation == Windows.Storage.FileProperties.VideoOrientation.Rotate270)
                (w, h) = (h, w);
            double scale = Math.Min(1, maxSide / Math.Max(w, h));
            return (comp, clip.OriginalDuration, Math.Max(2, (int)(w * scale)), Math.Max(2, (int)(h * scale)));
        }

        static MagickImage FromImageStream(Windows.Graphics.Imaging.ImageStream s)
        {
            using var stream = s.AsStreamForRead();
            return new MagickImage(stream);
        }

        /// Video → animated GIF (max 15 s, 12 fps, 520 px).
        public static async Task MakeGif(string src, string output, ProgressHandler progress)
        {
            var (comp, duration, w, h) = await Compose(src, 520);
            const double fps = 12;
            int count = Math.Max(1, (int)(Math.Min(duration.TotalSeconds, 15) * fps));
            using var frames = new MagickImageCollection();
            for (int start = 0; start < count; start += 24)
            {
                var times = Enumerable.Range(start, Math.Min(24, count - start)).Select(i => TimeSpan.FromSeconds(i / fps)).ToList();
                var images = await comp.GetThumbnailsAsync(times, w, h, VideoFramePrecision.NearestFrame);
                foreach (var img in images)
                {
                    var frame = FromImageStream(img);
                    frame.AnimationDelay = (uint)Math.Round(100 / fps);
                    frames.Add(frame);
                }
                progress(Math.Min(1, (double)(start + times.Count) / count) * 0.9);
            }
            if (frames.Count == 0) throw new NebulaException("Elaborazione del file non riuscita");
            frames[0].AnimationIterations = 0;
            await Task.Run(() =>
            {
                frames.Quantize(new QuantizeSettings { Colors = 256 });
                frames.Optimize();
                frames.Write(output, MagickFormat.Gif);
            });
        }

        /// Grabs a frame (at 1 s, or mid-clip for very short videos) as PNG.
        public static async Task Poster(string src, string output)
        {
            var (comp, duration, w, h) = await Compose(src, 4096);
            var at = TimeSpan.FromSeconds(Math.Min(1, duration.TotalSeconds / 2));
            var stream = await comp.GetThumbnailAsync(at, w, h, VideoFramePrecision.NearestFrame);
            using var image = FromImageStream(stream);
            image.Write(output, MagickFormat.Png);
        }

        /// Filmstrip thumbnails for the trim panel.
        public static async Task<List<System.Windows.Media.Imaging.BitmapSource>> Filmstrip(string src, int count)
        {
            var result = new List<System.Windows.Media.Imaging.BitmapSource>();
            var (comp, duration, w, h) = await Compose(src, 120);
            var times = Enumerable.Range(0, count).Select(i => TimeSpan.FromSeconds(duration.TotalSeconds * (i + 0.5) / count)).ToList();
            var images = await comp.GetThumbnailsAsync(times, w, h, VideoFramePrecision.NearestKeyFrame);
            foreach (var img in images)
            {
                using var s = img.AsStreamForRead();
                var ms = new MemoryStream();
                await s.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                result.Add(bmp);
            }
            return result;
        }
    }

    // MARK: - PDF pages (Windows.Data.Pdf)

    public static class PdfConverter
    {
        public static async Task<string> RenderPages(string src, Target t, ProgressHandler progress)
        {
            var file = await StorageFile.GetFileFromPathAsync(src);
            var doc = await WinPdf.PdfDocument.LoadFromFileAsync(file);
            if (doc.PageCount == 0) throw new NebulaException("File non leggibile");

            async Task RenderTo(uint index, string path)
            {
                using var page = doc.GetPage(index);
                using var ms = new InMemoryRandomAccessStream();
                var options = new WinPdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, page.Size.Width * 2) };
                await page.RenderToStreamAsync(ms, options);
                using var s = ms.AsStreamForRead();
                using var image = new MagickImage(s);
                if (t.Ext == "jpg")
                {
                    image.BackgroundColor = MagickColors.White;
                    image.Alpha(AlphaOption.Remove);
                    image.Quality = 90;
                }
                image.Write(path, t.Ext == "jpg" ? MagickFormat.Jpeg : MagickFormat.Png);
            }

            if (doc.PageCount == 1)
            {
                string output = OutputPath.Make(src, t.Ext);
                await RenderTo(0, output);
                return output;
            }
            string folder = OutputPath.Folder(src, " (" + t.Label + ")");
            for (uint i = 0; i < doc.PageCount; i++)
            {
                await RenderTo(i, Path.Combine(folder, tr("Pagina %03d", (int)i + 1) + "." + t.Ext));
                progress((double)(i + 1) / doc.PageCount);
            }
            return folder;
        }
    }

    // MARK: - Mini

    /// "Mini": images scaled down and recompressed, videos to HEVC 1080p, audio to AAC,
    /// PDFs recompressed, everything else zipped. A result that isn't smaller is thrown away.
    public static class Miniaturizer
    {
        public static async Task<string> Run(string src, ProgressHandler progress)
        {
            var kind = FileInspector.Kind(src);
            string output;
            switch (kind)
            {
                case FileKind.Image:
                    output = await Task.Run(() => ImageConverter.Miniaturize(src));
                    break;
                case FileKind.Video when FileInspector.IsNativeMedia(src):
                    output = OutputPath.Make(src, "mp4", tr(" (mini)"));
                    try { await MediaConverter.Transcode(src, output, MediaEncodingProfile.CreateHevc(VideoEncodingQuality.HD1080p), progress); }
                    catch { await MediaConverter.Transcode(src, output, MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p), progress); }
                    break;
                case FileKind.Audio when FileInspector.IsNativeMedia(src):
                    output = OutputPath.Make(src, "m4a", tr(" (mini)"));
                    await MediaConverter.Transcode(src, output, MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium), progress);
                    break;
                case FileKind.Video:
                case FileKind.Audio:
                    if (FFmpeg.Path == null) { output = await Task.Run(() => Archiver.Zip(new[] { src })); break; }
                    output = await FFmpeg.Convert(src, new Target
                    {
                        Id = kind == FileKind.Video ? "x.mini" : "x.miniaudio",
                        Ext = kind == FileKind.Video ? "mp4" : "m4a",
                        Suffix = tr(" (mini)")
                    }, progress);
                    break;
                case FileKind.Pdf:
                    output = await Task.Run(() => Tools.CompressPdf(src));
                    break;
                default:
                    output = await Task.Run(() => Archiver.Zip(new[] { src }));
                    break;
            }
            if (kind != FileKind.Folder)
            {
                long before = FileInspector.Size(src), after = FileInspector.Size(output);
                if (before > 0 && after >= before)
                {
                    try { File.Delete(output); } catch { }
                    throw new NebulaException(tr("%@ è già compresso al massimo", Path.GetFileName(src)));
                }
            }
            return output;
        }
    }
}
