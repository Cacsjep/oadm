using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;

using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Tools;

/// <summary>
/// The loan tabs as tools (docs/spec/development-center.md "MCP"), each with the rights of its page method ("Loan devices"):
/// <c>oadm_loan_products</c> (the products, filters, pages), <c>oadm_loans_list</c> (the caller's loans, never a password),
/// <c>oadm_loans_create</c> and <c>oadm_loans_return</c> as preview then run. Everything goes to Axis with the caller's own
/// MyAxis sign-in. Developer Mode runs through the task tools (<c>oadm.developer-mode</c>).
/// </summary>
internal static class LoanTools
{
    public const string UseLoanId = "Use a loan id from oadm_loans_list.";
    public const string UseProductIds = "Use 1 to 20 product ids from oadm_loan_products.";

    public static PluginPageTools<AppManagementPlugin> Set { get; } = new PluginPageTools<AppManagementPlugin>(AppTools.Json)
        .Read<ProductsArgs, ProductsAnswer>(
            new("products", "Loan products", "Lists the products of the AXIS Virtual Loan Tool with your MyAxis sign-in: model, type, AXIS OS versions to choose, platform and availability. Filter by text, type, AXIS OS or only available ones.")
            {
                Area = "loan",
                Paged = true,
            },
            AppManagementMethods.LoanProducts,
            ProductsAsync)
        .Read<LoansArgs, LoansAnswer>(
            new("list", "My loans", "Lists your loans of the AXIS Virtual Loan Tool: status, start, end, address, user name, whether the camera is in OADM and Developer Mode. Never a password.")
            {
                Area = "loans",
            },
            AppManagementMethods.Loans,
            LoansAsync)
        .Change<CreateArgs, CreatePlan, CreateAnswer>(
            new("create", "Loan devices", "Loans products of the AXIS Virtual Loan Tool, one loan per product, for 2 hours, 24 hours or a number of hours or days, now or later. Ready cameras are added to OADM with the tag Virtual Loan; on AXIS OS 13 Developer Mode is turned on unless developer_mode is false.")
            {
                Area = "loans",
            },
            AppManagementMethods.LoanCreate,
            CheckCreateAsync,
            RunCreateAsync)
        .Change<ReturnArgs, ReturnPlan, ReturnAnswer>(
            new("return", "Return a loan", "Returns one of your loans early; its camera is removed from OADM.")
            {
                Area = "loans",
                Destructive = true,
            },
            AppManagementMethods.LoanReturn,
            CheckReturnAsync,
            RunReturnAsync);

    private static async Task<ProductsAnswer> ProductsAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<ProductsArgs> input, CancellationToken ct)
    {
        var reply = await plugin.RunningLoans.ProductsAsync(caller, new LoanProductsRequest(), ct).ConfigureAwait(false);
        if (reply.Message is { } message)
        {
            throw new InvalidOperationException(message);
        }

        var args = input.Args;
        var now = plugin.Time.GetUtcNow();
        var rows = reply.Products
            .Where(p => (!args.OnlyAvailable || p.Available)
                && (args.Text is not { Length: > 0 } text || p.Model.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Type.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Platform.Contains(text, StringComparison.OrdinalIgnoreCase))
                && (args.Type is not { Length: > 0 } type || string.Equals(p.Type, type, StringComparison.OrdinalIgnoreCase))
                && (args.AxisOs is not { Length: > 0 } os || p.AxisOsVersions.Any(v => v.StartsWith(os, StringComparison.Ordinal)) || p.AxisOs.StartsWith(os, StringComparison.Ordinal)))
            .Select(p => (Key: p.Id.ToString("D10", CultureInfo.InvariantCulture), Product: p))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
        var (page, more) = input.Page.Take(rows.Where(r => input.Page.Includes(r.Key)).Select(r => new ProductRow(
            r.Product.Id, LoanTexts.Model(r.Product.Model), r.Product.Type, r.Product.AxisOs, [.. r.Product.AxisOsVersions.Take(20)], r.Product.Platform, r.Product.Architecture,
            r.Product.Resolution, r.Product.SdCard, r.Product.AudioIn, r.Product.ReleaseYear, r.Product.Available,
            LoanTexts.Availability(r.Product.Available, r.Product.AvailableAt, now), DeveloperMode.IsAvailableOn(r.Product.AxisOs))), AppTools.Json);
        return new ProductsAnswer(rows.Count, page, more && page.Count > 0 ? page[^1].Id.ToString("D10", CultureInfo.InvariantCulture) : null);
    }

    private static async Task<LoansAnswer> LoansAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<LoansArgs> input, CancellationToken ct)
    {
        var reply = await plugin.RunningLoans.LoansAsync(caller, ct).ConfigureAwait(false);
        var now = plugin.Time.GetUtcNow();
        return new LoansAnswer(reply.Message, [.. reply.Loans.Select(l => new LoanAnswer(
            l.Id, l.Model, l.AxisOs, LoanTexts.StatusText(l.Status, l.End, now), l.Start, l.End, l.Address, l.UserName,
            l.DeviceId?.ToString(), LoanTexts.DeveloperModeText(l.DeveloperMode, l.DeveloperModeMessage)))]);
    }

    private static async Task<CreatePlan> CheckCreateAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<CreateArgs> input, CancellationToken ct)
    {
        // The products as the page has them (kept 60 s): the newest AXIS OS and the versions to check against.
        var read = await plugin.RunningLoans.ProductsAsync(caller, new LoanProductsRequest(), ct).ConfigureAwait(false);
        if (read.Message is { } message)
        {
            throw new InvalidOperationException(message);
        }

        var request = RequestOf(plugin, caller, input.Args);
        var errors = plugin.RunningLoans.Check(caller, request);
        if (errors.Count > 0)
        {
            throw new PluginToolInputException(errors.Select(e => new KeyValuePair<string, string>(FieldOf(e.Key), e.Value)));
        }

        var (count, unit) = LoanChecks.Length(request.Duration, request.Count);
        var products = plugin.RunningLoans.KeptProducts(caller)?.ToDictionary(p => p.Id) ?? [];
        return new CreatePlan(
            [.. request.Items.Select(i => new PlannedLoan(i.ProductId, products.TryGetValue(i.ProductId, out var p) ? LoanTexts.Model(p.Model) : null, i.AxisOs))],
            string.Create(CultureInfo.InvariantCulture, $"{count} {(unit == AxisLoanUnit.Days ? (count == 1 ? "day" : "days") : (count == 1 ? "hour" : "hours"))}"),
            request.Start?.ToString("u", CultureInfo.InvariantCulture) ?? "now",
            LoanTexts.ReasonValue(request.Reason, request.OtherReason),
            request.DeveloperMode);
    }

    private static async Task<CreateAnswer> RunCreateAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<CreateArgs> input, CreatePlan plan, CancellationToken ct)
    {
        var reply = await plugin.RunningLoans.CreateAsync(caller, RequestOf(plugin, caller, input.Args), ct).ConfigureAwait(false);
        return new CreateAnswer([.. reply.Results.Select(r => new CreatedLoan(r.ProductId, r.LoanId, r.Error))]);
    }

    private static async Task<ReturnPlan> CheckReturnAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<ReturnArgs> input, CancellationToken ct)
    {
        if (input.Args.LoanId is not { } id || id <= 0)
        {
            throw new PluginToolInputException("loan_id", UseLoanId);
        }

        var loans = await plugin.RunningLoans.LoansAsync(caller, remember: false, refresh: false, ct).ConfigureAwait(false);
        if (loans.Message is { } message)
        {
            throw new InvalidOperationException(message);
        }

        var loan = loans.Loans.FirstOrDefault(l => l.Id == id) ?? throw new PluginToolInputException("loan_id", LoanTexts.NotOwnLoan);
        return new ReturnPlan(loan.Id, loan.Model, loan.DeviceId is not null);
    }

    private static async Task<ReturnAnswer> RunReturnAsync(AppManagementPlugin plugin, ICallContext caller, PluginToolInput<ReturnArgs> input, ReturnPlan plan, CancellationToken ct)
    {
        await plugin.RunningLoans.ReturnAsync(caller, new LoanIdRequest { LoanId = plan.LoanId }, ct).ConfigureAwait(false);
        return new ReturnAnswer(plan.LoanId, true);
    }

    private static LoanCreateRequest RequestOf(AppManagementPlugin plugin, ICallContext caller, CreateArgs args)
    {
        var ids = (args.ProductIds ?? []).Where(i => i > 0).Distinct().ToList();
        if (ids.Count is 0 or > LoanInfo.MaxProducts)
        {
            throw new PluginToolInputException("product_ids", UseProductIds);
        }

        var kept = plugin.RunningLoans.KeptProducts(caller)?.ToDictionary(p => p.Id) ?? [];
        var chosen = (args.AxisOs ?? []).Where(c => c.ProductId > 0 && !string.IsNullOrWhiteSpace(c.AxisOs)).ToDictionary(c => c.ProductId, c => c.AxisOs!.Trim());
        var duration = args.Unit switch
        {
            null or "" or "hours" => LoanDuration.Hours,
            "days" => LoanDuration.Days,
            _ => throw new PluginToolInputException("unit", "Use hours or days."),
        };
        DateTimeOffset? start = args.Start is { Length: > 0 } text
            ? DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : throw new PluginToolInputException("start", LoanTexts.ChooseStart)
            : null;
        var reason = Enum.TryParse<LoanReason>((args.Reason ?? "acap_test").Replace("_", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var r) ? r : LoanReason.Other;
        return new LoanCreateRequest
        {
            Items = [.. ids.Select(id => new LoanItem
            {
                ProductId = id,
                AxisOs = chosen.TryGetValue(id, out var os) ? os : kept.TryGetValue(id, out var p) ? (p.AxisOsVersions.Count > 0 ? LoanVersions.NewestFirst(p.AxisOsVersions)[0] : p.AxisOs) : string.Empty,
            })],
            Duration = duration,
            Count = args.Count ?? 2,
            Start = start,
            Reason = reason,
            OtherReason = reason == LoanReason.Other ? args.Other ?? args.Reason : null,
            DeveloperMode = args.DeveloperMode ?? true,
        };
    }

    private static string FieldOf(string key) => key switch
    {
        LoanChecks.Products => "product_ids",
        LoanChecks.Count => "count",
        LoanChecks.Start => "start",
        LoanChecks.Reason => "other",
        _ => key,
    };

    internal sealed record ProductsArgs(
        [property: Description("Text in the model, type or platform."), MaxLength(100)] string? Text = null,
        [property: Description("The product type as listed, e.g. Box camera."), MaxLength(100)] string? Type = null,
        [property: Description("The start of an AXIS OS version, e.g. 13 or 12.6."), MaxLength(20)] string? AxisOs = null,
        [property: Description("Only products that can be loaned now.")] bool OnlyAvailable = false);

    internal sealed record ProductsAnswer(int Total, IReadOnlyList<ProductRow> Products, string? Next);

    internal sealed record ProductRow(
        int Id,
        string Model,
        string Type,
        [property: Description("The AXIS OS it has now.")] string AxisOs,
        [property: Description("The AXIS OS versions to choose from.")] IReadOnlyList<string> AxisOsVersions,
        string Platform,
        string Architecture,
        string? Resolution,
        bool SdCard,
        bool? AudioIn,
        int? Year,
        bool Available,
        [property: Description("Available, Available in 15 h or On loan.")] string Availability,
        [property: Description("AXIS OS 13 or later: Developer Mode can be turned on.")] bool DeveloperMode);

    internal sealed record LoansArgs;

    internal sealed record LoansAnswer(
        [property: Description("Why the loans could not be read (MyAxis sign-in); null when they were.")] string? Message,
        IReadOnlyList<LoanAnswer> Loans);

    internal sealed record LoanAnswer(
        int LoanId,
        string Model,
        string AxisOs,
        [property: Description("Scheduled, Upgrading AXIS OS, Ready or Ended.")] string Status,
        DateTimeOffset Start,
        DateTimeOffset End,
        [property: Description("The HTTPS address, host:port.")] string Address,
        string UserName,
        [property: Description("The camera's device id in OADM; null until it was added.")] string? DeviceId,
        [property: Description("On, Turning on, Failed with the reason, Not available or empty.")] string DeveloperMode);

    internal sealed record AxisOsChoice(
        [property: Description("The product id.")] int ProductId,
        [property: Description("One of its AXIS OS versions."), MaxLength(40)] string? AxisOs);

    internal sealed record CreateArgs(
        [property: Description("The product ids from oadm_loan_products, 1 to 20."), MaxLength(LoanInfo.MaxProducts)] IReadOnlyList<int>? ProductIds = null,
        [property: Description("The AXIS OS per product; left out: its newest version."), MaxLength(LoanInfo.MaxProducts)] IReadOnlyList<AxisOsChoice>? AxisOs = null,
        [property: Description("hours or days."), MaxLength(5)] string? Unit = "hours",
        [property: Description("How many hours (1 to 720) or days (1 to 30); default 2."), Range(1, LoanInfo.MaxHours)] int? Count = null,
        [property: Description("When the loan starts, ISO 8601; left out: now."), MaxLength(40)] string? Start = null,
        [property: Description("acap_test, axis_os_test, integration_test, feature_test_device or other."), MaxLength(40)] string? Reason = "acap_test",
        [property: Description("The reason's text when reason is other."), MaxLength(LoanInfo.MaxReasonLength)] string? Other = null,
        [property: Description("Turn on Developer Mode on the AXIS OS 13 cameras; default true.")] bool? DeveloperMode = null);

    internal sealed record PlannedLoan(int ProductId, string? Model, string AxisOs);

    internal sealed record CreatePlan(
        IReadOnlyList<PlannedLoan> Loans, string Duration, string Start, string Reason,
        [property: Description("Developer Mode is turned on on the AXIS OS 13 cameras.")] bool DeveloperMode) : PluginToolPlan(Loans.Count, "loan");

    internal sealed record CreatedLoan(int ProductId, [property: Description("The new loan; null when Axis refused.")] int? LoanId, [property: Description("Axis's refusal.")] string? Error);

    internal sealed record CreateAnswer(IReadOnlyList<CreatedLoan> Loans);

    internal sealed record ReturnArgs([property: Description("The loan id from oadm_loans_list.")] int? LoanId = null);

    internal sealed record ReturnPlan(int LoanId, string Model, [property: Description("Its camera is in OADM and is removed.")] bool RemovedFromOadm) : PluginToolPlan(1, "loan");

    internal sealed record ReturnAnswer(int LoanId, bool Returned);
}
