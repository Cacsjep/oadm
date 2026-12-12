using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;
using Oadm.Sdk.Client.Collections;
using Oadm.Sdk.Client.Controls;
using Oadm.Sdk.Devices;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>The icon of a loan product by its type ("Box camera", "Network speaker").</summary>
public static class LoanCategory
{
    public static DeviceCategory Of(string? type)
    {
        var t = type ?? string.Empty;
        return t.Contains("speaker", StringComparison.OrdinalIgnoreCase) ? DeviceCategory.Speaker
            : t.Contains("intercom", StringComparison.OrdinalIgnoreCase) || t.Contains("door", StringComparison.OrdinalIgnoreCase) ? DeviceCategory.Intercom
            : t.Contains("encoder", StringComparison.OrdinalIgnoreCase) ? DeviceCategory.Encoder
            : t.Contains("audio", StringComparison.OrdinalIgnoreCase) || t.Contains("microphone", StringComparison.OrdinalIgnoreCase) ? DeviceCategory.Audio
            : DeviceCategory.Camera;
    }
}

/// <summary>One product of the Virtual Loan Tool as the grid shows it.</summary>
public sealed class LoanProductRow
{
    public const string Yes = "Yes";
    public const string No = "No";

    public LoanProductRow(AxisLoanProduct product, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(product);
        Product = product;
        Model = LoanTexts.Model(product.Model);
        Availability = LoanTexts.Availability(product.Available, product.AvailableAt, now);
        AxisOsMajor = DeveloperMode.Major(product.AxisOs) is { } major ? "AXIS OS " + major.ToString(CultureInfo.InvariantCulture) : product.AxisOs;
        Haystack = string.Join('\n', Model, product.Type, product.AxisOs, product.Platform, product.Architecture, product.Resolution);
    }

    public AxisLoanProduct Product { get; }

    /// <summary>The picture column: the product's kind as the device grid's icon (no pictures from axis.com in the client).</summary>
    public DeviceCategory Category => LoanCategory.Of(Product.Type);

    public int Id => Product.Id;

    public string Model { get; }

    public string Type => Product.Type;

    public string AxisOs => Product.AxisOs;

    /// <summary>"AXIS OS 13": the AXIS OS filter's entry.</summary>
    public string AxisOsMajor { get; }

    public string Platform => Product.Platform;

    public string Architecture => Product.Architecture;

    public string Resolution => Product.Resolution ?? string.Empty;

    public string SdCard => Product.SdCard ? Yes : No;

    public string AudioIn => Product.AudioIn switch { true => Yes, false => No, _ => string.Empty };

    public string Year => Product.ReleaseYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>"Available", "Available in 15 h" or "On loan".</summary>
    public string Availability { get; }

    public bool IsAvailable => Product.Available;

    /// <summary>Available first, then the soonest.</summary>
    public string AvailabilitySortKey => (Product.Available ? "0" : "1") + (Product.AvailableAt?.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) ?? "9");

    public string Haystack { get; }
}

/// <summary>
/// The Virtual Loan tab (docs/spec/development-center.md "Virtual Loan tab"): the products of the Virtual Loan Tool with the
/// user's own MyAxis sign-in, read when the tab is first shown and on Refresh (the server keeps them 60 s per user); search,
/// the filters (type, AXIS OS, platform, architecture, SD card, audio in, year) as chips and Only available, one pass over the
/// rows; Loan opens the dialog Loan devices for the selected products. Without a sign-in the tab says so.
/// </summary>
public sealed partial class VirtualLoanViewModel : ObservableObject
{
    public const string NothingMatches = "No product matches the filters.";
    public const string Reading = "Reading the products.";
    public const string SelectProducts = "Select products.";

    private readonly ICorePluginClientContext _ctx;
    private readonly TimeProvider _time;
    private IReadOnlyList<LoanProductRow> _all = [];
    private IReadOnlyList<LoanProductRow> _selected = [];
    private bool _read;
    private bool _filling;

    public VirtualLoanViewModel(ICorePluginClientContext ctx, TimeProvider? time = null)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        _time = time ?? TimeProvider.System;
        TypeChoices = new CheckChoiceList("All types", "No type");
        AxisOsChoices = new CheckChoiceList("All versions", "No version");
        PlatformChoices = new CheckChoiceList("All platforms", "No platform");
        ArchitectureChoices = new CheckChoiceList("All architectures", "No architecture");
        SdCardChoices = new CheckChoiceList("All", "None");
        AudioInChoices = new CheckChoiceList("All", "None");
        YearChoices = new CheckChoiceList("All years", "No year");
        foreach (var list in new[] { TypeChoices, AxisOsChoices, PlatformChoices, ArchitectureChoices, SdCardChoices, AudioInChoices, YearChoices })
        {
            list.Set([], true, []); // every value until the user narrows it: no chip
        }

        Filters = new FilterSet(
        [
            Kind("Type", TypeChoices),
            Kind("AXIS OS", AxisOsChoices),
            Kind("Platform", PlatformChoices),
            Kind("Architecture", ArchitectureChoices),
            Kind("SD card", SdCardChoices),
            Kind("Audio in", AudioInChoices),
            Kind("Year", YearChoices),
        ], ClearFilters);
    }

    /// <summary>The products after search and filters (the grid).</summary>
    public RangeObservableCollection<LoanProductRow> Products { get; } = [];

    /// <summary>Every product read (tests).</summary>
    public IReadOnlyList<LoanProductRow> All => _all;

    public FilterSet Filters { get; }

    public CheckChoiceList TypeChoices { get; }

    public CheckChoiceList AxisOsChoices { get; }

    public CheckChoiceList PlatformChoices { get; }

    public CheckChoiceList ArchitectureChoices { get; }

    public CheckChoiceList SdCardChoices { get; }

    public CheckChoiceList AudioInChoices { get; }

    public CheckChoiceList YearChoices { get; }

    /// <summary>The dialog and the clipboard (the view).</summary>
    public ILoanDialogs? Dialogs { get; set; }

    /// <summary>A loan was made (the page shows My loans).</summary>
    public event EventHandler? Loaned;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => Apply();

    [ObservableProperty]
    public partial bool OnlyAvailable { get; set; }

    partial void OnOnlyAvailableChanged(bool value) => Apply();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(ShowEmpty))]
    public partial bool IsLoading { get; private set; }

    /// <summary>Not signed in, the sign-in expired, Axis refused; null when the products were read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(EmptyText), nameof(ShowEmpty))]
    public partial string? Message { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    /// <summary>The line in the empty grid.</summary>
    public string? EmptyText => Products.Count > 0 ? null
        : IsLoading ? Reading
        : HasMessage ? null
        : _all.Count == 0 ? (_read ? "No products are offered." : Reading)
        : NothingMatches;

    public bool ShowEmpty => Products.Count == 0 && EmptyText is not null;

    /// <summary>Why Loan is off (tooltip), or null.</summary>
    public string? LoanBlockedReason => _selected.Count > 0 ? null : SelectProducts;

    /// <summary>The read of the tab (tests wait for it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>The tab is shown: the first time it reads.</summary>
    public void Shown()
    {
        if (!_read && !IsLoading)
        {
            Loading = LoadAsync(refresh: false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => Loading = LoadAsync(refresh: true);

    private bool CanRefresh => !IsLoading;

    /// <summary>The selected rows of the grid (set by the view in one step).</summary>
    public void SetSelection(IEnumerable<LoanProductRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (_filling)
        {
            return;
        }

        _selected = [.. rows];
        OnPropertyChanged(nameof(LoanBlockedReason));
        LoanCommand.NotifyCanExecuteChanged();
    }

    public IReadOnlyList<LoanProductRow> Selected => _selected;

    private bool CanLoan => _selected.Count > 0;

    /// <summary>Loan: the dialog Loan devices for the selected products.</summary>
    [RelayCommand(CanExecute = nameof(CanLoan))]
    private async Task LoanAsync()
    {
        if (_selected.Count == 0 || Dialogs is not { } dialogs)
        {
            return;
        }

        var dialog = new LoanDialogViewModel(_ctx, [.. _selected.Select(r => r.Product)], _time);
        if (await dialogs.ShowLoanAsync(dialog).ConfigureAwait(true))
        {
            Loaned?.Invoke(this, EventArgs.Empty);
            Loading = LoadAsync(refresh: true);
        }
    }

    /// <summary>Takes the server's answer (tests call it directly).</summary>
    public void Apply(LoanProductsReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _read = true;
        Message = reply.Message;
        var now = _time.GetUtcNow();
        _all = [.. reply.Products.Select(p => new LoanProductRow(p, now)).OrderBy(r => r.Model, StringComparer.OrdinalIgnoreCase)];
        Choices(TypeChoices, _all.Select(r => r.Type));
        Choices(AxisOsChoices, _all.Select(r => r.AxisOsMajor), descending: true);
        Choices(PlatformChoices, _all.Select(r => r.Platform));
        Choices(ArchitectureChoices, _all.Select(r => r.Architecture));
        Choices(SdCardChoices, [LoanProductRow.Yes, LoanProductRow.No]);
        Choices(AudioInChoices, [LoanProductRow.Yes, LoanProductRow.No]);
        Choices(YearChoices, _all.Select(r => r.Year), descending: true);
        Apply();
    }

    private async Task LoadAsync(bool refresh)
    {
        IsLoading = true;
        try
        {
            var error = await GuardedRun.RunAsync(async () =>
            {
                var json = await _ctx.InvokeAsync(AppManagementMethods.LoanProducts, AppManagementJson.Serialize(new LoanProductsRequest { Refresh = refresh }), CancellationToken.None).ConfigureAwait(true);
                Apply(AppManagementJson.Deserialize<LoanProductsReply>(json));
            }).ConfigureAwait(true);
            if (error is not null)
            {
                _read = true;
                Message = error;
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Search, filters and Only available in one pass; the grid is replaced once.</summary>
    private void Apply()
    {
        var search = (SearchText ?? string.Empty).Trim();
        var types = Chosen(TypeChoices);
        var versions = Chosen(AxisOsChoices);
        var platforms = Chosen(PlatformChoices);
        var architectures = Chosen(ArchitectureChoices);
        var sd = Chosen(SdCardChoices);
        var audio = Chosen(AudioInChoices);
        var years = Chosen(YearChoices);
        var rows = new List<LoanProductRow>(_all.Count);
        foreach (var row in _all)
        {
            if ((OnlyAvailable && !row.IsAvailable)
                || (search.Length > 0 && !row.Haystack.Contains(search, StringComparison.OrdinalIgnoreCase))
                || (types is not null && !types.Contains(row.Type))
                || (versions is not null && !versions.Contains(row.AxisOsMajor))
                || (platforms is not null && !platforms.Contains(row.Platform))
                || (architectures is not null && !architectures.Contains(row.Architecture))
                || (sd is not null && !sd.Contains(row.SdCard))
                || (audio is not null && !audio.Contains(row.AudioIn))
                || (years is not null && !years.Contains(row.Year)))
            {
                continue;
            }

            rows.Add(row);
        }

        var keep = _selected.Select(r => r.Id).ToHashSet();
        _filling = true;
        try
        {
            Products.ReplaceAll(rows);
        }
        finally
        {
            _filling = false;
        }

        _selected = [.. rows.Where(r => keep.Contains(r.Id))];
        SelectionRestored?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(LoanBlockedReason));
        LoanCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The grid was refilled: the view selects <see cref="Selected"/> again.</summary>
    public event EventHandler? SelectionRestored;

    private void ClearFilters()
    {
        foreach (var list in new[] { TypeChoices, AxisOsChoices, PlatformChoices, ArchitectureChoices, SdCardChoices, AudioInChoices, YearChoices })
        {
            list.Set(list.Items, true, []);
        }

        Apply();
    }

    private FilterKind Kind(string name, CheckChoiceList list)
    {
        var kind = new FilterKind(name, list, () => !list.All.Chosen, () => name + ": " + list.Summary, () =>
        {
            list.Set(list.Items, true, []);
            Apply();
        });
        list.Changed += (_, _) =>
        {
            kind.Refresh();
            Apply();
        };
        return kind;
    }

    /// <summary>The values of a filter (null: all).</summary>
    private static HashSet<string>? Chosen(CheckChoiceList list) =>
        list.All.Chosen ? null : list.ChosenValues.OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>The entries of a filter from the products, keeping what was ticked.</summary>
    private static void Choices(CheckChoiceList list, IEnumerable<string> values, bool descending = false)
    {
        var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal);
        var ordered = descending ? distinct.OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase) : distinct.OrderBy(v => v, StringComparer.OrdinalIgnoreCase);
        var all = list.All.Chosen;
        var chosen = all ? [] : list.ChosenValues;
        list.Set(ordered.Select(v => new CheckChoice(v, v)), all, chosen);
    }
}
