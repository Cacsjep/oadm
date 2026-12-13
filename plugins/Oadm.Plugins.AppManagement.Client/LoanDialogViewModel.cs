using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;
using Oadm.Sdk.Client.Validation;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>A choice of a select: its value and its text.</summary>
public sealed record LoanChoice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>One product of the dialog: its AXIS OS (newest first) and, after Loan, Loaned or Axis's refusal.</summary>
public sealed partial class LoanDialogItem : ObservableObject
{
    public LoanDialogItem(AxisLoanProduct product)
    {
        ArgumentNullException.ThrowIfNull(product);
        Product = product;
        Model = LoanTexts.Model(product.Model);
        Versions = LoanVersions.NewestFirst(product.AxisOsVersions.Count > 0 ? product.AxisOsVersions : [product.AxisOs]);
        AxisOs = Versions.Count > 0 ? Versions[0] : null;
    }

    public AxisLoanProduct Product { get; }

    public string Model { get; }

    public IReadOnlyList<string> Versions { get; }

    [ObservableProperty]
    public partial string? AxisOs { get; set; }

    /// <summary>"Loaned", or Axis's refusal of this product; null before Loan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? Result { get; set; }

    [ObservableProperty]
    public partial bool IsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseVersion))]
    public partial bool IsLoaned { get; set; }

    public bool HasResult => Result is not null;

    public bool CanChooseVersion => !IsLoaned;
}

/// <summary>
/// The dialog "Loan devices" (docs/spec/development-center.md "Loan dialog"): an AXIS OS per product (newest first), the
/// duration (2 hours, 24 hours, a number of hours or days), the start (now or a time) and the reason (Other with a text);
/// every error directly below its field. Loan makes one request per product; a refusal stays in the product's row and Loan
/// tries the refused ones again. The dialog closes when every product is loaned.
/// </summary>
public sealed partial class LoanDialogViewModel : ValidatingViewModel
{
    public const string Title = "Loan devices";
    public const string LoanText = "Loan";
    public const string Loaned = "Loaned";
    public const string Loaning = "Loaning the devices.";
    public const int MaxReasonLength = LoanInfo.MaxReasonLength;

    public static IReadOnlyList<LoanChoice<LoanDuration>> DurationChoices { get; } =
    [
        new(LoanDuration.TwoHours, "2 hours"),
        new(LoanDuration.OneDay, "24 hours"),
        new(LoanDuration.Hours, "Number of hours"),
        new(LoanDuration.Days, "Number of days"),
    ];

    public static IReadOnlyList<LoanChoice<LoanReason>> ReasonChoices { get; } =
        [.. Enum.GetValues<LoanReason>().Select(r => new LoanChoice<LoanReason>(r, LoanTexts.ReasonText(r)))];

    private readonly ICorePluginClientContext _ctx;
    private readonly TimeProvider _time;

    public LoanDialogViewModel(ICorePluginClientContext ctx, IReadOnlyList<AxisLoanProduct> products, TimeProvider? time = null)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        ArgumentNullException.ThrowIfNull(products);
        _time = time ?? TimeProvider.System;
        Items = [.. products.Select(p => new LoanDialogItem(p))];
        Duration = DurationChoices[0];
        Reason = ReasonChoices[0];
        CountText = string.Empty;
        OtherReason = string.Empty;
        StartNow = true;
        TurnOnDeveloperMode = true; // on by default (decision 2026-12-13)
        foreach (var item in Items)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LoanDialogItem.AxisOs))
                {
                    Validation.Touch(nameof(Items));
                    OnPropertyChanged(nameof(OffersDeveloperMode));
                }
            };
        }

        Validation
            .Rule(nameof(Items), () => LoanChecks.Errors(Request(), _time.GetUtcNow()).GetValueOrDefault(LoanChecks.Products))
            .Rule(nameof(CountText), CountError)
            .Rule(nameof(StartDate), StartError)
            .Rule(nameof(OtherReason), () => LoanChecks.ReasonError(Reason.Value, OtherReason));
        Validation.Validate();
    }

    public ObservableCollection<LoanDialogItem> Items { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsCount), nameof(CountLabel))]
    public partial LoanChoice<LoanDuration> Duration { get; set; }

    partial void OnDurationChanged(LoanChoice<LoanDuration> value) => Validation.Validate();

    /// <summary>The number of hours or days.</summary>
    [ObservableProperty]
    public partial string CountText { get; set; }

    public bool NeedsCount => Duration.Value is LoanDuration.Hours or LoanDuration.Days;

    public string CountLabel => Duration.Value == LoanDuration.Days ? "Days" : "Hours";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartLater))]
    public partial bool StartNow { get; set; }

    partial void OnStartNowChanged(bool value) => Validation.Validate();

    public bool StartLater
    {
        get => !StartNow;
        set => StartNow = !value;
    }

    [ObservableProperty]
    public partial DateTimeOffset? StartDate { get; set; }

    [ObservableProperty]
    public partial TimeSpan? StartTime { get; set; }

    partial void OnStartTimeChanged(TimeSpan? value) => Validation.Touch(nameof(StartDate));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOtherReason))]
    public partial LoanChoice<LoanReason> Reason { get; set; }

    partial void OnReasonChanged(LoanChoice<LoanReason> value) => Validation.Validate();

    public bool IsOtherReason => Reason.Value == LoanReason.Other;

    [ObservableProperty]
    public partial string OtherReason { get; set; }

    /// <summary>The Developer Mode switch: turn it on for the AXIS OS 13 cameras of this loan.</summary>
    [ObservableProperty]
    public partial bool TurnOnDeveloperMode { get; set; }

    /// <summary>A product to loan has AXIS OS 13 or later chosen: the switch shows.</summary>
    public bool OffersDeveloperMode => Items.Any(i => !i.IsLoaned && DeveloperMode.IsAvailableOn(i.AxisOs));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoanCommand))]
    public partial bool IsLoaning { get; private set; }

    /// <summary>The server could not be asked at all (below the list); a product's refusal stays in its row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorText { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    /// <summary>At least one loan was made (the page shows My loans).</summary>
    public bool AnyLoaned => Items.Any(i => i.IsLoaned);

    /// <summary>A product has a result (loaned or Axis's refusal): only then the Status column shows.</summary>
    public bool HasResults => Items.Any(i => i.HasResult);

    /// <summary>The products still to loan: the dialog's error of the list.</summary>
    public string? ItemsError => ErrorOf(nameof(Items));

    public string? LoanBlockedReason => IsFormValid ? null : FormError;

    /// <summary>The dialog closes; true when a loan was made.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>The last Loan (tests wait for it).</summary>
    public Task LoanTask { get; private set; } = Task.CompletedTask;

    /// <summary>What the dialog sends: the products not loaned yet.</summary>
    public LoanCreateRequest Request()
    {
        var count = int.TryParse((CountText ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return new LoanCreateRequest
        {
            Items = [.. Items.Where(i => !i.IsLoaned).Select(i => new LoanItem { ProductId = i.Product.Id, AxisOs = i.AxisOs ?? string.Empty })],
            Duration = Duration.Value,
            Count = count,
            Start = StartNow ? null : Join(),
            Reason = Reason.Value,
            OtherReason = Reason.Value == LoanReason.Other ? OtherReason.Trim() : null,
            DeveloperMode = TurnOnDeveloperMode,
        };
    }

    private bool CanLoan() => IsFormValid && !IsLoaning;

    [RelayCommand(CanExecute = nameof(CanLoan))]
    private Task LoanAsync() => LoanTask = LoanCoreAsync();

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, AnyLoaned);

    protected override void OnValidationChanged()
    {
        LoanCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(LoanBlockedReason));
        OnPropertyChanged(nameof(ItemsError));
    }

    private async Task LoanCoreAsync()
    {
        Validation.ShowAll();
        if (!IsFormValid)
        {
            return;
        }

        var request = Request();
        IsLoaning = true;
        ErrorText = null;
        try
        {
            LoanCreateReply? reply = null;
            ErrorText = await GuardedRun.RunAsync(async () =>
            {
                var json = await _ctx.InvokeAsync(AppManagementMethods.LoanCreate, AppManagementJson.Serialize(request), CancellationToken.None).ConfigureAwait(true);
                reply = AppManagementJson.Deserialize<LoanCreateReply>(json);
            }).ConfigureAwait(true);
            if (reply is null)
            {
                return;
            }

            var results = reply.Results.ToDictionary(r => r.ProductId);
            foreach (var item in Items.Where(i => !i.IsLoaned))
            {
                if (!results.TryGetValue(item.Product.Id, out var result))
                {
                    continue;
                }

                item.IsLoaned = result.LoanId is not null;
                item.IsError = result.LoanId is null;
                item.Result = result.LoanId is not null ? Loaned : result.Error;
            }

            OnPropertyChanged(nameof(AnyLoaned));
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(OffersDeveloperMode));
            Validation.Validate();
            if (Items.All(i => i.IsLoaned))
            {
                CloseRequested?.Invoke(this, true);
            }
        }
        finally
        {
            IsLoaning = false;
        }
    }

    private string? CountError()
    {
        if (!NeedsCount)
        {
            return null;
        }

        var text = (CountText ?? string.Empty).Trim();
        var max = Duration.Value == LoanDuration.Days ? LoanInfo.MaxDays : LoanInfo.MaxHours;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? LoanChecks.CountError(Duration.Value, n) : LoanTexts.EnterCount(max);
    }

    private string? StartError()
    {
        if (StartNow)
        {
            return null;
        }

        return Join() is { } start ? LoanChecks.StartError(start, _time.GetUtcNow()) : LoanTexts.ChooseStart;
    }

    /// <summary>The chosen start in the client's time zone; null until a day and a time are chosen.</summary>
    private DateTimeOffset? Join()
    {
        if (StartDate is not { } date || StartTime is not { } time)
        {
            return null;
        }

        var local = date.Date + time;
        var zone = _time.LocalTimeZone;
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
