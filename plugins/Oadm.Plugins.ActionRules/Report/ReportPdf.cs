using System.Globalization;
using System.Text;

using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;

using Oadm.Plugins.Shared;

namespace Oadm.Plugins.ActionRules.Report;

/// <summary>The head of the report: who made it, on which server and when (in the user's time).</summary>
internal sealed record ReportHead(string ServerName, string CreatedBy, DateTimeOffset CreatedAt);

/// <summary>
/// The PDF of a <see cref="ReportContent"/> with the look of OADM's table PDFs (<see cref="PdfBase"/>): per rule three shaded
/// boxes When, If and Then, the action's settings and the devices; then the recipients and the schedules.
/// </summary>
internal static class ReportPdf
{
    public const string Title = "Action rules";

    /// <summary>The longest word a cell can wrap; longer ones (addresses, keys) are broken.</summary>
    private const int MaxWord = 80;

    private static readonly Unit Gap = Unit.FromCentimeter(0.25);

    public static byte[] Render(ReportContent content, ReportHead head, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(head);
        var document = PdfBase.NewDocument(Title, head.CreatedBy, 8);
        var section = PdfBase.AddPages(document, Title + " · " + head.ServerName);
        PdfBase.AddTitle(section, Title,
        [
            head.CreatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + (head.CreatedAt.Offset == TimeSpan.Zero ? " UTC" : string.Empty),
            Count(content.Devices, "device") + " · " + Count(content.RuleCount, "rule"),
        ]);

        if (content.Rules.Count == 0)
        {
            section.AddParagraph("No rules are on.");
        }

        foreach (var rule in content.Rules)
        {
            ct.ThrowIfCancellationRequested();
            AddRule(section, rule, ct);
        }

        if (content.MoreRules > 0)
        {
            AddNote(section, Count(content.MoreRules, "more rule") + " not listed.");
        }

        AddRecipients(section, content.Recipients, ct);
        AddSchedules(section, content.Schedules, ct);
        return PdfBase.Render(document, ct);
    }

    /// <summary>"1 device", "12,000 devices".</summary>
    public static string Count(int count, string what) =>
        count == 1 ? "1 " + what : string.Create(CultureInfo.InvariantCulture, $"{count:N0} {what}s");

    private static void AddRule(Section section, ReportRule rule, CancellationToken ct)
    {
        AddHeading(section, rule.Name + " · " + Count(rule.DeviceCount, "device"), 11);

        var width = Unit.FromPoint((PdfBase.TableWidth.Point - 2 * Gap.Point) / 3);
        var boxes = PdfBase.AddTable(section, [width, Gap, width, Gap, width]);
        boxes.LeftPadding = Unit.FromPoint(6);
        boxes.RightPadding = Unit.FromPoint(6);
        boxes.TopPadding = Unit.FromPoint(4);
        boxes.BottomPadding = Unit.FromPoint(4);
        var row = boxes.AddRow();
        AddBox(row.Cells[0], "When", rule.When);
        AddBox(row.Cells[2], "If", rule.Conditions);
        AddBox(row.Cells[4], "Then", [rule.Action]);
        AddSpace(section);

        if (rule.Settings.Count > 0)
        {
            var settings = PdfBase.AddTable(section, [Share(0.25), Share(0.55)]);
            AddHeader(settings, "Setting", "Value");
            foreach (var setting in rule.Settings)
            {
                AddCells(settings, setting.Label, setting.Value);
            }

            AddSpace(section);
        }

        var devices = PdfBase.AddTable(section, [Share(0.45), Share(0.3), Share(0.25)]);
        AddHeader(devices, "Name", "Address", "Serial number");
        for (var i = 0; i < rule.Devices.Count; i++)
        {
            if ((i & 127) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            var device = rule.Devices[i];
            AddCells(devices, device.Name, device.Address, device.Serial);
        }

        if (rule.DeviceCount > rule.Devices.Count)
        {
            AddNote(section, Count(rule.DeviceCount - rule.Devices.Count, "more device") + " not listed.");
        }
    }

    private static void AddRecipients(Section section, IReadOnlyList<ReportRecipient> recipients, CancellationToken ct)
    {
        AddHeading(section, "Recipients", 13);
        if (recipients.Count == 0)
        {
            section.AddParagraph("None.");
            return;
        }

        var table = PdfBase.AddTable(section, [Share(0.2), Share(0.12), Share(0.56), Share(0.12)]);
        AddHeader(table, "Name", "Kind", "Settings", "Devices");
        table.Rows[0].Cells[3].Format.Alignment = ParagraphAlignment.Right;
        foreach (var recipient in recipients)
        {
            ct.ThrowIfCancellationRequested();
            var row = PdfBase.AddRow(table);
            row.Cells[0].AddParagraph(Wrap(recipient.Name));
            row.Cells[1].AddParagraph(recipient.Kind);
            foreach (var setting in recipient.Settings)
            {
                row.Cells[2].AddParagraph(Wrap(setting.Label + ": " + setting.Value));
            }

            var count = row.Cells[3].AddParagraph(recipient.DeviceCount.ToString("N0", CultureInfo.InvariantCulture));
            count.Format.Alignment = ParagraphAlignment.Right;
        }
    }

    private static void AddSchedules(Section section, IReadOnlyList<ReportSchedule> schedules, CancellationToken ct)
    {
        AddHeading(section, "Schedules", 13);
        if (schedules.Count == 0)
        {
            section.AddParagraph("None.");
            return;
        }

        var table = PdfBase.AddTable(section, [Share(0.25), Share(0.63), Share(0.12)]);
        AddHeader(table, "Name", "When", "Devices");
        table.Rows[0].Cells[2].Format.Alignment = ParagraphAlignment.Right;
        foreach (var schedule in schedules)
        {
            ct.ThrowIfCancellationRequested();
            var row = PdfBase.AddRow(table);
            row.Cells[0].AddParagraph(Wrap(schedule.Name));
            row.Cells[1].AddParagraph(Wrap(schedule.When));
            var count = row.Cells[2].AddParagraph(schedule.DeviceCount.ToString("N0", CultureInfo.InvariantCulture));
            count.Format.Alignment = ParagraphAlignment.Right;
        }
    }

    private static void AddHeading(Section section, string text, double size)
    {
        var heading = section.AddParagraph(Wrap(text));
        heading.Format.Font.Size = size;
        heading.Format.Font.Bold = true;
        heading.Format.SpaceBefore = Unit.FromPoint(12);
        heading.Format.SpaceAfter = Unit.FromPoint(5);
        heading.Format.KeepWithNext = true;
    }

    private static void AddBox(Cell cell, string label, IReadOnlyList<string> lines)
    {
        cell.Shading.Color = PdfBase.Surface;
        var title = cell.AddParagraph(label);
        title.Format.Font.Bold = true;
        title.Format.Font.Color = PdfBase.Secondary;
        foreach (var line in lines)
        {
            cell.AddParagraph(Wrap(line));
        }
    }

    private static void AddHeader(Table table, params string[] names)
    {
        var header = PdfBase.AddHeaderRow(table);
        for (var i = 0; i < names.Length; i++)
        {
            header.Cells[i].AddParagraph(names[i]);
        }
    }

    private static void AddCells(Table table, params string[] texts)
    {
        var row = PdfBase.AddRow(table);
        for (var i = 0; i < texts.Length; i++)
        {
            row.Cells[i].AddParagraph(Wrap(texts[i]));
        }
    }

    private static Unit Share(double part) => Unit.FromPoint(PdfBase.TableWidth.Point * part);

    /// <summary>A little room, also so that two tables stay two tables.</summary>
    private static void AddSpace(Section section)
    {
        var space = section.AddParagraph();
        space.Format.Font.Size = 3;
        space.Format.SpaceAfter = Unit.FromPoint(3);
    }

    private static void AddNote(Section section, string text)
    {
        var note = section.AddParagraph(text);
        note.Format.Font.Color = PdfBase.Secondary;
        note.Format.SpaceBefore = Unit.FromPoint(3);
    }

    /// <summary>Breaks words too long for a cell (MigraDoc only wraps at spaces).</summary>
    private static string Wrap(string text)
    {
        var run = 0;
        StringBuilder? broken = null;
        for (var i = 0; i < text.Length; i++)
        {
            run = char.IsWhiteSpace(text[i]) ? 0 : run + 1;
            if (run > MaxWord)
            {
                broken ??= new StringBuilder(text, 0, i, text.Length + 8);
                broken.Append(' ');
                run = 1;
            }

            broken?.Append(text[i]);
        }

        return broken?.ToString() ?? text;
    }
}
