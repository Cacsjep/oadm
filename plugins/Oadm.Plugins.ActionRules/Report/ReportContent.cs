using System.Globalization;

using Oadm.Plugins.ActionRules.Rules;
using Oadm.Sdk.Devices;

namespace Oadm.Plugins.ActionRules.Report;

/// <summary>A setting of an action or recipient as the report shows it. A password is only "set" or "empty".</summary>
internal sealed record ReportSetting(string Label, string Value);

/// <summary>A device that has a rule.</summary>
internal sealed record ReportDevice(string Name, string Address, string Serial);

/// <summary>One rule that is on, equal rules of several devices once.</summary>
internal sealed record ReportRule(
    string Name,
    IReadOnlyList<string> When,
    IReadOnlyList<string> Conditions,
    string Action,
    IReadOnlyList<ReportSetting> Settings,
    int DeviceCount,
    IReadOnlyList<ReportDevice> Devices);

/// <summary>A recipient a listed rule sends to.</summary>
internal sealed record ReportRecipient(string Name, string Kind, IReadOnlyList<ReportSetting> Settings, int DeviceCount);

/// <summary>A schedule a listed rule uses.</summary>
internal sealed record ReportSchedule(string Name, string When, int DeviceCount);

/// <summary>
/// What the PDF report says (docs/spec/bundled-plugins.md "Action Rule Editor"), built only from the page's views of the last
/// read: the rules that are on, grouped like the Rules tab's "What it does", and the recipients and schedules they use. Off
/// rules, devices that were not read and passwords are never in it.
/// </summary>
internal sealed record ReportContent(
    int Devices,
    int RuleCount,
    IReadOnlyList<ReportRule> Rules,
    IReadOnlyList<ReportRecipient> Recipients,
    IReadOnlyList<ReportSchedule> Schedules)
{
    /// <summary>Rules listed at most; more are only counted.</summary>
    public const int MaxRules = 500;

    /// <summary>Device rows of all rules together at most; more are only counted.</summary>
    public const int MaxDeviceRows = 10_000;

    public int MoreRules => RuleCount - Rules.Count;

    /// <param name="rows">The rows of the chosen devices that were read.</param>
    /// <param name="devices">The caller's devices by id (name and serial number).</param>
    /// <param name="recipientTemplate">The recipient kind of an action on a device, or null when it sends to none.</param>
    public static ReportContent Build(
        IReadOnlyList<DeviceRulesRow> rows,
        IReadOnlyDictionary<Guid, IDeviceInfo> devices,
        Func<DeviceRulesRow, string, string?> recipientTemplate,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(recipientTemplate);

        var on = new List<DeviceRulesRow>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var rules = row.Rules.Where(r => r.Enabled).ToList();
            var recipients = new HashSet<RecipientView>();
            var schedules = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in rules)
            {
                if (row.Recipients.Count > 0 && recipientTemplate(row, rule.Template) is { } kind)
                {
                    foreach (var recipient in row.Recipients.Where(r => r.Template == kind && SendsTo(rule, r)))
                    {
                        recipients.Add(recipient);
                    }
                }

                foreach (var filter in rule.Conditions.Prepend(rule.StartEvent).OfType<Oadm.Plugins.ActionEngine.EventFilter>())
                {
                    if (RuleText.ScheduleId(filter) is { } id)
                    {
                        schedules.Add(id);
                    }
                }
            }

            on.Add(row with
            {
                Rules = rules,
                Recipients = [.. row.Recipients.Where(recipients.Contains)],
                Schedules = [.. row.Schedules.Where(s => schedules.Contains(s.Id))],
            });
        }

        var groups = RuleGrouping.Build(on, RuleGroupBy.WhatItDoes);
        var left = MaxDeviceRows;
        var listed = new List<ReportRule>(Math.Min(groups.Count, MaxRules));
        foreach (var group in groups.Take(MaxRules))
        {
            ct.ThrowIfCancellationRequested();
            var members = group.Members.DistinctBy(m => m.Device.DeviceId).ToList();
            var shown = members
                .OrderBy(m => m.Device.Address, StringComparer.OrdinalIgnoreCase)
                .Take(left)
                .Select(m => DeviceOf(m.Device, devices))
                .ToList();
            left -= shown.Count;
            listed.Add(RuleOf(group, members.Count, shown, recipientTemplate));
        }

        return new ReportContent(
            on.Count,
            groups.Count,
            listed,
            [.. PresetGrouping.Recipients(on).Select(RecipientOf)],
            [.. PresetGrouping.Schedules(on).Select(g => new ReportSchedule(g.Name, g.WhenText, g.DeviceCount))]);
    }

    /// <summary>A rule copies its recipient's settings: it sends to the recipient whose settings (but passwords) it has.</summary>
    private static bool SendsTo(RuleView rule, RecipientView recipient) =>
        recipient.Parameters.Where(p => !RuleText.IsSecret(p.Name)).All(p => rule.Get(p.Name) == p.Value);

    private static ReportDevice DeviceOf(DeviceRulesRow row, IReadOnlyDictionary<Guid, IDeviceInfo> devices) =>
        devices.TryGetValue(row.DeviceId, out var device)
            ? new ReportDevice(device.HostName ?? string.Empty, row.Address, device.Serial)
            : new ReportDevice(string.Empty, row.Address, string.Empty);

    private static ReportRule RuleOf(RuleGroup group, int deviceCount, IReadOnlyList<ReportDevice> devices, Func<DeviceRulesRow, string, string?> recipientTemplate)
    {
        var (device, rule) = group.Members[0];
        string Describe(Oadm.Plugins.ActionEngine.EventFilter f) => RuleText.Describe(f, device.TopicNames, device.ScheduleNames);
        var when = new List<string>
        {
            rule.StartEvent is { } start ? Describe(start) : rule.Conditions.Count > 0 ? "While the conditions hold" : "No event",
        };
        if (rule.Timeout is { } timeout)
        {
            when.Add("Wait " + RuleText.TimeoutText(timeout));
        }

        var kind = recipientTemplate(device, rule.Template);
        var byName = group.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var settings = new List<ReportSetting>();
        foreach (var name in ActionCatalog.Order(rule.Template, kind, byName.Keys))
        {
            var field = ActionCatalog.Field(rule.Template, kind, name);
            if (field.Kind != FieldKinds.Hidden)
            {
                var set = byName[name].IsSecret ? group.Members.Count(m => m.Rule.StoredSecrets.Contains(name)) : 0;
                settings.Add(new ReportSetting(field.Label ?? name, ValueText(field, byName[name], set, group.Members.Count)));
            }
        }

        return new ReportRule(
            group.NamesText,
            when,
            rule.Conditions.Count == 0 ? ["No conditions"] : [.. rule.Conditions.Select(Describe)],
            ActionNames.Of(rule.Template),
            settings,
            deviceCount,
            devices);
    }

    private static ReportRecipient RecipientOf(RecipientGroup group)
    {
        var byName = group.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var settings = new List<ReportSetting>();
        foreach (var name in ActionCatalog.Order(string.Empty, group.Template, byName.Keys))
        {
            var field = ActionCatalog.RecipientField(group.Template, name);
            if (field.Kind != FieldKinds.Hidden)
            {
                var set = byName[name].IsSecret ? group.Members.Count(m => m.Recipient.StoredSecrets.Contains(name)) : 0;
                settings.Add(new ReportSetting(field.Label ?? name, ValueText(field, byName[name], set, group.Members.Count)));
            }
        }

        return new ReportRecipient(group.Name, group.KindText, settings, group.DeviceCount);
    }

    /// <summary>A secret is never written, only whether it has a value; a login inside an address stays hidden.</summary>
    private static string ValueText(CatalogField field, ParameterSummary parameter, int set, int members)
    {
        if (parameter.IsSecret || RuleText.IsSecret(parameter.Name))
        {
            return set == 0 ? "Empty" : set == members ? "Set" : "Set on some devices";
        }

        if (parameter.Value is not { } value)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{parameter.Values:N0} values");
        }

        if (value.Length == 0)
        {
            return "(empty)";
        }

        if (field.Kind == FieldKinds.Bool && (value == field.TrueValue || value == field.FalseValue))
        {
            return value == field.TrueValue ? "Yes" : "No";
        }

        return field.Choices?.FirstOrDefault(c => c.Value == value)?.Label ?? RuleText.HideLogin(value);
    }
}
