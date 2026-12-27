using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Correspo.Controlled;

/// <summary>Small, valid files made in code, so the practice world carries no real document. The same name always gives the same bytes.</summary>
static class Files
{
    static readonly DateTimeOffset Stamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The proofs people confuse with one another. Their names are close and their contents differ.</summary>
    static readonly Dictionary<string, string[]> Known = new()
    {
        ["Cove_AR26_Route03_v1.pdf"] = ["Cove Energy annual report 2026", "Design route 03, first presentation", "Headline: Power with purpose", "Cover: tidal pattern in deep blue"],
        ["Cove_AR26_Route03_v2.pdf"] = ["Cove Energy annual report 2026", "Design route 03, version 2", "Headline: Power with purpose", "Cover: tidal pattern, larger title"],
        ["Cove_AR26_Route03_v3.pdf"] = ["Cove Energy annual report 2026", "Design route 03, version 3", "Headline: Steady power for a changing coast", "Page 14 chart: capacity 412 MW", "Status: for comment"],
        ["Cove_AR26_Route03_v3_FINAL.pdf"] = ["Cove Energy annual report 2026", "Design route 03, version 3 FINAL", "Headline: Steady power for a changing coast", "Page 14 chart: capacity 421 MW", "Status: superseded, do not print"],
        ["Cove_AR26_Route03_v4.pdf"] = ["Cove Energy annual report 2026", "Design route 03, version 4", "Headline: Steady power for a changing coast", "Page 14 chart: capacity 421 MW", "Page 22: revised caption", "Status: for approval"]
    };

    public static byte[] Make(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => Pdf(Known.GetValueOrDefault(name) ?? [Path.GetFileNameWithoutExtension(name), "Prepared for the practice mailbox", "All names and figures are fictional"], Seed(name)),
        ".docx" => Docx(Path.GetFileNameWithoutExtension(name)),
        ".xlsx" => Xlsx(Seed(name)),
        ".png" => Picture(Seed(name)),
        var other => throw new ArgumentException("No recipe for " + other)
    };

    public static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf", ".png" => "image/png",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "application/octet-stream"
    };

    static int Seed(string text) => text.Aggregate(17, (sum, c) => (sum * 31 + c) & 0xFFFFFF);

    // PDF

    static byte[] Pdf(string[] lines, int seed)
    {
        static string Latin(string text) => new([.. text.Select(c => c < 127 ? c : c is '–' or '—' ? '-' : '?')]);
        var page = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{seed % 60 / 100.0:0.00} {0.3 + seed / 60 % 40 / 100.0:0.00} {0.45 + seed / 2400 % 40 / 100.0:0.00} rg 0 700 595 142 re f\n1 1 1 rg BT /F1 22 Tf 50 760 Td ({Escape(lines[0])}) Tj ET\n0.15 0.15 0.15 rg\n"));
        for (int i = 1; i < lines.Length; i++) page.Append(CultureInfo.InvariantCulture, $"BT /F1 13 Tf 50 {670 - i * 28} Td ({Escape(lines[i])}) Tj ET\n");
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {page.Length} >>\nstream\n{page}endstream", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        ];
        var file = new StringBuilder("%PDF-1.4\n");
        List<int> offsets = [];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int table = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) file.Append(CultureInfo.InvariantCulture, $"{offset:0000000000} 00000 n \n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(file.ToString());

        static string Escape(string text) => Latin(text).Replace(@"\", @"\\").Replace("(", @"\(").Replace(")", @"\)");
    }

    // Office files

    static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = Stamp;
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + content);
            }
        return stream.ToArray();
    }

    static string Types(string part, string type) => $"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>{(part.Length > 0 ? $"<Override PartName=\"{part}\" ContentType=\"{type}\"/>" : "")}";
    static string Relation(string type, string target) => $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"{target}\"/></Relationships>";

    static byte[] Docx(string title)
    {
        static string Paragraph(string text) => Letter.IsArabic(text)
            ? $"<w:p><w:pPr><w:bidi/></w:pPr><w:r><w:rPr><w:rtl/></w:rPr><w:t>{Notices.Escape(text)}</w:t></w:r></w:p>" : $"<w:p><w:r><w:t>{Notices.Escape(text)}</w:t></w:r></w:p>";
        string[] body = Letter.IsArabic(title) ? [title, "نسخة للمراجعة، وجميع الأسماء والأرقام خيالية.", "بلغ صافي الربح 184.6 مليون درهم في عام 2026."]
            : [title, "Working copy for review. All names and figures are fictional.", "Net profit for 2026 was AED 184.6 million."];
        return Zip(("[Content_Types].xml", Types("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml") + "</Types>"),
            ("_rels/.rels", Relation("officeDocument", "word/document.xml")),
            ("word/document.xml", $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{string.Concat(body.Select(Paragraph))}</w:body></w:document>"));
    }

    static byte[] Xlsx(int seed)
    {
        string[] rows = ["Revenue", "Cost of sales", "Gross profit", "Operating profit", "Net profit"];
        var cells = new StringBuilder("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>AED million</t></is></c><c r=\"B1\"><v>2026</v></c><c r=\"C1\"><v>2025</v></c></row>");
        for (int i = 0; i < rows.Length; i++)
            cells.Append(CultureInfo.InvariantCulture, $"<row r=\"{i + 2}\"><c r=\"A{i + 2}\" t=\"inlineStr\"><is><t>{rows[i]}</t></is></c><c r=\"B{i + 2}\"><v>{900 - i * 140 + seed % 90 + 0.4}</v></c><c r=\"C{i + 2}\"><v>{860 - i * 135 + seed % 70 + 0.1}</v></c></row>");
        return Zip(("[Content_Types].xml", Types("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml") + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>"),
            ("_rels/.rels", Relation("officeDocument", "xl/workbook.xml")),
            ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Figures\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", Relation("worksheet", "worksheets/sheet1.xml")),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>{cells}</sheetData></worksheet>"));
    }

    // Pictures

    /// <summary>The logo of the fictional Northline Reporting: a pale route climbing across a teal tile with rounded corners.</summary>
    public static byte[] Logo() => Png(72, 72, (x, y) =>
    {
        double cx = Math.Max(Math.Abs(x - 35.5) - 23.5, 0), cy = Math.Max(Math.Abs(y - 35.5) - 23.5, 0);
        if (cx * cx + cy * cy > 144) return (255, 255, 255, 0);
        double route = x < 26 ? 50 : x < 46 ? 50 - (x - 26) * 1.4 : 22;
        return x is > 12 and < 60 && Math.Abs(y - route) < 3.6 ? ((byte)244, (byte)250, (byte)248, (byte)255) : ((byte)(12 + y / 3), (byte)(92 + y / 2), (byte)(98 + y / 2), (byte)255);
    });

    /// <summary>The signature's divider: a thin upright line fading from teal to amber.</summary>
    public static byte[] Divider() => Png(3, 96, (_, y) => ((byte)(15 + y * 2.2), (byte)(118 + y * 0.45), (byte)(110 - y * 0.7), 255));

    public static byte[] Picture(int seed) => Png(240, 135, (x, y) =>
    {
        double wave = Math.Sin((x + seed % 100) / 19.0) * 14 + 78;
        return y > wave ? ((byte)(20 + seed % 50), (byte)(70 + (y - wave) * 0.8), (byte)(120 + y / 2), (byte)255) : ((byte)(225 - y), (byte)(205 - y / 2), (byte)(180 + seed / 7 % 50), (byte)255);
    });

    /// <summary>
    /// The picture beside a sender's mail, 96 px square, for the four of the practice world who have one. The newsletters carry a mark:
    /// three rising columns for ReportCraft Weekly, a slab letter T with its full stop for Type Notes. Priya and Jonas are figures of
    /// plain shapes, head and shoulders on a ground of one colour, and nobody's likeness.
    /// </summary>
    public static byte[] Portrait(string who) => who switch
    {
        "digest" => Drawn((x, y) => Box(x, y, .25, .52, .37, .75) || Box(x, y, .44, .39, .56, .75) ? (244, 246, 250) : Box(x, y, .63, .25, .75, .75) ? (240, 172, 62) : (30, 42, 74)),
        "typenotes" => Drawn((x, y) => Box(x, y, .24, .25, .76, .38) || Box(x, y, .44, .25, .56, .76) ? (40, 36, 32) : Box(x, y, .64, .65, .75, .76) ? (200, 62, 50) : (245, 238, 226)),
        "priya" => Drawn((x, y) => Round(x, y, .5, .44, .15, .16) ? (250, 236, 214) : Round(x, y, .5, .47, .23, .29) ? (58, 44, 84)
            : Round(x, y, .5, 1.08, .43, .37) ? (104, 72, 160) : (214, 204, 240)),
        "jonas" => Drawn((x, y) => Round(x, y, .5, .33, .17, .13) && y < .37 ? (150, 108, 66) : Round(x, y, .5, .43, .15, .17) ? (246, 228, 204)
            : Round(x, y, .5, 1.08, .43, .37) ? (36, 98, 94) : (192, 228, 216)),
        _ => throw new ArgumentOutOfRangeException(nameof(who), who, "Nobody of that name has a picture."),
    };
    static bool Box(double x, double y, double left, double top, double right, double bottom) => x >= left && x < right && y >= top && y < bottom;
    static bool Round(double x, double y, double cx, double cy, double rx, double ry) => (x - cx) * (x - cx) / (rx * rx) + (y - cy) * (y - cy) / (ry * ry) <= 1;
    /// <summary>A square picture from a rule that gives every point its colour. Each pixel is asked at sixteen points, so edges come out smooth.</summary>
    static byte[] Drawn(Func<double, double, (int R, int G, int B)> colour, int side = 96) => Png(side, side, (px, py) =>
    {
        int r = 0, g = 0, b = 0;
        for (int i = 0; i < 16; i++) { var c = colour((px + (i % 4 + .5) / 4) / side, (py + (i / 4 + .5) / 4) / side); r += c.R; g += c.G; b += c.B; }
        return ((byte)(r / 16), (byte)(g / 16), (byte)(b / 16), (byte)255);
    });

    static byte[] Png(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> colour)
    {
        using var pixels = new MemoryStream();
        using (var pack = new ZLibStream(pixels, CompressionLevel.Optimal, true))
            for (int y = 0; y < height; y++)
            {
                pack.WriteByte(0);
                for (int x = 0; x < width; x++) { var (r, g, b, a) = colour(x, y); pack.Write([r, g, b, a]); }
            }
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk("IHDR", [.. Big(width), .. Big(height), 8, 6, 0, 0, 0]);
        Chunk("IDAT", pixels.ToArray());
        Chunk("IEND", []);
        return file.ToArray();

        static byte[] Big(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        void Chunk(string type, byte[] data)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
            uint crc = 0xFFFFFFFF;
            foreach (byte b in body)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            file.Write(Big(data.Length));
            file.Write(body);
            file.Write(Big((int)~crc));
        }
    }

    // Outlook Rich Text

    /// <summary>A winmail.dat as classic Outlook writes it: native RTF inside TNEF, with one attached file.</summary>
    public static byte[] Winmail(string subject, string rtf, string fileName, byte[] file)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(0x223E9F78);
        w.Write((ushort)1);
        Attribute(1, 0x00089006, [0, 0, 1, 0]);
        Attribute(1, 0x00069007, [0xE4, 0x04, 0, 0, 0, 0, 0, 0]);
        Attribute(1, 0x00078008, Encoding.ASCII.GetBytes("IPM.Microsoft Mail.Note\0"));
        var text = Encoding.ASCII.GetBytes(rtf);
        // Compressed RTF has a form for text stored as it is, marked "MELA".
        byte[] stored = [.. BitConverter.GetBytes(text.Length + 12), .. BitConverter.GetBytes(text.Length), .. "MELA"u8, 0, 0, 0, 0, .. text];
        Attribute(1, 0x00069003, [.. BitConverter.GetBytes(2), .. Property(0x0037001F, Encoding.Unicode.GetBytes(subject + "\0")), .. Property(0x10090102, stored)]);
        Attribute(2, 0x00069002, [1, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0]);
        Attribute(2, 0x00018010, Encoding.ASCII.GetBytes(fileName + "\0"));
        Attribute(2, 0x0006800F, file);
        Attribute(2, 0x00069005, [.. BitConverter.GetBytes(1), .. Property(0x3707001F, Encoding.Unicode.GetBytes(fileName + "\0"))]);
        return stream.ToArray();

        static byte[] Property(uint tag, byte[] value) => [.. BitConverter.GetBytes(tag), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(value.Length), .. value, .. new byte[(4 - value.Length % 4) % 4]];
        void Attribute(byte level, uint tag, byte[] data)
        {
            w.Write(level);
            w.Write(tag);
            w.Write(data.Length);
            w.Write(data);
            w.Write((ushort)data.Aggregate(0u, (sum, b) => sum + b));
        }
    }
}
