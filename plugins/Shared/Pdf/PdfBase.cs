using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

using Oadm.Server.Logging.Export;

namespace Oadm.Plugins.Shared;

/// <summary>
/// The look of OADM's table PDFs (the Logs page export's, with MigraDoc): A4 landscape, Roboto (<see cref="LogPdfFonts"/>),
/// a footer "Title · Server" with "Page 1 of 3", a title with head lines, and tables without grid lines with a shaded
/// header row that repeats on every page. Linked into the plugins that make PDFs.
/// </summary>
internal static class PdfBase
{
    public static readonly Color Text = new(0x20, 0x20, 0x20);
    public static readonly Color Secondary = new(0x6B, 0x6B, 0x6B);
    public static readonly Color Line = new(0xD9, 0xD9, 0xD9);
    public static readonly Color Surface = new(0xF2, 0xF2, 0xF2);

    /// <summary>Width of a page's text: A4 landscape (29.7 cm) less the margins.</summary>
    public static readonly Unit TableWidth = Unit.FromCentimeter(29.7 - 2 * 1.5);

    /// <summary>A new document with its info and the text and footer styles; installs the fonts.</summary>
    public static Document NewDocument(string title, string author, double fontSize)
    {
        LogPdfFonts.EnsureInstalled();
        var document = new Document();
        document.Info.Title = title;
        document.Info.Author = author;
        document.Info.Subject = "OADM " + title;
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = LogPdfFonts.Family;
        normal.Font.Size = fontSize;
        normal.Font.Color = Text;
        var footer = document.Styles[StyleNames.Footer]!;
        footer.Font.Size = 7.5;
        footer.Font.Color = Secondary;
        return document;
    }

    /// <summary>The page with its footer: <paramref name="footerLeft"/> left, the page number right.</summary>
    public static Section AddPages(Document document, string footerLeft)
    {
        ArgumentNullException.ThrowIfNull(document);
        var section = document.AddSection();
        var setup = document.DefaultPageSetup.Clone();
        // A4 landscape as a wide page (not Orientation.Landscape, which keeps a portrait page and rotates it in some viewers).
        setup.PageWidth = Unit.FromCentimeter(29.7);
        setup.PageHeight = Unit.FromCentimeter(21);
        setup.Orientation = Orientation.Portrait;
        setup.TopMargin = Unit.FromCentimeter(1.3);
        setup.BottomMargin = Unit.FromCentimeter(1.6);
        setup.LeftMargin = Unit.FromCentimeter(1.5);
        setup.RightMargin = Unit.FromCentimeter(1.5);
        setup.FooterDistance = Unit.FromCentimeter(0.7);
        section.PageSetup = setup;

        var foot = section.Footers.Primary.AddTable();
        foot.Borders.Visible = false;
        foot.AddColumn(TableWidth * 0.75);
        foot.AddColumn(TableWidth * 0.25);
        var row = foot.AddRow();
        row.Cells[0].AddParagraph(footerLeft);
        var pages = row.Cells[1].AddParagraph();
        pages.Format.Alignment = ParagraphAlignment.Right;
        pages.AddText("Page ");
        pages.AddPageField();
        pages.AddText(" of ");
        pages.AddNumPagesField();
        return section;
    }

    /// <summary>The title, the head lines under it in the secondary colour and some space.</summary>
    public static void AddTitle(Section section, string title, IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(lines);
        var heading = section.AddParagraph(title);
        heading.Format.Font.Size = 16;
        heading.Format.Font.Bold = true;
        heading.Format.SpaceAfter = Unit.FromPoint(4);
        foreach (var line in lines)
        {
            var p = section.AddParagraph(line);
            p.Format.Font.Color = Secondary;
            p.Format.Font.Size = 8.5;
        }

        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(6);
    }

    /// <summary>A table without grid lines with the columns of <paramref name="widths"/>.</summary>
    public static Table AddTable(Section section, IEnumerable<Unit> widths)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(widths);
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.LeftPadding = Unit.FromPoint(3);
        table.RightPadding = Unit.FromPoint(3);
        table.TopPadding = Unit.FromPoint(2);
        table.BottomPadding = Unit.FromPoint(2);
        foreach (var width in widths)
        {
            table.AddColumn(width);
        }

        return table;
    }

    /// <summary>The shaded header row, repeated on every page.</summary>
    public static Row AddHeaderRow(Table table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Shading.Color = Surface;
        header.Format.Font.Bold = true;
        return header;
    }

    /// <summary>A body row with a thin line under it.</summary>
    public static Row AddRow(Table table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var row = table.AddRow();
        row.Borders.Bottom.Color = Line;
        row.Borders.Bottom.Width = Unit.FromPoint(0.5);
        return row;
    }

    /// <summary>The PDF's bytes.</summary>
    public static byte[] Render(Document document, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Options.CompressContentStreams = true;
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, closeStream: false);
        return stream.ToArray();
    }
}
