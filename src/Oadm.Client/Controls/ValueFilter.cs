using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;

using Oadm.Sdk.Client.Collections;
using Oadm.Sdk.Client.Controls;

namespace Oadm.Client.Controls;

/// <summary>
/// The values a filter chip offers (<see cref="ValueFilterPanel"/>): each with its count, a search from
/// <see cref="SearchFrom"/> values on. Nothing ticked: the filter is not set. The ticked values are kept while the list is
/// filled again.
/// </summary>
public sealed partial class ValueFilter : ObservableObject
{
    /// <summary>The search shows from this many values on.</summary>
    public const int SearchFrom = 10;

    /// <summary>The values a chip names before "+N".</summary>
    private const int NamedValues = 2;

    private readonly HashSet<string> _ticked = new(StringComparer.OrdinalIgnoreCase);
    private List<CheckChoice> _all = [];

    /// <summary>The user ticked or unticked a value.</summary>
    public event EventHandler? Changed;

    /// <summary>The values the search shows.</summary>
    public RangeObservableCollection<CheckChoice> Items { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    /// <summary>The list is long enough for a search.</summary>
    [ObservableProperty]
    public partial bool HasSearch { get; private set; }

    /// <summary>At least one value is ticked.</summary>
    public bool IsSet => _ticked.Count > 0;

    /// <summary>The ticked values.</summary>
    public IReadOnlyCollection<string> Ticked => _ticked;

    /// <summary>"11, 12", "P3265-LVE, Q6135-LE +3".</summary>
    public string Summary
    {
        get
        {
            var listed = _all.Select(i => (string)i.Value!).Where(_ticked.Contains).ToList();
            var names = string.Join(", ", listed.Take(NamedValues));
            return listed.Count > NamedValues ? string.Create(CultureInfo.CurrentCulture, $"{names} +{listed.Count - NamedValues}") : names;
        }
    }

    public bool IsTicked(string value) => _ticked.Contains(value);

    /// <summary>Unticks everything without raising <see cref="Changed"/>.</summary>
    public void Reset()
    {
        _ticked.Clear();
        foreach (var item in _all)
        {
            item.SetChosen(false);
        }
    }

    /// <summary>The values in their order with their counts, the search empty.</summary>
    public void SetItems(IReadOnlyList<KeyValuePair<string, int>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _all = [.. values.Select(v =>
        {
            var item = new CheckChoice(v.Key, string.Create(CultureInfo.CurrentCulture, $"{v.Key} ({v.Value:N0})"));
            item.SetChosen(_ticked.Contains(v.Key));
            item.ChosenChanged += OnChosenChanged;
            return item;
        })];
        HasSearch = _all.Count >= SearchFrom;
        SearchText = "";
        ApplySearch();
    }

    partial void OnSearchTextChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var text = SearchText?.Trim() ?? "";
        Items.ReplaceAll(text.Length == 0 ? _all : _all.Where(i => ((string)i.Value!).Contains(text, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    private void OnChosenChanged(object? sender, EventArgs e)
    {
        var item = (CheckChoice)sender!;
        if (item.Chosen)
        {
            _ticked.Add((string)item.Value!);
        }
        else
        {
            _ticked.Remove((string)item.Value!);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
