using System.Globalization;

using Oadm.Plugins.Acap;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement;

/// <summary>Ids, names, texts and limits of the loan tabs and Developer Mode (docs/spec/development-center.md).</summary>
public static class LoanInfo
{
    /// <summary>"Loan devices" ("oadm.app-management:loan"; Administrator and Operator by default): both loan tabs, Loan, Return, Copy password.</summary>
    public const string LoanPermission = "loan";

    public const string LoanPermissionName = "Loan devices";

    /// <summary>The tag of every loan camera OADM adds, and the source of its add and remove.</summary>
    public const string Tag = "Virtual Loan";

    public const string Source = "Virtual Loan";

    public const string VirtualLoanTab = "Virtual Loan";

    public const string MyLoansTab = "My loans";

    /// <summary>How long the products stay in server memory per user (Refresh reads at once).</summary>
    public static readonly TimeSpan ProductCache = TimeSpan.FromSeconds(60);

    /// <summary>How often the watch reads a user's loans from Axis while a loan waits (scheduled, upgrading, not added yet).</summary>
    public static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(60);

    /// <summary>How often the watch reads a user's loans from Axis when none waits (all ready and added).</summary>
    public static readonly TimeSpan WatchIdleInterval = TimeSpan.FromMinutes(10);

    /// <summary>A page's Refresh asks Axis at most this often per user; else it shows the last list.</summary>
    public static readonly TimeSpan RefreshLimit = TimeSpan.FromSeconds(60);

    /// <summary>How often the watch looks (loan starts and ends, Developer Mode tasks).</summary>
    public static readonly TimeSpan WatchTick = TimeSpan.FromSeconds(10);

    /// <summary>Products one Loan request takes at most (one request to Axis each).</summary>
    public const int MaxProducts = 20;

    /// <summary>The longest loan of a number of hours or days (decision 2026-12-12: 30 days).</summary>
    public const int MaxHours = 720;

    public const int MaxDays = 30;

    /// <summary>How far ahead a scheduled loan may start.</summary>
    public const int MaxStartDays = 90;

    /// <summary>The text of the reason Other.</summary>
    public const int MaxReasonLength = 200;

    /// <summary>The settings key of the watch (users with loans, the loan cameras OADM added).</summary>
    public const string WatchSettingsKey = "loanWatch";
}

/// <summary>The reasons of a loan, as the Virtual Loan Tool offers them.</summary>
public enum LoanReason
{
    AcapTest = 0,
    AxisOsTest = 1,
    IntegrationTest = 2,
    FeatureTestDevice = 3,
    Other = 4,
}

/// <summary>Start and length of a loan.</summary>
public enum LoanDuration
{
    TwoHours = 0,
    OneDay = 1,
    Hours = 2,
    Days = 3,
}

/// <summary>Developer Mode of a loan camera (My loans) or a device (Applications tab).</summary>
public enum DeveloperModeState
{
    /// <summary>Nothing to show yet (the loan is not ready).</summary>
    None = 0,

    /// <summary>Below AXIS OS 13.</summary>
    NotAvailable = 1,

    /// <summary>Waiting for the camera, or the task runs.</summary>
    TurningOn = 2,

    On = 3,

    Failed = 4,

    Off = 5,
}

/// <summary>The words of the loan tabs, the dialog, the watch and the Developer Mode task, one phrase per concept.</summary>
public static class LoanTexts
{
    public const string Available = "Available";
    public const string OnLoan = "On loan";

    /// <summary>Developer Mode of a loan camera removed from OADM by hand (it is not added again).</summary>
    public const string CameraRemoved = "The camera was removed from OADM.";
    public const string Scheduled = "Scheduled";
    public const string UpgradingOs = "Upgrading AXIS OS";
    public const string Ready = "Ready";
    public const string Ended = "Ended";
    public const string On = "On";
    public const string Off = "Off";
    public const string TurningOn = "Turning on";
    public const string NotAvailable = "Not available";
    public const string Failed = "Failed";

    public const string ChooseProducts = "Select products to loan.";
    public const string TooManyProducts = "Loan at most 20 products at once.";
    public const string ChooseAxisOs = "Choose an AXIS OS version.";
    /// <summary>"Enter a whole number from 1 to 720."</summary>
    public static string EnterCount(int max) => string.Create(CultureInfo.InvariantCulture, $"Enter a whole number from 1 to {max}.");
    public const string StartInPast = "Choose a time from now on.";
    public const string StartTooLate = "Choose a time within 90 days.";
    public const string ChooseStart = "Choose a date and time.";
    public const string EnterReason = "Enter the reason.";
    public const string ReasonTooLong = "Enter at most 200 characters.";
    public const string NotOwnLoan = "This loan is not in your loans.";
    public const string ProductGone = "This product is no longer offered.";

    /// <summary>The camera of a loan was added (audit, log).</summary>
    public static string Added(string model, string user) => $"Loan camera added: {model} (loan of {user}).";

    /// <summary>The camera of an ended loan was removed (audit, log).</summary>
    public static string Removed(string model, string user) => $"Loan camera removed: {model} (loan of {user}).";

    /// <summary>"Return AXIS M3138-LVE? It is removed from OADM."</summary>
    public static string ReturnQuestion(string model) => $"Return {model}? It is removed from OADM.";

    /// <summary>The model as the tabs show it: "AXIS M3138-LVE".</summary>
    public static string Model(string? model)
    {
        var m = (model ?? string.Empty).Trim();
        return m.Length == 0 || m.StartsWith("AXIS ", StringComparison.OrdinalIgnoreCase) ? m : "AXIS " + m;
    }

    /// <summary>The value the Virtual Loan Tool takes for a reason.</summary>
    public static string ReasonValue(LoanReason reason, string? other) => reason switch
    {
        LoanReason.AcapTest => "ACAP test",
        LoanReason.AxisOsTest => "AXIS OS Test",
        LoanReason.IntegrationTest => "Integration test",
        LoanReason.FeatureTestDevice => "Feature test device",
        _ => "Other: " + (other ?? string.Empty).Trim(),
    };

    /// <summary>The reason as the dialog lists it.</summary>
    public static string ReasonText(LoanReason reason) => reason switch
    {
        LoanReason.AcapTest => "ACAP test",
        LoanReason.AxisOsTest => "AXIS OS test",
        LoanReason.IntegrationTest => "Integration test",
        LoanReason.FeatureTestDevice => "Feature test device",
        _ => "Other",
    };

    /// <summary>The status of a loan as My loans shows it.</summary>
    public static string StatusText(AxisLoanStatus status, DateTimeOffset end, DateTimeOffset now) => status switch
    {
        AxisLoanStatus.Expired or AxisLoanStatus.Cancelled => Ended,
        _ when end <= now => Ended,
        AxisLoanStatus.Scheduled => Scheduled,
        AxisLoanStatus.UpgradingOs => UpgradingOs,
        _ => Ready,
    };

    /// <summary>A loan that is over: its camera leaves OADM.</summary>
    public static bool IsEnded(AxisLoanStatus status, DateTimeOffset end, DateTimeOffset now) =>
        status is AxisLoanStatus.Expired or AxisLoanStatus.Cancelled || end <= now;

    /// <summary>"Available", "Available in 15 h", "Available in 3 d" or "On loan".</summary>
    public static string Availability(bool available, DateTimeOffset? at, DateTimeOffset now)
    {
        if (available)
        {
            return Available;
        }

        if (at is not { } when || when <= now)
        {
            return OnLoan;
        }

        var left = when - now;
        return left.TotalHours < 48
            ? string.Create(CultureInfo.InvariantCulture, $"Available in {Math.Max(1, (int)Math.Ceiling(left.TotalHours))} h")
            : string.Create(CultureInfo.InvariantCulture, $"Available in {(int)Math.Ceiling(left.TotalDays)} d");
    }

    /// <summary>The time left of a loan: "1 h 20 min left", "3 d left", empty once ended.</summary>
    public static string TimeLeft(DateTimeOffset end, DateTimeOffset now)
    {
        var left = end - now;
        if (left <= TimeSpan.Zero)
        {
            return string.Empty;
        }

        return left.TotalDays >= 2 ? string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalDays} d left")
            : left.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalHours} h {left.Minutes} min left")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} min left");
    }

    /// <summary>The Developer Mode cell: "On", "Turning on", "Failed: reason", "Not available".</summary>
    public static string DeveloperModeText(DeveloperModeState state, string? message) => state switch
    {
        DeveloperModeState.On => On,
        DeveloperModeState.Off => Off,
        DeveloperModeState.TurningOn => TurningOn,
        DeveloperModeState.NotAvailable => NotAvailable,
        DeveloperModeState.Failed => string.IsNullOrWhiteSpace(message) ? Failed : Failed + ": " + message.Trim(),
        _ => string.Empty,
    };
}

/// <summary>The Developer Mode facts shared by the task, the watch and the Applications tab.</summary>
public static class DeveloperMode
{
    public const string TaskPluginId = "oadm.developer-mode";

    /// <summary>The task's one permission ("task:oadm.developer-mode:run").</summary>
    public const string RunPermission = "run";

    public const string TaskName = "Turn on Developer Mode";

    /// <summary>The task without a MyAxis sign-in.</summary>
    public const string SignIn = "Sign in to MyAxis to turn on Developer Mode. Nothing was changed.";

    /// <summary>The first AXIS OS with Developer Mode.</summary>
    public const int MinAxisOsMajor = 13;

    public const string MinAxisOs = "13.0";

    public const string OakApiId = "oak";

    public const string OakApiMinVersion = "1.0";

    /// <summary>The Remove confirmation's addition for the Developer Mode app.</summary>
    public const string RemoveWarning = "Removing Developer Mode removes every unsigned app on the camera too.";

    /// <summary>The major version of an AXIS OS version ("13.1.45" is 13); null when it is not one.</summary>
    public static int? Major(string? axisOs)
    {
        var text = (axisOs ?? string.Empty).Trim();
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        var head = dot < 0 ? text : text[..dot];
        return int.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    /// <summary>AXIS OS 13 or later.</summary>
    public static bool IsAvailableOn(string? axisOs) => Major(axisOs) >= MinAxisOsMajor;

    /// <summary>
    /// The installed Developer Mode app (open: its exact name, docs/spec/development-center.md "Open"): an application whose name
    /// or nice name says Developer Mode.
    /// </summary>
    public static bool IsDeveloperModeApp(InstalledApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Says(app.Name) || Says(app.NiceName);
    }

    /// <summary>The Developer Mode column of a read device (the Applications grid and its tool): None when it was not read.</summary>
    public static DeveloperModeState StateOf(DeviceApps device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return !IsAvailableOn(device.Firmware) ? DeveloperModeState.NotAvailable
            : device.Error is not null ? DeveloperModeState.None
            : StateOf(device.Firmware, device.Applications);
    }

    /// <summary>The Developer Mode state of a device from its AXIS OS and installed applications.</summary>
    public static DeveloperModeState StateOf(string? axisOs, IReadOnlyList<InstalledApplication> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        if (!IsAvailableOn(axisOs))
        {
            return DeveloperModeState.NotAvailable;
        }

        foreach (var app in apps)
        {
            if (IsDeveloperModeApp(app))
            {
                return DeveloperModeState.On; // installed is enough, it need not run (decision 2026-12-12)
            }
        }

        return DeveloperModeState.Off;
    }

    private static bool Says(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var squeezed = name.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return squeezed.Contains("developermode", StringComparison.OrdinalIgnoreCase) || squeezed.Contains("devmode", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>{refresh} -> <see cref="LoanProductsReply"/>.</summary>
public sealed record LoanProductsRequest
{
    /// <summary>Read Axis again (Refresh); otherwise the products of the last 60 s.</summary>
    public bool Refresh { get; init; }
}

/// <summary>The products of the Virtual Loan Tool, or why there are none.</summary>
public sealed record LoanProductsReply
{
    public IReadOnlyList<AxisLoanProduct> Products { get; init; } = [];

    /// <summary>Not signed in, the sign-in expired, Axis refused; null when the products were read.</summary>
    public string? Message { get; init; }

    /// <summary>The message is the MyAxis sign-in's (the tab offers nothing else).</summary>
    public bool NeedsSignIn { get; init; }

    public DateTimeOffset? ReadUtc { get; init; }
}

/// <summary>One loan of the caller as My loans shows it (never the password).</summary>
public sealed record LoanRow
{
    public int Id { get; init; }

    public int ProductId { get; init; }

    public string Model { get; init; } = string.Empty;

    public string Type { get; init; } = string.Empty;

    public string? ImageUrl { get; init; }

    public string AxisOs { get; init; } = string.Empty;

    public AxisLoanStatus Status { get; init; }

    public DateTimeOffset Start { get; init; }

    public DateTimeOffset End { get; init; }

    /// <summary>"195.60.68.14:41060": the HTTPS forward.</summary>
    public string Address { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    /// <summary>The camera in OADM; null until it was added.</summary>
    public Guid? DeviceId { get; init; }

    public DeveloperModeState DeveloperMode { get; init; }

    public string? DeveloperModeMessage { get; init; }
}

/// <summary>{refresh} -> <see cref="LoansReply"/>.</summary>
public sealed record LoansRequest
{
    /// <summary>Refresh: ask Axis (at most once a minute per user); otherwise the server's last list.</summary>
    public bool Refresh { get; init; }
}

/// <summary>The caller's loans, or why there are none.</summary>
public sealed record LoansReply
{
    public IReadOnlyList<LoanRow> Loans { get; init; } = [];

    public string? Message { get; init; }

    public bool NeedsSignIn { get; init; }
}

/// <summary>One product of a Loan request with its AXIS OS.</summary>
public sealed record LoanItem
{
    public int ProductId { get; init; }

    public string AxisOs { get; init; } = string.Empty;
}

/// <summary>Loan devices: one request to Axis per product.</summary>
public sealed record LoanCreateRequest
{
    public IReadOnlyList<LoanItem> Items { get; init; } = [];

    public LoanDuration Duration { get; init; } = LoanDuration.TwoHours;

    /// <summary>The number of hours or days of <see cref="LoanDuration.Hours"/> and <see cref="LoanDuration.Days"/>.</summary>
    public int Count { get; init; }

    /// <summary>A scheduled loan's start; null: now.</summary>
    public DateTimeOffset? Start { get; init; }

    public LoanReason Reason { get; init; }

    public string? OtherReason { get; init; }

    /// <summary>Turn on Developer Mode on the AXIS OS 13 cameras of this loan (the dialog's switch, on by default).</summary>
    public bool DeveloperMode { get; init; } = true;
}

/// <summary>The result per product: the new loan, or Axis's refusal.</summary>
public sealed record LoanCreateResult
{
    public int ProductId { get; init; }

    public int? LoanId { get; init; }

    public string? Error { get; init; }
}

public sealed record LoanCreateReply
{
    public IReadOnlyList<LoanCreateResult> Results { get; init; } = [];
}

/// <summary>{loanId}: Return, Copy password.</summary>
public sealed record LoanIdRequest
{
    public int LoanId { get; init; }
}

public sealed record LoanPasswordReply
{
    public string Password { get; init; } = string.Empty;
}

/// <summary>AXIS OS versions newest first ("12.10.5" before "12.2.0"): the Loan dialog and the tools.</summary>
public static class LoanVersions
{
    public static IReadOnlyList<string> NewestFirst(IEnumerable<string> versions) =>
        [.. versions.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).OrderByDescending(Key)];

    private static Version Key(string version)
    {
        var parts = version.Split('.', '-', ' ').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Take(4).ToList();
        while (parts.Count < 2)
        {
            parts.Add(0);
        }

        return parts.Count switch
        {
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }
}

/// <summary>The checks of a Loan request, the same in the dialog, the server and the tools.</summary>
public static class LoanChecks
{
    public const string Products = "items";
    public const string Count = "count";
    public const string Start = "start";
    public const string Reason = "otherReason";

    /// <summary>The field errors of <paramref name="request"/> (empty when it is fine).</summary>
    public static IReadOnlyDictionary<string, string> Errors(LoanCreateRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (request.Items.Count == 0)
        {
            errors[Products] = LoanTexts.ChooseProducts;
        }
        else if (request.Items.Count > LoanInfo.MaxProducts)
        {
            errors[Products] = LoanTexts.TooManyProducts;
        }
        else if (request.Items.Any(i => string.IsNullOrWhiteSpace(i.AxisOs)))
        {
            errors[Products] = LoanTexts.ChooseAxisOs;
        }

        if (CountError(request.Duration, request.Count) is { } count)
        {
            errors[Count] = count;
        }

        if (StartError(request.Start, now) is { } start)
        {
            errors[Start] = start;
        }

        if (ReasonError(request.Reason, request.OtherReason) is { } reason)
        {
            errors[Reason] = reason;
        }

        return errors;
    }

    public static string? CountError(LoanDuration duration, int count)
    {
        var max = duration switch
        {
            LoanDuration.Hours => LoanInfo.MaxHours,
            LoanDuration.Days => LoanInfo.MaxDays,
            _ => 0,
        };
        return max == 0 || (count >= 1 && count <= max) ? null : LoanTexts.EnterCount(max);
    }

    public static string? StartError(DateTimeOffset? start, DateTimeOffset now) => start switch
    {
        null => null,
        { } s when s < now - TimeSpan.FromMinutes(1) => LoanTexts.StartInPast,
        { } s when s > now + TimeSpan.FromDays(LoanInfo.MaxStartDays) => LoanTexts.StartTooLate,
        _ => null,
    };

    public static string? ReasonError(LoanReason reason, string? other) =>
        reason != LoanReason.Other ? null
        : string.IsNullOrWhiteSpace(other) ? LoanTexts.EnterReason
        : other.Trim().Length > LoanInfo.MaxReasonLength ? LoanTexts.ReasonTooLong
        : null;

    /// <summary>The count and unit Axis takes for a duration.</summary>
    public static (int Count, AxisLoanUnit Unit) Length(LoanDuration duration, int count) => duration switch
    {
        LoanDuration.TwoHours => (2, AxisLoanUnit.Hours),
        LoanDuration.OneDay => (24, AxisLoanUnit.Hours),
        LoanDuration.Days => (count, AxisLoanUnit.Days),
        _ => (count, AxisLoanUnit.Hours),
    };

    /// <summary>The SDK requests of a checked Loan request.</summary>
    public static IReadOnlyList<AxisLoanRequest> Requests(LoanCreateRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (count, unit) = Length(request.Duration, request.Count);
        var reason = LoanTexts.ReasonValue(request.Reason, request.OtherReason);
        var start = request.Start is { } s && s > now ? s : now;
        return [.. request.Items.Select(i => new AxisLoanRequest(i.ProductId, i.AxisOs.Trim(), start, count, unit, reason))];
    }
}
