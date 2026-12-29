using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;

using Oadm.Client.Controls;
using Oadm.Client.Tags;
using Oadm.Sdk.Client.Controls;
using Oadm.Sdk.Devices;

namespace Oadm.Client.Devices;

/// <summary>
/// The filters of the Devices page (docs/spec/main-window.md "Filter"): one <see cref="ValueFilter"/> per kind, shown as
/// the shared filter chips. Ticked values of one filter are alternatives, different filters must all match. Nothing is
/// kept after the client closes.
/// </summary>
public sealed partial class DeviceFilters : ObservableObject
{
    /// <summary>The entry for devices whose value OADM does not know yet.</summary>
    public const string UnknownText = "Unknown";

    /// <summary>The entry for devices on the server's own network.</summary>
    public const string NoSiteText = "No site";

    private readonly List<DeviceValueFilter> _all;
    private readonly DeviceValueFilter _site;
    private readonly Dictionary<DeviceValueFilter, FilterKind> _kinds;
    private readonly Func<DeviceValueFilter, IEnumerable<DeviceRowViewModel>> _candidates;
    private bool _hasSites;

    /// <param name="candidates">The devices the search and every filter but the given one let through: what its editor lists and counts.</param>
    public DeviceFilters(Func<DeviceValueFilter, IEnumerable<DeviceRowViewModel>> candidates)
    {
        _candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
        _site = new DeviceValueFilter("Site", d => d.SiteName, NoSiteText);
        _all =
        [
            new("Status", d => d.StatusText, UnknownText),
            new("Model", d => d.Model, UnknownText),
            new("Device type", d => d.Kind == DeviceKind.Unknown ? null : DeviceKinds.Text(d.Kind), UnknownText),
            new("AXIS OS", d => MajorVersion(d.FirmwareVersion), UnknownText) { NewestFirst = true },
            new("SoC", d => d.Soc, UnknownText),
            new("Architecture", d => d.Architecture, UnknownText),
            new("Tag", d => d.Tags, TagGroupKey.NoTagName),
            _site,
        ];
        foreach (var filter in _all)
        {
            filter.Values.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }

        _kinds = _all.ToDictionary(f => f, Kind);
        Chips = CreateChips();
    }

    /// <summary>What is ticked changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The Filter menu and the chips; Site only while the server has sites.</summary>
    [ObservableProperty]
    public partial FilterSet Chips { get; private set; }

    /// <summary>At least one filter narrows the list.</summary>
    public bool IsSet => _all.Any(f => f.Values.IsSet);

    /// <summary>The filter with this name (tests).</summary>
    public DeviceValueFilter this[string name] => _all.Single(f => f.Name == name);

    /// <summary>The server has sites (or the last one is gone: its filter is cleared).</summary>
    public void SetHasSites(bool value)
    {
        if (_hasSites == value)
        {
            return;
        }

        _hasSites = value;
        var wasSet = _site.Values.IsSet;
        if (!value)
        {
            _site.Values.Reset();
        }

        Chips = CreateChips();
        if (wasSet && !value)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The device passes every filter (<paramref name="except"/>: but this one).</summary>
    public bool Matches(DeviceRowViewModel device, DeviceValueFilter? except = null)
    {
        foreach (var filter in _all)
        {
            if (filter != except && !filter.Matches(device))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Every filter back to all devices, <see cref="Changed"/> once.</summary>
    public void Clear()
    {
        if (Chips.CanClear)
        {
            Chips.ClearCommand.Execute(null);
        }
    }

    private void ClearValues()
    {
        var wasSet = IsSet;
        foreach (var filter in _all)
        {
            filter.Values.Reset();
        }

        if (wasSet)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private FilterSet CreateChips() => new([.. _all.Where(f => f != _site || _hasSites).Select(f => _kinds[f])], ClearValues);

    private FilterKind Kind(DeviceValueFilter filter)
    {
        var kind = new FilterKind(filter.Name, filter.Values, () => filter.Values.IsSet, () => filter.Values.IsSet ? $"{filter.Name}: {filter.Values.Summary}" : filter.Name, () =>
        {
            filter.Values.Reset();
            Changed?.Invoke(this, EventArgs.Empty);
        });
        kind.Opening += (_, _) => filter.Fill(_candidates(filter));
        filter.Values.Changed += (_, _) => kind.Refresh();
        return kind;
    }

    /// <summary>"11" of "11.11.73"; null while the version is not known.</summary>
    internal static string? MajorVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var text = version.Trim();
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 ? text[..dot] : text;
    }
}

/// <summary>One filter of the Devices page: which value (or values, tags) a device has.</summary>
public sealed class DeviceValueFilter
{
    private readonly Func<DeviceRowViewModel, string?>? _value;
    private readonly Func<DeviceRowViewModel, IReadOnlyList<string>>? _many;
    private readonly string _emptyText;

    public DeviceValueFilter(string name, Func<DeviceRowViewModel, string?> value, string emptyText)
    {
        Name = name;
        _value = value;
        _emptyText = emptyText;
    }

    public DeviceValueFilter(string name, Func<DeviceRowViewModel, IReadOnlyList<string>> values, string emptyText)
    {
        Name = name;
        _many = values;
        _emptyText = emptyText;
    }

    /// <summary>The entry of the Filter menu.</summary>
    public string Name { get; }

    /// <summary>Versions: 13 before 9.</summary>
    public bool NewestFirst { get; init; }

    /// <summary>The values to tick.</summary>
    public ValueFilter Values { get; } = new();

    /// <summary>Nothing ticked, or the device has a ticked value.</summary>
    public bool Matches(DeviceRowViewModel device)
    {
        if (!Values.IsSet)
        {
            return true;
        }

        if (_value is not null)
        {
            return Values.IsTicked(OrEmpty(_value(device)));
        }

        var many = _many!(device);
        return many.Count == 0 ? Values.IsTicked(_emptyText) : many.Any(Values.IsTicked);
    }

    /// <summary>Lists the values of <paramref name="devices"/> with their counts, O(n); ticked ones stay listed.</summary>
    internal void Fill(IEnumerable<DeviceRowViewModel> devices)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (_value is not null)
            {
                Count(OrEmpty(_value(device)));
                continue;
            }

            var many = _many!(device);
            if (many.Count == 0)
            {
                Count(_emptyText);
            }

            foreach (var value in many)
            {
                Count(value);
            }
        }

        foreach (var ticked in Values.Ticked)
        {
            counts.TryAdd(ticked, 0);
        }

        var ordered = counts.Where(c => c.Key != _emptyText);
        ordered = NewestFirst
            ? ordered.OrderByDescending(c => int.TryParse(c.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1)
            : ordered.OrderBy(c => c.Key, StringComparer.CurrentCultureIgnoreCase);
        Values.SetItems([.. ordered, .. counts.Where(c => c.Key == _emptyText)]); // "Unknown", "No tag" last

        void Count(string value) => counts[value] = counts.GetValueOrDefault(value) + 1;
    }

    private string OrEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? _emptyText : value;
}
