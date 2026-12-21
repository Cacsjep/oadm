using Avalonia.Collections;

using CommunityToolkit.Mvvm.ComponentModel;

using Oadm.Client.Devices;
using Oadm.Contracts.V1;

namespace Oadm.Client.Tags;

/// <summary>A row of the device grid in group mode: a group's header or a device in a group.</summary>
public interface ITagGridRow
{
    /// <summary>The group the row belongs to (a header: its own group).</summary>
    TagGroupKey Group { get; }

    /// <summary>
    /// The device; null for a header. Declared here as well: the grid's sort finds a column's path ("Row.Model") on the
    /// list's item type, and an interface does not show the members of the interfaces it extends.
    /// </summary>
    DeviceRowViewModel? Row { get; }
}

/// <summary>
/// A group of the device grid in group mode: one tag (header "Building A · 42 devices" in the tag color), site or model,
/// or the devices without one (last: "No tag", "This server", "Unknown model"). One instance each, reused across rebuilds.
/// It is also the group's header
/// row in the grid's flat list (no device: <see cref="Row"/> is null).
/// </summary>
public sealed partial class TagGroupKey : ObservableObject, ITagGridRow, IDeviceGridItem
{
    public const string NoTagName = "No tag";
    public const string ThisServerName = "This server";
    public const string UnknownModelName = "Unknown model";

    private readonly string? _name;

    internal TagGroupKey(DeviceGrouping grouping, TagInfo? tag = null, string? name = null)
    {
        Grouping = grouping;
        Tag = tag;
        _name = name;
    }

    /// <summary>What the group is one of.</summary>
    public DeviceGrouping Grouping { get; }

    /// <summary>The tag; null for "No tag" and for sites and models.</summary>
    public TagInfo? Tag { get; }

    /// <summary>The group is about tags: its header has the tag color.</summary>
    public bool IsTagGroup => Grouping == DeviceGrouping.Tag;

    /// <summary>The devices without a tag, site or model: always the last group.</summary>
    public bool IsRest => Tag is null && _name is null;

    public string Name => Tag?.Name ?? _name ?? Grouping switch
    {
        DeviceGrouping.Site => ThisServerName,
        DeviceGrouping.Model => UnknownModelName,
        _ => NoTagName,
    };

    /// <summary>Devices in the group (each device once per group).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderText))]
    public partial int Count { get; internal set; }

    /// <summary>"Building A · 42 devices".</summary>
    public string HeaderText => $"{Name} · {TagStore.DevicesText(Count)}";

    /// <summary>Color of the dot and the text; Unspecified (grey) for "No tag" and undefined tags.</summary>
    public TagColor Color => Tag?.Color ?? TagColor.Unspecified;

    /// <summary>The group's devices are shown (the header's chevron).</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    TagGroupKey ITagGridRow.Group => this;

    /// <summary>A header row has no device.</summary>
    public DeviceRowViewModel? Row => null;

    internal void NotifyTagChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(Color));
    }

    public override string ToString() => HeaderText;
}

/// <summary>A device in a group (group mode). A device with three tags is three of these, by site or model it is one.</summary>
public sealed class DeviceTagRow(DeviceRowViewModel row, TagGroupKey group) : IDeviceGridItem, ITagGridRow
{
    public DeviceRowViewModel Row { get; } = row;

    public TagGroupKey Group { get; } = group;

    public override string ToString() => $"{Row.DisplayAddress} in {Group.Name}";
}

/// <summary>
/// Group mode of the device grid: the shown devices by tag, site or model as (device x group) rows, a device with several
/// tags under every one of them, devices without one in the last group. One flat list: each group's header row, then its devices (none while the
/// group is collapsed); the grid never groups by itself (its grouped view finds rows by walking a group from the start:
/// quadratic at 100,000 devices). Rebuilt in O(devices x tags) with one collection reset, only when the shown devices, a
/// device's tags (site, model), the tag names or a group's chevron changed; status and other updates of a row reach the grid through
/// bindings on the shared <see cref="DeviceRowViewModel"/>. Row objects are reused across rebuilds. UI thread only.
/// </summary>
public sealed class DeviceTagGrouping
{
    private readonly Dictionary<TagInfo, TagGroupKey> _keys = [];
    private readonly Dictionary<(DeviceGrouping Grouping, string Name), TagGroupKey> _namedKeys = [];
    private readonly Dictionary<(DeviceRowViewModel Row, TagGroupKey Group), DeviceTagRow> _rows = [];
    private readonly Dictionary<string, object?> _valuesAtBuild = new(StringComparer.Ordinal);
    private readonly Dictionary<TagGroupKey, int> _order = [];
    private IReadOnlyList<DeviceRowViewModel> _source = [];
    private List<TagGroupKey> _groups = [];
    private Dictionary<TagGroupKey, List<DeviceTagRow>> _members = [];

    /// <summary>What the groups are made of; it takes effect with the next <see cref="Rebuild"/>.</summary>
    public DeviceGrouping Grouping { get; set; } = DeviceGrouping.Tag;

    /// <summary>
    /// The grid items of group mode in group order (by name, the devices without one last): each group's header, then its devices in
    /// source order (none while the group is collapsed).
    /// </summary>
    public RangeObservableCollection<ITagGridRow> Rows { get; } = [];

    /// <summary>The groups that have devices, in display order.</summary>
    public IReadOnlyList<TagGroupKey> Groups => _groups;

    /// <summary>Raised after a rebuild changed which groups exist or their order.</summary>
    public event EventHandler? GroupsChanged;

    /// <summary>Builds the rows for the shown devices.</summary>
    public void Rebuild(IReadOnlyList<DeviceRowViewModel> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        _source = devices;
        _valuesAtBuild.Clear();
        var members = new Dictionary<TagGroupKey, List<DeviceTagRow>>();
        var used = new HashSet<(DeviceRowViewModel, TagGroupKey)>();
        foreach (DeviceRowViewModel device in devices)
        {
            object? value = ValueOf(device);
            _valuesAtBuild[device.Id] = value;
            if (Grouping != DeviceGrouping.Tag || device.TagChips.Count == 0)
            {
                Add(device, NamedKey(value as string));
                continue;
            }

            foreach (TagInfo tag in device.TagChips)
            {
                if (!_keys.TryGetValue(tag, out TagGroupKey? key))
                {
                    key = new TagGroupKey(DeviceGrouping.Tag, tag);
                    key.PropertyChanged += OnKeyChanged;
                    _keys[tag] = key;
                }

                Add(device, key);
            }
        }

        // Rows of devices or tags that are gone are not kept.
        if (_rows.Count > used.Count)
        {
            foreach ((DeviceRowViewModel, TagGroupKey) stale in _rows.Keys.Where(k => !used.Contains(k)).ToList())
            {
                _rows.Remove(stale);
            }
        }

        List<TagGroupKey> groups = members.Keys.Where(k => !k.IsRest).ToList();
        groups.Sort((a, b) => a.IsTagGroup ? TagStore.Compare(a.Tag, b.Tag) : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        groups.AddRange(members.Keys.Where(k => k.IsRest));

        foreach (TagGroupKey group in groups)
        {
            group.Count = members[group].Count;
        }

        bool groupsChanged = !groups.SequenceEqual(_groups);
        _groups = groups;
        _members = members;
        _order.Clear();
        for (int i = 0; i < groups.Count; i++)
        {
            _order[groups[i]] = i;
        }

        ShowRows();
        if (groupsChanged)
        {
            GroupsChanged?.Invoke(this, EventArgs.Empty);
        }

        void Add(DeviceRowViewModel device, TagGroupKey key)
        {
            if (!used.Add((device, key)))
            {
                return;
            }

            if (!_rows.TryGetValue((device, key), out DeviceTagRow? row))
            {
                row = new DeviceTagRow(device, key);
                _rows[(device, key)] = row;
            }

            if (!members.TryGetValue(key, out List<DeviceTagRow>? list))
            {
                list = [];
                members[key] = list;
            }

            list.Add(row);
        }
    }

    /// <summary>
    /// A view of <see cref="Rows"/> for the grid: a column sort orders the devices within each group, the groups keep their
    /// order and each header stays first (the group order is always the first sort description).
    /// </summary>
    public DataGridCollectionView CreateView()
    {
        var view = new DataGridCollectionView(Rows);
        var order = DataGridSortDescription.FromComparer(new GroupOrder(_order));
        view.SortDescriptions.Add(order);
        view.SortDescriptions.CollectionChanged += (_, _) =>
        {
            if (view.SortDescriptions.Count == 0 || !ReferenceEquals(view.SortDescriptions[0], order))
            {
                view.SortDescriptions.Remove(order);
                view.SortDescriptions.Insert(0, order);
            }
        };
        return view;
    }

    /// <summary>
    /// Whether any of these devices has other tags (site, model) than at the last rebuild (O(changed ids)): only then the
    /// groups change.
    /// </summary>
    public bool GroupsAffected(IEnumerable<string> deviceIds, Func<string, DeviceRowViewModel?> find)
    {
        ArgumentNullException.ThrowIfNull(deviceIds);
        ArgumentNullException.ThrowIfNull(find);
        foreach (string id in deviceIds)
        {
            DeviceRowViewModel? row = find(id);
            // Tags compare by reference (a row keeps its list until its tags change), site and model names by text.
            if (row is not null && _valuesAtBuild.TryGetValue(id, out object? value) && !Equals(value, ValueOf(row)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Tag names or colors changed: the headers follow, the order may change.</summary>
    public void OnTagsRenamed()
    {
        foreach (TagGroupKey key in _keys.Values)
        {
            key.NotifyTagChanged();
        }

        Rebuild(_source);
    }

    /// <summary>The distinct devices of grid items (a device selected under two tags counts once), in first-seen order.</summary>
    public static List<DeviceRowViewModel> DistinctDevices(IEnumerable<object?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var seen = new HashSet<DeviceRowViewModel>();
        var result = new List<DeviceRowViewModel>();
        foreach (object? item in items)
        {
            if (item is IDeviceGridItem { Row: { } row } && seen.Add(row))
            {
                result.Add(row);
            }
        }

        return result;
    }

    /// <summary>What decides the device's groups: its tag list, or the name of its site or model (null without one).</summary>
    private object? ValueOf(DeviceRowViewModel device) => Grouping switch
    {
        DeviceGrouping.Site => device.SiteName,
        DeviceGrouping.Model => string.IsNullOrEmpty(device.Model) ? null : device.Model,
        _ => device.Tags,
    };

    /// <summary>The group of a site or model, or (null) of the devices without one.</summary>
    private TagGroupKey NamedKey(string? name)
    {
        if (!_namedKeys.TryGetValue((Grouping, name ?? ""), out TagGroupKey? key))
        {
            key = new TagGroupKey(Grouping, name: name);
            key.PropertyChanged += OnKeyChanged;
            _namedKeys[(Grouping, name ?? "")] = key;
        }

        return key;
    }

    /// <summary>The flat list: each group's header, then its devices unless it is collapsed.</summary>
    private void ShowRows()
    {
        var rows = new List<ITagGridRow>(_members.Values.Sum(m => m.Count) + _groups.Count);
        foreach (TagGroupKey group in _groups)
        {
            rows.Add(group);
            if (group.IsExpanded)
            {
                rows.AddRange(_members[group]);
            }
        }

        Rows.ReplaceAll(rows);
    }

    private void OnKeyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TagGroupKey.IsExpanded) && sender is TagGroupKey key && _order.ContainsKey(key))
        {
            ShowRows();
        }
    }

    /// <summary>By group (name order, the devices without one last), the header before the group's devices.</summary>
    private sealed class GroupOrder(Dictionary<TagGroupKey, int> order) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y) => Rank(x).CompareTo(Rank(y));

        private long Rank(object? item) => item switch
        {
            TagGroupKey key => order.GetValueOrDefault(key, int.MaxValue) * 2L,
            DeviceTagRow row => (order.GetValueOrDefault(row.Group, int.MaxValue) * 2L) + 1,
            _ => long.MaxValue,
        };
    }
}
