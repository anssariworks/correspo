using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Correspo.Formats;

/// <summary>
/// Loads native RTF with WPF's own reader, which understands right-to-left paragraphs, list tables and merged cells,
/// and writes the result as HTML. WPF needs an STA thread, so every document gets a short-lived private one.
/// </summary>
static class RtfLoader
{
    const int Places = 3;
    internal static TimeSpan Limit = TimeSpan.FromSeconds(12);
    /// <summary>What turns the document into a page. The checks put something here that never ends.</summary>
    internal static Func<string, string> Work = Convert;
    /// <summary>A document that never finishes keeps its slot. When every slot is lost, callers use the simpler converter at once.</summary>
    static readonly SemaphoreSlim Slots = new(Places);
    static int lost;

    /// <summary>Null when WPF rejects the document or takes too long.</summary>
    public static string? ToHtml(string rtf)
    {
        // Another document may be done in a moment. A place that was lost doesn't come back by waiting for it.
        for (long end = Environment.TickCount64 + (long)Limit.TotalMilliseconds; !Slots.Wait(Volatile.Read(ref lost) >= Places ? 0 : 50);) if (Volatile.Read(ref lost) >= Places || Environment.TickCount64 > end) return null;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously); int state = 0; const int Finished = 1, Lost = 2;
        var thread = new Thread(() =>
        {
            try { done.TrySetResult(Work(rtf)); }
            // Any failure on this thread would end the process, and hostile RTF can raise many kinds. The caller falls back instead.
            catch (Exception) { done.TrySetResult(null); }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                if (Interlocked.CompareExchange(ref state, Finished, 0) == Lost) Interlocked.Decrement(ref lost);
                Slots.Release();
            }
        }, 4 * 1024 * 1024) { IsBackground = true, Name = "Correspo RTF" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (done.Task.Wait(Limit)) return done.Task.Result;
        if (Interlocked.CompareExchange(ref state, Lost, 0) == 0)
        {
            Interlocked.Increment(ref lost);
            // Nothing can stop it from outside. It gets only what no other program wants.
            try { thread.Priority = ThreadPriority.Lowest; } catch (ThreadStateException) { }
        }
        return null;
    }

    static string Convert(string rtf)
    {
        var document = new FlowDocument { FontFamily = Writer.NoFont, FontSize = Writer.NoSize, TextAlignment = TextAlignment.Left };
        using var source = new MemoryStream(Encoding.Latin1.GetBytes(rtf));
        new TextRange(document.ContentStart, document.ContentEnd).Load(source, DataFormats.Rtf);
        return new Writer().Write(document);
    }

    sealed class Writer
    {
        // Values no RTF produces, so an inherited default can be told apart from a choice the author made.
        public static readonly FontFamily NoFont = new("Correspo unset");
        public const double NoSize = 14.61;
        readonly StringBuilder html = new();

        static string Points(double pixels) => Math.Round(pixels * .75, 2).ToString(CultureInfo.InvariantCulture) + "pt";
        static string? Hex(Brush? brush) => brush is SolidColorBrush { Color: { A: > 0 } c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;
        static string Direction(FlowDirection now, FlowDirection around) => now == around ? "" : now == FlowDirection.RightToLeft ? " dir=\"rtl\"" : " dir=\"ltr\"";
        static string Style(string css) => css.Length == 0 ? "" : " style=\"" + css.TrimEnd(';') + "\"";

        public string Write(FlowDocument document)
        {
            Blocks(document.Blocks, FlowDirection.LeftToRight);
            return html.ToString();
        }

        void Blocks(IEnumerable<Block> blocks, FlowDirection around)
        {
            foreach (var block in blocks)
                switch (block)
                {
                    case Paragraph p: Paragraph(p, "p", around, null); break;
                    case List l: List(l, around); break;
                    case Table t: Table(t, around); break;
                    case Section s: Blocks(s.Blocks, around); break;
                }
        }

        static string Font(FontFamily family, double size, FontFamily familyAround, double sizeAround)
        {
            var css = "";
            if (!family.Equals(familyAround) && !family.Equals(NoFont)) css += "font-family:'" + new string(family.Source.Where(c => c is not ('\'' or '"' or '\\' or '<' or '>' or '&' or ';' or '{' or '}') && c >= ' ').ToArray()) + "';";
            if (Math.Abs(size - sizeAround) > .01 && size != NoSize) css += "font-size:" + Points(size) + ";";
            return css;
        }

        void Paragraph(Paragraph p, string tag, FlowDirection around, List? after)
        {
            bool rtl = p.FlowDirection == FlowDirection.RightToLeft;
            var m = p.Margin;
            // WPF mirrors left and right inside a right-to-left paragraph. CSS doesn't.
            double left = rtl ? m.Right : m.Left, right = rtl ? m.Left : m.Right;
            var css = tag == "li" ? (m.Top > 0 ? "margin-top:" + Points(m.Top) + ";" : "") + (m.Bottom > 0 ? "margin-bottom:" + Points(m.Bottom) + ";" : "")
                : $"margin:{Points(m.Top)} {Points(right)} {Points(m.Bottom)} {Points(left)};";
            if (p.TextIndent != 0 && tag == "p") css += "text-indent:" + Points(p.TextIndent) + ";";
            css += p.TextAlignment switch
            {
                TextAlignment.Center => "text-align:center;", TextAlignment.Justify => "text-align:justify;",
                TextAlignment.Right => rtl ? "text-align:left;" : "text-align:right;", _ => rtl ? "text-align:right;" : ""
            };
            css += Font(p.FontFamily, p.FontSize, NoFont, NoSize);
            if (!double.IsNaN(p.LineHeight)) css += "line-height:" + Points(p.LineHeight) + ";";
            if (Hex(p.Background) is { } back) css += "background-color:" + back + ";";
            if (p.BorderBrush != null) css += Borders(p.BorderThickness, p.BorderBrush, rtl);
            html.Append('<').Append(tag).Append(Direction(p.FlowDirection, around)).Append(Style(css)).Append('>');
            int start = html.Length;
            Inlines(p.Inlines, p, start);
            if (html.Length == start && after == null) html.Append("&nbsp;");
            if (tag == "p") html.Append("</p>");
        }

        static string Borders(Thickness t, Brush? brush, bool rtl)
        {
            var colour = Hex(brush) ?? "#000000";
            string Side(string name, double width) => width > 0 ? $"border-{name}:{Points(width)} solid {colour};" : "";
            return Side("top", t.Top) + Side("right", rtl ? t.Left : t.Right) + Side("bottom", t.Bottom) + Side("left", rtl ? t.Right : t.Left);
        }

        void Inlines(InlineCollection inlines, Paragraph p, int start)
        {
            foreach (var inline in inlines)
                switch (inline)
                {
                    case Hyperlink link:
                        html.Append("<a href=\"");
                        PlainText.Escape(html, link.NavigateUri?.OriginalString ?? "", false);
                        html.Append("\">");
                        Inlines(link.Inlines, p, start);
                        html.Append("</a>");
                        break;
                    case Span span: Inlines(span.Inlines, p, start); break;
                    case LineBreak: html.Append("<br>"); break;
                    case Run { Text.Length: > 0 } run: Run(run, p, start); break;
                }
        }

        void Run(Run run, Paragraph p, int start)
        {
            var css = Font(run.FontFamily, run.FontSize, p.FontFamily, p.FontSize);
            bool linked = false, under = false, strike = false;
            string? back = null, colour = null;
            // Decorations and shading apply to the element that carries them, so they are collected on the way up.
            // Colours are too, because WPF gives links a theme colour the author didn't choose.
            for (DependencyObject? at = run; at is TextElement e; at = e.Parent)
            {
                colour ??= Hex(e.ReadLocalValue(TextElement.ForegroundProperty) as Brush);
                if (e is not Inline i) continue;
                linked |= at is Hyperlink;
                back ??= Hex(i.Background);
                foreach (var d in i.TextDecorations) { under |= d.Location == TextDecorationLocation.Underline; strike |= d.Location == TextDecorationLocation.Strikethrough; }
            }
            if (colour != null) css += "color:" + colour + ";";
            if (back != null) css += "background-color:" + back + ";";
            var open = new StringBuilder();
            var close = "";
            void Tag(bool on, string name) { if (on) { open.Append('<').Append(name).Append('>'); close = "</" + name + ">" + close; } }
            Tag(run.FontWeight.ToOpenTypeWeight() >= 600, "b");
            Tag(run.FontStyle != FontStyles.Normal, "i");
            Tag(under && !linked, "u");
            Tag(strike, "s");
            Tag(run.Typography.Variants == FontVariants.Superscript, "sup");
            Tag(run.Typography.Variants == FontVariants.Subscript, "sub");
            // Word labels many neutral runs with a direction. Only a run whose letters disagree with the paragraph needs one.
            var dir = "";
            if (run.FlowDirection != p.FlowDirection)
            {
                bool rtlLetters = run.Text.Any(PlainText.IsRtlLetter), ltrLetters = run.Text.Any(char.IsAsciiLetter);
                if (run.FlowDirection == FlowDirection.RightToLeft ? rtlLetters : ltrLetters && !rtlLetters) dir = Direction(run.FlowDirection, p.FlowDirection);
            }
            bool wrap = css.Length > 0 || dir.Length > 0;
            if (wrap) html.Append("<span").Append(dir).Append(Style(css)).Append('>');
            html.Append(open);
            PlainText.Escape(html, run.Text, html.Length == start);
            html.Append(close);
            if (wrap) html.Append("</span>");
        }

        void List(List list, FlowDirection around)
        {
            var items = list.ListItems.ToArray();
            if (items.Length == 0) return;
            // RTF gives direction to paragraphs. The marker follows the list, so the first item decides.
            var direction = items[0].Blocks.FirstBlock?.FlowDirection ?? list.FlowDirection;
            var (tag, type) = list.MarkerStyle switch
            {
                TextMarkerStyle.Decimal => ("ol", "decimal"), TextMarkerStyle.LowerLatin => ("ol", "lower-alpha"), TextMarkerStyle.UpperLatin => ("ol", "upper-alpha"),
                TextMarkerStyle.LowerRoman => ("ol", "lower-roman"), TextMarkerStyle.UpperRoman => ("ol", "upper-roman"), TextMarkerStyle.Circle => ("ul", "circle"),
                TextMarkerStyle.Square or TextMarkerStyle.Box => ("ul", "square"), TextMarkerStyle.None => ("ul", "none"), _ => ("ul", "disc")
            };
            double indent = Math.Max(Math.Max(items[0].Margin.Left, items[0].Margin.Right), 24);
            html.Append('<').Append(tag).Append(Direction(direction, around));
            if (tag == "ol" && list.StartIndex != 1) html.Append(" start=\"").Append(list.StartIndex).Append('"');
            html.Append(Style($"margin:0;padding-{(direction == FlowDirection.RightToLeft ? "right" : "left")}:{Points(indent)};list-style-type:{type}")).Append('>');
            foreach (var item in items)
            {
                IEnumerable<Block> rest = item.Blocks;
                if (item.Blocks.FirstBlock is Paragraph first) { Paragraph(first, "li", direction, list); rest = item.Blocks.Skip(1); }
                else html.Append("<li>");
                Blocks(rest, direction);
                html.Append("</li>");
            }
            html.Append("</").Append(tag).Append('>');
        }

        void Table(Table table, FlowDirection around)
        {
            var css = "border-collapse:collapse;";
            if (table.Margin.Left > 0) css += (table.FlowDirection == FlowDirection.RightToLeft ? "margin-right:" : "margin-left:") + Points(table.Margin.Left) + ";";
            html.Append("<table cellspacing=\"0\" cellpadding=\"0\"").Append(Direction(table.FlowDirection, around)).Append(Style(css)).Append('>');
            var widths = table.Columns.Select(c => c.Width.IsAbsolute ? c.Width.Value : 0).ToArray();
            if (widths.Any(w => w > 0))
            {
                html.Append("<colgroup>");
                foreach (double w in widths) html.Append(w > 0 ? $"<col width=\"{Math.Round(w)}\">" : "<col>");
                html.Append("</colgroup>");
            }
            html.Append("<tbody>");
            bool rtl = table.FlowDirection == FlowDirection.RightToLeft;
            foreach (var row in table.RowGroups.SelectMany(g => g.Rows))
            {
                html.Append("<tr>");
                foreach (var cell in row.Cells)
                {
                    var pad = cell.Padding;
                    var look = Borders(cell.BorderThickness, cell.BorderBrush, rtl) + "vertical-align:top;"
                        // WPF drops Word's default cell margins, without which text touches the borders.
                        + (pad == default ? "padding:0pt 5.4pt;" : $"padding:{Points(pad.Top)} {Points(rtl ? pad.Left : pad.Right)} {Points(pad.Bottom)} {Points(rtl ? pad.Right : pad.Left)};");
                    if (Hex(cell.Background) is { } back) look += "background-color:" + back + ";";
                    html.Append("<td");
                    if (cell.ColumnSpan > 1) html.Append(" colspan=\"").Append(cell.ColumnSpan).Append('"');
                    if (cell.RowSpan > 1) html.Append(" rowspan=\"").Append(cell.RowSpan).Append('"');
                    html.Append(Direction(cell.FlowDirection, table.FlowDirection)).Append(Style(look)).Append('>');
                    Blocks(cell.Blocks, cell.FlowDirection);
                    html.Append("</td>");
                }
                html.Append("</tr>");
            }
            html.Append("</tbody></table>");
        }
    }
}
