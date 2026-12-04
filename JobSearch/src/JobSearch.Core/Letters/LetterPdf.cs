using System.Globalization;
using System.Text;

namespace JobSearch.Core.Letters;

/// <summary>
/// Turns a cover letter into a simple one- or two-page PDF: my name and
/// contact line at the top, then the letter. Written by hand with the
/// built-in Helvetica font, so it needs no library and no fonts on disk.
/// </summary>
public static class LetterPdf
{
    const double PageWidth = 595, PageHeight = 842, Margin = 72;   // A4, one-inch margins
    const double BodySize = 11, Leading = 16;

    // Helvetica widths per 1000 units for characters 32 to 126, from the font's metrics.
    static readonly int[] Widths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    /// <summary>The PDF bytes for a letter.</summary>
    public static byte[] Make(string letter, Profile me)
    {
        var contact = string.Join("  ·  ", new[] { me.Email, me.Phone, me.City }.Where(s => !string.IsNullOrWhiteSpace(s)));
        double width = PageWidth - 2 * Margin;

        // Lay out every line first, then cut into pages. Gap is the space above a line.
        var lines = new List<(string Text, string Font, double Size, double Gap)>();
        if (!string.IsNullOrWhiteSpace(me.Name)) lines.Add((me.Name, "F2", 16, 22));
        if (contact.Length > 0) lines.Add((contact, "F1", 10, 20));
        foreach (var paragraph in Plain(letter).Replace("\r", "").Split('\n'))
        {
            if (paragraph.Trim().Length == 0) { lines.Add(("", "F1", BodySize, Leading * 0.6)); continue; }
            foreach (var l in Wrap(paragraph.Trim(), BodySize, width))
                lines.Add((l, "F1", BodySize, lines.Count > 0 && lines.All(x => x.Font == "F2" || x.Size == 10) ? 36 : Leading));
        }

        var pages = new List<StringBuilder>();
        StringBuilder? page = null;
        double y = 0;
        foreach (var (text, font, size, gap) in lines)
        {
            if (page is null || y - gap < Margin)
            {
                page = new StringBuilder();
                pages.Add(page);
                y = PageHeight - Margin;
            }
            else y -= gap;
            if (text.Length > 0)
                page.Append(CultureInfo.InvariantCulture, $"BT /{font} {size} Tf {Margin} {y:0.##} Td ({Escape(text)}) Tj ET\n");
        }
        return Build(pages.Select(p => p.ToString()).ToList());
    }

    /// <summary>Breaks a paragraph into lines that fit the width.</summary>
    public static List<string> Wrap(string paragraph, double size, double width)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var test = line.Length == 0 ? word : line + " " + word;
            if (TextWidth(test, size) <= width || line.Length == 0) line = test;
            else { lines.Add(line); line = word; }
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    public static double TextWidth(string text, double size) =>
        text.Sum(c => c switch
        {
            >= ' ' and <= '~' => Widths[c - 32],
            'å' or 'ä' or 'ö' or 'é' or 'ü' => 556,
            'Å' or 'Ä' => 667,
            'Ö' or 'Ü' => 778,
            'É' => 667,
            _ => 556,
        }) * size / 1000;

    // The built-in font covers Latin-1. Curly quotes and dashes become plain ones.
    static string Plain(string s) => s
        .Replace('’', '\'').Replace('‘', '\'').Replace('“', '"').Replace('”', '"')
        .Replace("—", ", ").Replace('–', '-').Replace(' ', ' ').Replace("…", "...");

    static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c == '·') sb.Append("\\267");
            else if (c > 255) sb.Append('?');
            else if (c > 126) sb.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    static byte[] Build(List<string> pageContents)
    {
        // Objects: 1 catalog, 2 pages, 3 Helvetica, 4 Helvetica-Bold, then a page and its content per page.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "", // pages, filled in below
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        };
        var kids = new List<string>();
        foreach (var content in pageContents)
        {
            int pageNo = objects.Count + 1;
            kids.Add($"{pageNo} 0 R");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth} {PageHeight}] " +
                        $"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {pageNo + 1} 0 R >>");
            objects.Add($"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(" ", kids)}] /Count {kids.Count} >>";

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var (obj, i) in objects.Select((o, i) => (o, i)))
        {
            offsets.Add(Encoding.Latin1.GetByteCount(pdf.ToString()));
            pdf.Append($"{i + 1} 0 obj\n{obj}\nendobj\n");
        }
        int xref = Encoding.Latin1.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append($"{o:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    /// <summary>A file name like Abdalla_Nasreldin_Personligt_brev_Ericsson.pdf.</summary>
    public static string FileName(Profile me, string? employer, Language language)
    {
        var kind = language == Language.Swedish ? "Personligt brev" : "Cover letter";
        var parts = new[] { me.Name, kind, employer }.Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => new string(s!.Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Trim().Replace(' ', '_'))
            .Where(s => s.Length > 0);
        var name = string.Join("_", parts);
        return (name.Length > 100 ? name[..100] : name) + ".pdf";
    }
}
