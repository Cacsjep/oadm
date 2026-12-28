using System.Globalization;

using Oadm.Plugins.ActionRules.Report;
using Oadm.Plugins.ActionRules.Tools;
using Oadm.Plugins.Shared;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.ActionRules;

/// <summary>
/// The PDF report of the action rules (<see cref="ActionRulesMethods.Report"/>): made from the caller's table of the last read,
/// only of the caller's devices; no device is asked.
/// </summary>
public sealed partial class ActionRulesPlugin
{
    internal const string ReadFirst = "Read the devices first.";

    public Task<PluginDownload> OpenDownloadAsync(string method, string? payloadJson, CancellationToken ct) =>
        OpenDownloadAsync(new ContextCall(_ctx ?? throw new InvalidOperationException(NotRunning)), method, payloadJson, ct);

    public async Task<PluginDownload> OpenDownloadAsync(ICallContext caller, string method, string? payloadJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (method != ActionRulesMethods.Report)
        {
            throw new NotSupportedException($"Unknown download '{method}'.");
        }

        var request = string.IsNullOrWhiteSpace(payloadJson) ? new ReportRequest(null) : ActionRulesJson.Deserialize<ReportRequest>(payloadJson);
        var content = await ReportContentAsync(caller, request.DeviceIds, ct).ConfigureAwait(false);
        var offset = TimeSpan.FromMinutes(Math.Clamp(request.UtcOffsetMinutes ?? 0, -14 * 60, 14 * 60));
        var head = new ReportHead(Environment.MachineName, caller.UserName, _options.Time.GetUtcNow().ToOffset(offset));
        var pdf = await Task.Run(() => ReportPdf.Render(content, head, ct), ct).ConfigureAwait(false);
        var name = string.Create(CultureInfo.InvariantCulture, $"action-rules-{head.CreatedAt:yyyy-MM-dd}.pdf");
        return new PluginDownload(new MemoryStream(pdf, writable: false), name, pdf.Length)
        {
            AuditDetail = $"Exported action rules report ({ReportPdf.Count(content.RuleCount, "rule")}, {ReportPdf.Count(content.Devices, "device")})",
        };
    }

    /// <summary>
    /// The report's content for the caller: a chosen device outside the caller's view refuses the whole request; devices
    /// that were not read are left out, and with none read there is no report.
    /// </summary>
    internal async Task<ReportContent> ReportContentAsync(ICallContext caller, IReadOnlyList<Guid>? deviceIds, CancellationToken ct)
    {
        var rows = await ReportRowsAsync(caller, deviceIds, ct).ConfigureAwait(false);
        var devices = (await caller.Devices.ListAsync(ct).ConfigureAwait(false)).ToDictionary(d => d.Id);
        return await Task.Run(() => ReportContent.Build(rows, devices, (row, template) => TemplateSetOf(row.TemplateSetId)?.Action(template)?.RecipientTemplate, ct), ct).ConfigureAwait(false);
    }

    private async Task<List<DeviceRulesRow>> ReportRowsAsync(ICallContext caller, IReadOnlyList<Guid>? deviceIds, CancellationToken ct)
    {
        HashSet<Guid>? chosen = null;
        if (deviceIds is not null)
        {
            var ids = DeviceIds(deviceIds);
            await CallDevices.RequireAsync(caller, ids, ct).ConfigureAwait(false);
            chosen = [.. ids];
        }

        var state = await StateAsync(caller, ct).ConfigureAwait(false);
        var rows = state.Rows.Where(r => r.State == RowStates.Ok && (chosen is null || chosen.Contains(r.DeviceId))).ToList();
        return rows.Count > 0 ? rows : throw new InvalidOperationException(ReadFirst);
    }

    /// <summary>The tool: the report as a file the caller fetches. A device filter that matches every device means all read.</summary>
    private async Task<string> ReportToolAsync(ICallContext caller, string? payloadJson, CancellationToken ct)
    {
        var chosen = PluginToolDevices.Of(payloadJson);
        if (chosen.Total == 0)
        {
            return PluginToolErrors.Answer([new("filter", "No device matches.")]);
        }

        var all = chosen.Total >= (await caller.Devices.ListAsync(ct).ConfigureAwait(false)).Count;
        IReadOnlyList<Guid>? ids = all ? null : chosen.Ids;
        var content = await ReportContentAsync(caller, ids, ct).ConfigureAwait(false);
        return ActionRuleTools.ReportAnswerOf(content, ids, all ? 0 : chosen.Left, _options.Time.GetUtcNow());
    }
}
