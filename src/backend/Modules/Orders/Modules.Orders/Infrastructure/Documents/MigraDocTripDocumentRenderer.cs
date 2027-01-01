using System.Reflection;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using TravelBooking.Modules.Orders.Application;

namespace TravelBooking.Modules.Orders.Infrastructure.Documents;

/// <summary>
/// The travel documents as A4 PDF pages (ADR 0053), one section per booking. The only code that knows the PDF library. It
/// writes to memory only: no temporary file, no log.
/// </summary>
internal sealed class MigraDocTripDocumentRenderer : ITripDocumentRenderer
{
    private const string _brand = "Ahlan Trips";
    private static readonly Color _muted = Color.FromRgb(90, 96, 105);
    private static readonly Color _line = Color.FromRgb(215, 219, 224);

    public MigraDocTripDocumentRenderer() => FigtreeFontResolver.Register();

    public byte[] Render(TripDocumentModel document)
    {
        var pdf = new Document();
        pdf.Info.Title = "Travel documents"; // no name or reference in the file's properties
        pdf.Info.Author = _brand;
        var normal = pdf.Styles[StyleNames.Normal]!;
        normal.Font.Name = FigtreeFontResolver.Family;
        normal.Font.Size = 10;
        foreach (var page in document.Pages)
        {
            AddPage(pdf, page, document);
        }

        var renderer = new PdfDocumentRenderer { Document = pdf };
        renderer.RenderDocument();
        renderer.PdfDocument.Info.CreationDate = document.CreatedAt.UtcDateTime;
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    private static void AddPage(Document pdf, TripPage page, TripDocumentModel document)
    {
        var section = pdf.AddSection();
        section.PageSetup = pdf.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(2);
        section.PageSetup.TopMargin = Unit.FromCentimeter(2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(4);

        var brand = section.AddParagraph(_brand);
        brand.Format.Font.Bold = true;
        brand.Format.Font.Color = _muted;
        var title = section.AddParagraph(page.Title);
        title.Format.Font.Size = 22;
        title.Format.Font.Bold = true;
        title.Format.SpaceAfter = Unit.FromPoint(12);

        section.AddParagraph(page.ReferenceLabel).Format.Font.Color = _muted;
        var reference = section.AddParagraph(page.Reference);
        reference.Format.Font.Size = 18;
        reference.Format.Font.Bold = true;

        Heading(section, page.TravellersLabel);
        foreach (var traveller in page.Travellers)
        {
            section.AddParagraph(traveller);
        }

        if (page.Segments.Count > 0)
        {
            Heading(section, page.Segments.Count == 1 ? "Flight" : "Flights");
            var flights = Table(section, 4.6, 6.2, 6.2);
            Row(flights, bold: true, "Flight", "Departs", "Arrives").HeadingFormat = true;
            foreach (var segment in page.Segments)
            {
                Row(flights, bold: false, segment.Flight, $"{segment.From}\n{segment.Departure}", $"{segment.To}\n{segment.Arrival}");
            }
        }

        Heading(section, "Details");
        var facts = Table(section, 4.6, 12.4);
        foreach (var fact in page.Facts)
        {
            Row(facts, bold: false, fact.Label, fact.Value).Cells[0].Format.Font.Color = _muted;
        }

        var note = section.AddParagraph(page.Note);
        note.Format.SpaceBefore = Unit.FromPoint(14);

        var footer = section.Footers.Primary;
        foreach (var line in (string[])[$"Order {document.OrderId}", .. document.Issuer])
        {
            var paragraph = footer.AddParagraph(line);
            paragraph.Format.Font.Size = 8;
            paragraph.Format.Font.Color = _muted;
        }
    }

    private static void Heading(Section section, string text)
    {
        var heading = section.AddParagraph(text);
        heading.Format.Font.Size = 13;
        heading.Format.Font.Bold = true;
        heading.Format.SpaceBefore = Unit.FromPoint(16);
        heading.Format.SpaceAfter = Unit.FromPoint(4);
        heading.Format.KeepWithNext = true;
    }

    private static Table Table(Section section, params double[] widths)
    {
        var table = section.AddTable();
        table.Borders.Bottom.Color = _line;
        table.Borders.Bottom.Width = 0.5;
        table.TopPadding = table.BottomPadding = Unit.FromPoint(4);
        foreach (var width in widths)
        {
            table.AddColumn(Unit.FromCentimeter(width));
        }

        return table;
    }

    private static Row Row(Table table, bool bold, params string[] cells)
    {
        var row = table.AddRow();
        row.Format.Font.Bold = bold;
        for (var i = 0; i < cells.Length; i++)
        {
            var lines = cells[i].Split('\n');
            for (var line = 0; line < lines.Length; line++)
            {
                var paragraph = row.Cells[i].AddParagraph(lines[line]);
                paragraph.Format.Font.Bold = bold || (lines.Length > 1 && line == 0);
            }
        }

        return row;
    }
}

/// <summary>
/// Figtree (SIL OFL 1.1, Fonts/OFL.txt), embedded, so a document looks the same on every host and never depends on the
/// fonts installed there. The library takes one resolver per process, set before its first use.
/// </summary>
internal sealed class FigtreeFontResolver : IFontResolver
{
    public const string Family = "Figtree";
    private const string _regular = "Figtree-Regular";
    private const string _bold = "Figtree-Bold";
    private static readonly Lock _gate = new();

    public static void Register()
    {
        lock (_gate)
        {
            if (GlobalFontSettings.FontResolver is not FigtreeFontResolver)
            {
                GlobalFontSettings.FontResolver = new FigtreeFontResolver();
            }
        }
    }

    // Any family maps to Figtree: the library also asks for its own defaults (for example, for error text).
    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? _bold : _regular);

    public byte[] GetFont(string faceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"{faceName}.ttf")
            ?? throw new InvalidOperationException($"The embedded font {faceName} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
