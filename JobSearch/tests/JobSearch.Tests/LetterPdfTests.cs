using System.Text;
using JobSearch.Core;
using JobSearch.Core.Letters;

namespace JobSearch.Tests;

public class LetterPdfTests
{
    static readonly Profile Me = new() { Name = "Åsa Öberg", Email = "a@example.com", Phone = "+46 70 000 00 00", City = "Göteborg" };

    static string Text(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    [Fact]
    public void Makes_a_pdf_with_the_letter_and_my_name()
    {
        var pdf = Text(LetterPdf.Make("Hej,\n\nJag heter Åsa (och gillar C#).\n\nÅsa Öberg", Me));

        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.EndsWith("%%EOF\n", pdf);
        Assert.Contains("/BaseFont /Helvetica-Bold", pdf);
        Assert.Contains(@"(\305sa \326berg) Tj", pdf);          // Å and Ö in the font's own encoding
        Assert.Contains(@"\(och gillar C#\)", pdf);              // brackets are escaped
        Assert.Contains("/Count 1", pdf);
    }

    [Fact]
    public void The_cross_reference_table_points_at_every_object()
    {
        var pdf = Text(LetterPdf.Make("Hello,\n\nA short letter.\n\nTest", Me));
        int xref = int.Parse(pdf[(pdf.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        Assert.StartsWith("xref", pdf[xref..]);

        var entries = pdf[xref..].Split('\n').Skip(3).TakeWhile(l => l.EndsWith(" n ")).ToList();
        for (int i = 0; i < entries.Count; i++)
            Assert.StartsWith($"{i + 1} 0 obj", pdf[int.Parse(entries[i][..10])..]);
    }

    [Fact]
    public void A_long_letter_goes_onto_a_second_page()
    {
        var longLetter = string.Join("\n\n", Enumerable.Repeat("This sentence is here to fill the page with enough text to need more room. " +
            "It keeps going so each paragraph wraps over several lines on the page.", 30));

        Assert.Contains("/Count 2", Text(LetterPdf.Make(longLetter, Me)));
    }

    [Fact]
    public void Lines_wrap_inside_the_margins()
    {
        var lines = LetterPdf.Wrap(string.Join(" ", Enumerable.Repeat("ordet", 200)), 11, 451);

        Assert.True(lines.Count > 5);
        Assert.All(lines, l => Assert.True(LetterPdf.TextWidth(l, 11) <= 451));
    }

    [Theory]
    [InlineData(Language.Swedish, "Ericsson AB", "Åsa_Öberg_Personligt_brev_Ericsson_AB.pdf")]
    [InlineData(Language.English, "A/B: \"Tech\"", "Åsa_Öberg_Cover_letter_AB_Tech.pdf")]
    [InlineData(Language.English, null, "Åsa_Öberg_Cover_letter.pdf")]
    public void File_names_are_safe(Language lang, string? employer, string expected)
    {
        Assert.Equal(expected, LetterPdf.FileName(Me, employer, lang));
    }
}
