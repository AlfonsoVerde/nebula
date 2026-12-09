using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Web.WebView2.Core;
using W = DocumentFormat.OpenXml.Wordprocessing;
using WBlock = System.Windows.Documents.Block;
using WInline = System.Windows.Documents.Inline;
using WList = System.Windows.Documents.List;
using WParagraph = System.Windows.Documents.Paragraph;
using WRun = System.Windows.Documents.Run;

namespace Nebula
{
    // MARK: - A tiny document model shared by every text format

    public sealed class DocRun
    {
        public string Text;
        public bool Bold, Italic, Code;
        public string Link;
    }

    public enum BlockKind { Heading, Paragraph, Bullet, Code }

    public sealed class DocBlock
    {
        public BlockKind Kind;
        public int Level = 1;
        public List<DocRun> Runs = new List<DocRun>();
        public string PlainText => string.Concat(Runs.Select(r => r.Text));

        public static DocBlock Para(string text, BlockKind kind = BlockKind.Paragraph, int level = 1)
            => new DocBlock { Kind = kind, Level = level, Runs = { new DocRun { Text = text } } };
    }

    public static class DocumentConverter
    {
        public static string ReadText(string path)
        {
            var bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch { return Encoding.Latin1.GetString(bytes); }
        }

        public static async Task<string> Convert(string src, FileKind kind, Target t)
        {
            string output = OutputPath.Make(src, t.Ext);
            if (kind == FileKind.Markdown && (t.Ext == "html" || t.Ext == "pdf"))
            {
                string html = HtmlPage(Markdig.Markdown.ToHtml(ReadText(src), Markdig.MarkdownExtensions.UseAdvancedExtensions(new Markdig.MarkdownPipelineBuilder()).Build()),
                                       Path.GetFileNameWithoutExtension(src));
                if (t.Ext == "html") await File.WriteAllTextAsync(output, html, new UTF8Encoding(false));
                else await HtmlPdf.Print(html, output);
                return output;
            }
            if (FileInspector.Ext(src) is "html" or "htm" && t.Ext == "pdf")
            {
                await HtmlPdf.Print(ReadText(src), output);
                return output;
            }
            var blocks = await DocReader.Read(src, kind);
            await DocWriter.Write(blocks, output, t.Ext, Path.GetFileNameWithoutExtension(src));
            return output;
        }

        public static string HtmlPage(string body, string title) => $@"<!doctype html>
<html><head><meta charset=""utf-8""><title>{WebUtility.HtmlEncode(title)}</title>
<style>
body{{font-family:""Segoe UI"",system-ui,sans-serif;font-size:15px;line-height:1.55;max-width:760px;margin:40px auto;padding:0 24px;color:#1d1d1f}}
h1,h2,h3{{line-height:1.25}}
code{{font-family:Consolas,monospace;font-size:13px;background:#f2f2f5;padding:1px 4px;border-radius:4px}}
pre{{background:#f2f2f5;padding:12px 14px;border-radius:8px;overflow:auto}}
pre code{{background:none;padding:0}}
blockquote{{border-left:3px solid #d0d0d7;margin:0;padding-left:14px;color:#555}}
table{{border-collapse:collapse}}th,td{{padding:6px 12px;border-bottom:1px solid #e5e5ea;text-align:left}}
a{{color:#0066cc}}
</style></head><body>
{body}
</body></html>";
    }

    public static class DocReader
    {
        public static async Task<List<DocBlock>> Read(string src, FileKind kind)
        {
            string ext = FileInspector.Ext(src);
            if (kind == FileKind.Pdf) return await Task.Run(() => Pdf(src));
            if (ext == "docx") return await Task.Run(() => Docx(src));
            if (ext == "rtf") return await UI.Run(() => Task.FromResult(Rtf(src)));
            if (ext == "html" || ext == "htm") return Html(DocumentConverter.ReadText(src));
            if (kind == FileKind.Markdown) return Markdown(DocumentConverter.ReadText(src));
            string text = DocumentConverter.ReadText(src);
            if (kind == FileKind.PlainText && ext != "txt" && ext != "log")
                return new List<DocBlock> { DocBlock.Para(text, BlockKind.Code) };
            return Text(text);
        }

        public static List<DocBlock> Text(string text)
            => text.Replace("\r\n", "\n").Split('\n').Select(l => DocBlock.Para(l)).ToList();

        static List<DocBlock> Pdf(string src)
        {
            var blocks = new List<DocBlock>();
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(src);
            foreach (var page in pdf.GetPages())
            {
                string text = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page, true);
                foreach (var para in Regex.Split(text.Replace("\r\n", "\n"), "\n{2,}"))
                {
                    string p = Regex.Replace(para.Trim(), "\\s*\n\\s*", " ");
                    if (p.Length > 0) blocks.Add(DocBlock.Para(p));
                }
            }
            return blocks;
        }

        static List<DocBlock> Docx(string src)
        {
            var blocks = new List<DocBlock>();
            using var doc = WordprocessingDocument.Open(src, false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body == null) return blocks;
            foreach (var p in body.Descendants<W.Paragraph>())
            {
                var block = new DocBlock { Kind = BlockKind.Paragraph };
                string style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "";
                var m = Regex.Match(style, "(Heading|Titolo|berschrift|Titre|Ttulo|Kop)(\\d)", RegexOptions.IgnoreCase);
                if (m.Success) { block.Kind = BlockKind.Heading; block.Level = Math.Clamp(int.Parse(m.Groups[2].Value), 1, 6); }
                else if (style.Equals("Title", StringComparison.OrdinalIgnoreCase)) { block.Kind = BlockKind.Heading; block.Level = 1; }
                else if (p.ParagraphProperties?.NumberingProperties != null) block.Kind = BlockKind.Bullet;
                foreach (var r in p.Descendants<W.Run>())
                {
                    string t = string.Concat(r.ChildElements.Select(c => c is W.Text tx ? tx.Text : c is W.TabChar ? "\t" : c is W.Break ? "\n" : ""));
                    if (t.Length == 0) continue;
                    var rp = r.RunProperties;
                    block.Runs.Add(new DocRun
                    {
                        Text = t,
                        Bold = rp?.Bold != null && (rp.Bold.Val == null || rp.Bold.Val.Value),
                        Italic = rp?.Italic != null && (rp.Italic.Val == null || rp.Italic.Val.Value)
                    });
                }
                blocks.Add(block);
            }
            return blocks;
        }

        /// RTF through WPF's FlowDocument (must run on the UI thread).
        static List<DocBlock> Rtf(string src)
        {
            var doc = new FlowDocument();
            var range = new TextRange(doc.ContentStart, doc.ContentEnd);
            using (var fs = File.OpenRead(src)) range.Load(fs, DataFormats.Rtf);

            var sizes = new List<double>();
            void CollectSizes(IEnumerable<WBlock> bs)
            {
                foreach (var b in bs)
                {
                    if (b is WParagraph p) sizes.Add(p.FontSize);
                    else if (b is WList l) foreach (var li in l.ListItems) CollectSizes(li.Blocks);
                    else if (b is Section s) CollectSizes(s.Blocks);
                }
            }
            CollectSizes(doc.Blocks);
            double body = sizes.Count > 0 ? sizes.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key : 12;

            var blocks = new List<DocBlock>();
            void Inlines(IEnumerable<WInline> inlines, DocBlock block, bool bold, bool italic, string link, ref double maxSize)
            {
                foreach (var inline in inlines)
                {
                    bool b = bold || inline.FontWeight.ToOpenTypeWeight() >= 600;
                    bool i = italic || inline.FontStyle == FontStyles.Italic;
                    maxSize = Math.Max(maxSize, inline.FontSize);
                    if (inline is WRun run) block.Runs.Add(new DocRun { Text = run.Text, Bold = b, Italic = i, Link = link });
                    else if (inline is LineBreak) block.Runs.Add(new DocRun { Text = "\n" });
                    else if (inline is Hyperlink h) Inlines(h.Inlines, block, b, i, h.NavigateUri?.ToString(), ref maxSize);
                    else if (inline is Span span) Inlines(span.Inlines, block, b, i, link, ref maxSize);
                }
            }
            void Walk(IEnumerable<WBlock> bs, bool bullet)
            {
                foreach (var b in bs)
                {
                    if (b is WParagraph p)
                    {
                        var block = new DocBlock { Kind = bullet ? BlockKind.Bullet : BlockKind.Paragraph };
                        double max = p.FontSize;
                        Inlines(p.Inlines, block, p.FontWeight.ToOpenTypeWeight() >= 600, p.FontStyle == FontStyles.Italic, null, ref max);
                        double ratio = max / Math.Max(body, 1);
                        if (!bullet && ratio >= 1.6) { block.Kind = BlockKind.Heading; block.Level = 1; }
                        else if (!bullet && ratio >= 1.3) { block.Kind = BlockKind.Heading; block.Level = 2; }
                        else if (!bullet && ratio >= 1.12) { block.Kind = BlockKind.Heading; block.Level = 3; }
                        blocks.Add(block);
                    }
                    else if (b is WList l) foreach (var li in l.ListItems) Walk(li.Blocks, true);
                    else if (b is Section s) Walk(s.Blocks, bullet);
                }
            }
            Walk(doc.Blocks, false);
            return blocks;
        }

        public static List<DocBlock> Html(string html)
        {
            html = Regex.Replace(html, "<(script|style|head)[^>]*>.*?</\\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var blocks = new List<DocBlock>();
            var parts = Regex.Split(html, "(<h[1-6][^>]*>|</h[1-6]>|<li[^>]*>|</li>|<p[^>]*>|</p>|<br\\s*/?>|<div[^>]*>|</div>|<tr[^>]*>|</tr>)", RegexOptions.IgnoreCase);
            var kind = BlockKind.Paragraph;
            int level = 1;
            foreach (var part in parts)
            {
                var h = Regex.Match(part, "^<h([1-6])", RegexOptions.IgnoreCase);
                if (h.Success) { kind = BlockKind.Heading; level = int.Parse(h.Groups[1].Value); continue; }
                if (Regex.IsMatch(part, "^<li", RegexOptions.IgnoreCase)) { kind = BlockKind.Bullet; continue; }
                if (part.StartsWith("<")) { kind = BlockKind.Paragraph; continue; }
                string text = WebUtility.HtmlDecode(Regex.Replace(part, "<[^>]+>", " "));
                text = Regex.Replace(text, "\\s+", " ").Trim();
                if (text.Length > 0) blocks.Add(DocBlock.Para(text, kind, level));
            }
            return blocks;
        }

        public static List<DocBlock> Markdown(string md)
        {
            var blocks = new List<DocBlock>();
            var doc = Markdig.Markdown.Parse(md);
            void Walk(IEnumerable<Markdig.Syntax.Block> items, bool bullet)
            {
                foreach (var b in items)
                {
                    switch (b)
                    {
                        case HeadingBlock hb:
                            { var blk = new DocBlock { Kind = BlockKind.Heading, Level = hb.Level }; AddInlines(hb.Inline, blk, false, false, null); blocks.Add(blk); break; }
                        case ParagraphBlock pb:
                            { var blk = new DocBlock { Kind = bullet ? BlockKind.Bullet : BlockKind.Paragraph }; AddInlines(pb.Inline, blk, false, false, null); blocks.Add(blk); break; }
                        case ListBlock lb:
                            foreach (var item in lb) if (item is ListItemBlock li) Walk(li, true);
                            break;
                        case FencedCodeBlock fc:
                            blocks.Add(DocBlock.Para(fc.Lines.ToString(), BlockKind.Code)); break;
                        case CodeBlock cb:
                            blocks.Add(DocBlock.Para(cb.Lines.ToString(), BlockKind.Code)); break;
                        case QuoteBlock qb:
                            Walk(qb, bullet); break;
                        case ContainerBlock cont:
                            Walk(cont, bullet); break;
                    }
                }
            }
            Walk(doc, false);
            return blocks;
        }

        static void AddInlines(ContainerInline container, DocBlock block, bool bold, bool italic, string link)
        {
            if (container == null) return;
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline lit: block.Runs.Add(new DocRun { Text = lit.Content.ToString(), Bold = bold, Italic = italic, Link = link }); break;
                    case CodeInline code: block.Runs.Add(new DocRun { Text = code.Content, Code = true }); break;
                    case LineBreakInline: block.Runs.Add(new DocRun { Text = " " }); break;
                    case EmphasisInline em:
                        AddInlines(em, block, bold || em.DelimiterCount >= 2, italic || em.DelimiterCount == 1, link); break;
                    case LinkInline ln:
                        AddInlines(ln, block, bold, italic, ln.Url); break;
                    case ContainerInline ci:
                        AddInlines(ci, block, bold, italic, link); break;
                }
            }
        }
    }

    public static class DocWriter
    {
        public static async Task Write(List<DocBlock> blocks, string output, string ext, string title)
        {
            switch (ext)
            {
                case "txt": await File.WriteAllTextAsync(output, Text(blocks), new UTF8Encoding(false)); break;
                case "md": await File.WriteAllTextAsync(output, Markdown(blocks), new UTF8Encoding(false)); break;
                case "html": await File.WriteAllTextAsync(output, DocumentConverter.HtmlPage(HtmlBody(blocks), title), new UTF8Encoding(false)); break;
                case "rtf": await File.WriteAllTextAsync(output, Rtf(blocks), Encoding.ASCII); break;
                case "docx": await Task.Run(() => Docx(blocks, output)); break;
                case "pdf": await HtmlPdf.Print(DocumentConverter.HtmlPage(HtmlBody(blocks), title), output); break;
                default: throw new NebulaException("Conversione non supportata per questo file");
            }
        }

        public static string Text(List<DocBlock> blocks)
            => string.Join("\n", blocks.Select(b => (b.Kind == BlockKind.Bullet ? "• " : "") + b.PlainText)) + "\n";

        public static string Markdown(List<DocBlock> blocks)
        {
            var sb = new StringBuilder();
            foreach (var b in blocks)
            {
                string inline = string.Concat(b.Runs.Select(r =>
                {
                    string t = r.Text;
                    if (r.Code) return "`" + t + "`";
                    if (string.IsNullOrWhiteSpace(t)) return t;
                    string core = t.Trim();
                    string w = core;
                    if (r.Italic) w = "*" + w + "*";
                    if (r.Bold) w = "**" + w + "**";
                    if (r.Link != null) w = "[" + w + "](" + r.Link + ")";
                    return t.Replace(core, w);
                })).Trim();
                switch (b.Kind)
                {
                    case BlockKind.Heading: sb.Append(new string('#', b.Level)).Append(' ').Append(b.PlainText.Trim()).Append("\n\n"); break;
                    case BlockKind.Bullet: sb.Append("- ").Append(inline).Append('\n'); break;
                    case BlockKind.Code: sb.Append("```\n").Append(b.PlainText.TrimEnd()).Append("\n```\n\n"); break;
                    default: if (inline.Length > 0) sb.Append(inline).Append("\n\n"); break;
                }
            }
            return sb.ToString();
        }

        static string E(string s) => WebUtility.HtmlEncode(s);

        static string InlineHtml(DocBlock b) => string.Concat(b.Runs.Select(r =>
        {
            string t = E(r.Text).Replace("\n", "<br>");
            if (r.Code) t = "<code>" + t + "</code>";
            if (r.Italic) t = "<em>" + t + "</em>";
            if (r.Bold) t = "<strong>" + t + "</strong>";
            if (r.Link != null) t = "<a href=\"" + E(r.Link) + "\">" + t + "</a>";
            return t;
        }));

        public static string HtmlBody(List<DocBlock> blocks)
        {
            var sb = new StringBuilder();
            bool inList = false;
            foreach (var b in blocks)
            {
                if (b.Kind == BlockKind.Bullet && !inList) { sb.Append("<ul>\n"); inList = true; }
                if (b.Kind != BlockKind.Bullet && inList) { sb.Append("</ul>\n"); inList = false; }
                switch (b.Kind)
                {
                    case BlockKind.Heading: sb.Append($"<h{b.Level}>{InlineHtml(b)}</h{b.Level}>\n"); break;
                    case BlockKind.Bullet: sb.Append($"<li>{InlineHtml(b)}</li>\n"); break;
                    case BlockKind.Code: sb.Append($"<pre><code>{E(b.PlainText)}</code></pre>\n"); break;
                    default: sb.Append(b.PlainText.Trim().Length == 0 ? "" : $"<p>{InlineHtml(b)}</p>\n"); break;
                }
            }
            if (inList) sb.Append("</ul>\n");
            return sb.ToString();
        }

        static string RtfEscape(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
            {
                if (c == '\\' || c == '{' || c == '}') sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append("\\line ");
                else if (c == '\t') sb.Append("\\tab ");
                else if (c > 127) sb.Append("\\u").Append((short)c).Append('?');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static string Rtf(List<DocBlock> blocks)
        {
            var sb = new StringBuilder("{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0 Calibri;}{\\f1 Consolas;}}\n\\viewkind4\\uc1\\f0\\fs22\n");
            foreach (var b in blocks)
            {
                switch (b.Kind)
                {
                    case BlockKind.Heading:
                        int size = b.Level == 1 ? 40 : b.Level == 2 ? 32 : 26;
                        sb.Append($"\\pard\\sb240\\sa120\\b\\fs{size} ").Append(RtfEscape(b.PlainText.Trim())).Append("\\b0\\fs22\\par\n");
                        break;
                    case BlockKind.Code:
                        sb.Append("\\pard\\f1\\fs19 ").Append(RtfEscape(b.PlainText)).Append("\\f0\\fs22\\par\n");
                        break;
                    default:
                        sb.Append(b.Kind == BlockKind.Bullet ? "\\pard\\li360\\fi-240 \\u8226?\\tab " : "\\pard\\sa120 ");
                        foreach (var r in b.Runs)
                        {
                            if (r.Bold) sb.Append("\\b ");
                            if (r.Italic) sb.Append("\\i ");
                            if (r.Code) sb.Append("\\f1 ");
                            sb.Append(RtfEscape(r.Text));
                            if (r.Code) sb.Append("\\f0 ");
                            if (r.Italic) sb.Append("\\i0 ");
                            if (r.Bold) sb.Append("\\b0 ");
                        }
                        sb.Append("\\par\n");
                        break;
                }
            }
            return sb.Append('}').ToString();
        }

        public static void Docx(List<DocBlock> blocks, string output)
        {
            using var doc = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document);
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            main.Document = new W.Document(body);
            foreach (var b in blocks)
            {
                var p = new W.Paragraph();
                if (b.Kind == BlockKind.Bullet)
                    p.AppendChild(new W.ParagraphProperties(new W.Indentation { Left = "360", Hanging = "240" }));
                if (b.Kind == BlockKind.Bullet)
                    p.AppendChild(new W.Run(new W.Text("• ") { Space = SpaceProcessingModeValues.Preserve }));
                var runs = b.Kind == BlockKind.Heading ? new List<DocRun> { new DocRun { Text = b.PlainText.Trim(), Bold = true } } : b.Runs;
                foreach (var r in runs)
                {
                    var props = new W.RunProperties();
                    if (r.Bold) props.AppendChild(new W.Bold());
                    if (r.Italic) props.AppendChild(new W.Italic());
                    if (r.Code || b.Kind == BlockKind.Code) props.AppendChild(new W.RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" });
                    if (b.Kind == BlockKind.Heading) props.AppendChild(new W.FontSize { Val = b.Level == 1 ? "40" : b.Level == 2 ? "32" : "26" });
                    var run = new W.Run();
                    if (props.HasChildren) run.AppendChild(props);
                    var lines = r.Text.Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (i > 0) run.AppendChild(new W.Break());
                        run.AppendChild(new W.Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve });
                    }
                    p.AppendChild(run);
                }
                body.AppendChild(p);
            }
            main.Document.Save();
        }
    }

    /// HTML → PDF through the WebView2 runtime (Edge), on the UI thread.
    public static class HtmlPdf
    {
        public static Task Print(string html, string output) => UI.Run(async () =>
        {
            string tmp = Path.Combine(Path.GetTempPath(), "nebula-" + Guid.NewGuid().ToString("N") + ".html");
            await File.WriteAllTextAsync(tmp, html, new UTF8Encoding(false));
            var window = new Window
            {
                Width = 900, Height = 700, Left = -30000, Top = -30000,
                ShowInTaskbar = false, WindowStyle = WindowStyle.None, ShowActivated = false
            };
            try
            {
                var view = new Microsoft.Web.WebView2.Wpf.WebView2();
                window.Content = view;
                window.Show();
                CoreWebView2Environment env;
                try { env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Local, "WebView2")); }
                catch { throw new NebulaException("Per creare PDF serve Microsoft Edge WebView2"); }
                await view.EnsureCoreWebView2Async(env);
                var loaded = new TaskCompletionSource<bool>();
                view.CoreWebView2.NavigationCompleted += (s, e) => loaded.TrySetResult(e.IsSuccess);
                view.CoreWebView2.Navigate(new Uri(tmp).AbsoluteUri);
                await loaded.Task;
                var settings = env.CreatePrintSettings();
                settings.ShouldPrintBackgrounds = true;
                settings.ShouldPrintHeaderAndFooter = false;
                settings.MarginTop = settings.MarginBottom = 0.6;
                settings.MarginLeft = settings.MarginRight = 0.6;
                bool ok = await view.CoreWebView2.PrintToPdfAsync(output, settings);
                if (!ok) throw new NebulaException("Impossibile salvare il file");
            }
            finally
            {
                window.Close();
                try { File.Delete(tmp); } catch { }
            }
        });
    }

    // MARK: - JSON / CSV

    public static class DataConverter
    {
        public static string Convert(string src, FileKind kind, Target t)
        {
            string output = OutputPath.Make(src, t.Ext);
            string text = DocumentConverter.ReadText(src);
            string result = (kind, t.Ext) switch
            {
                (FileKind.Json, "csv") => CsvFromJson(text),
                (FileKind.Csv, "json") => JsonFromCsv(text),
                (FileKind.Csv, "html") => HtmlFromCsv(text, Path.GetFileNameWithoutExtension(src)),
                _ => throw new NebulaException("Conversione non supportata per questo file")
            };
            File.WriteAllText(output, result, new UTF8Encoding(false));
            return output;
        }

        /// RFC 4180-ish; auto-detects , ; or tab (Excel in Italian uses ;).
        public static List<List<string>> ParseCsv(string text)
        {
            string header = text.Split('\n')[0];
            char delimiter = new[] { ',', ';', '\t' }.OrderByDescending(d => header.Count(c => c == d)).First();
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else quoted = false;
                    }
                    else field.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == delimiter) { row.Add(field.ToString()); field.Clear(); }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString()); field.Clear();
                    rows.Add(row); row = new List<string>();
                }
                else field.Append(c);
            }
            if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
            return rows.Where(r => !(r.Count == 1 && r[0].Length == 0)).ToList();
        }

        static JsonNode Typed(string v)
        {
            if (long.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l) && l.ToString(System.Globalization.CultureInfo.InvariantCulture) == v) return JsonValue.Create(l);
            if (v.Contains('.') && (!v.StartsWith("0") || v.StartsWith("0.")) && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
            if (v == "true") return JsonValue.Create(true);
            if (v == "false") return JsonValue.Create(false);
            return JsonValue.Create(v);
        }

        public static string JsonFromCsv(string text)
        {
            var rows = ParseCsv(text);
            var array = new JsonArray();
            if (rows.Count == 0) return "[]";
            var header = rows[0];
            foreach (var row in rows.Skip(1))
            {
                var obj = new JsonObject();
                for (int c = 0; c < header.Count; c++) obj[header[c]] = Typed(c < row.Count ? row[c] : "");
                array.Add(obj);
            }
            return array.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        public static string CsvFromJson(string text)
        {
            if (JsonNode.Parse(text) is not JsonArray array || array.Any(x => x is not JsonObject))
                throw new NebulaException("Per il CSV serve un array JSON di oggetti");
            var keys = new List<string>();
            foreach (JsonObject obj in array)
                foreach (var kv in obj) if (!keys.Contains(kv.Key)) keys.Add(kv.Key);
            string Cell(JsonNode n) => n == null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString();
            string Escape(string s) => s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
            var lines = new List<string> { string.Join(",", keys.Select(Escape)) };
            foreach (JsonObject obj in array) lines.Add(string.Join(",", keys.Select(k => Escape(obj.TryGetPropertyValue(k, out var n) ? Cell(n) : ""))));
            return string.Join("\n", lines) + "\n";
        }

        public static string HtmlFromCsv(string text, string title)
        {
            var rows = ParseCsv(text);
            var sb = new StringBuilder("<table>\n");
            for (int i = 0; i < rows.Count; i++)
            {
                string tag = i == 0 ? "th" : "td";
                sb.Append("<tr>").Append(string.Concat(rows[i].Select(c => $"<{tag}>{WebUtility.HtmlEncode(c)}</{tag}>"))).Append("</tr>\n");
            }
            sb.Append("</table>");
            return DocumentConverter.HtmlPage(sb.ToString(), title);
        }
    }
}
