using System.ComponentModel;

using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using Oadm.Client.Controls;
using Oadm.Client.LiveView;
using Oadm.Client.Tags;

namespace Oadm.Client.Devices;

public partial class DevicesView : UserControl
{
    private LiveViewViewModel? _liveView;
    private DevicesViewModel? _viewModel;
    private IDisposable? _addRefusal;
    private IDisposable? _columnLayout;

    // Device card : live view split while the panel is open (about 65 : 35), kept when the user drags the splitter.
    private GridLength _deviceColumn = new(65, GridUnitType.Star);
    private GridLength _liveColumn = new(35, GridUnitType.Star);

    public DevicesView()
    {
        InitializeComponent();
        DeviceGrid.CellPointerPressed += OnCellPointerPressed;
        DeviceGrid.Sorting += OnSorting;
        TagGroupRows.Attach(DeviceGrid);
        DeviceGrid.ContextMenu!.Opening += (_, e) => e.Cancel = _viewModel is not { ContextMenuEntries.Count: > 0 }; // nothing selected: no empty menu
        DeviceGrid.KeyDown += OnGridKeyDown; // the grid's only: Del in the search box or the task list removes no device
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// Selections from this size on are taken off the grid while it sorts or regroups and put back after: after a sort or
    /// regroup the grid looks up every selected row in the whole list (quadratic: sorting 30,000 selected rows took 4 s,
    /// 60,000 took 24 s; regrouping 30,000 took 14 s).
    /// </summary>
    public const int LargeSelection = 1_000;

    private bool _ownSort;

    /// <summary>Time the ring gets to paint before a long grid action blocks the UI thread (tests set zero: at once).</summary>
    internal static TimeSpan BusyPaintDelay { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>A long grid action runs with the ring over the grid (tests).</summary>
    internal bool IsGridBusy { get; private set; }

    /// <summary>Long grid actions that showed the ring (tests).</summary>
    internal int BusyRuns { get; private set; }

    private System.Collections.IEnumerable? GridRows => _viewModel is not { } vm ? null : vm.IsGrouped ? vm.TagGrouping.Rows : vm.FilteredDevices;

    /// <summary>
    /// A sort with a large selection: the ring shows first, the selection comes off the grid, the column sorts and the
    /// selection goes back (the view model keeps its selection meanwhile).
    /// </summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (_ownSort)
        {
            _ownSort = false; // the event of the sort below: let it sort
            return;
        }

        if (DeviceGrid.SelectedItems.Count < LargeSelection)
        {
            return;
        }

        // After the grid's sort event: sorting (or changing the selection) inside it takes the grid's slow path.
        e.Handled = true;
        var column = e.Column;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = RunBusyAsync("Sorting", async () =>
        {
            var selection = TakeSelectionOff();
            try
            {
                // The grid raises the sort event again for this sort, in a job of its own: that one is let through. Cleared
                // after the sort in any case, so a sort that raised nothing never makes the next one skip the ring.
                _ownSort = true;
                column.Sort();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
            }
            finally
            {
                _ownSort = false;
                selection.PutBack(GridRows);
            }
        }));
    }

    /// <summary>
    /// Takes a large selection off the grid without telling the view model; <see cref="TakenSelection.PutBack"/> selects
    /// the same rows again in the grid's current rows and hands the result to the view model. Every row selected is told
    /// by the count alone: in a grouped view the grid finds each selected row by walking its group from the start.
    /// </summary>
    /// <param name="exact">The rows themselves even when every row is selected: the rows change before the selection goes
    /// back (a search), so "every row" would select rows that were not selected.</param>
    /// <param name="regrouped">The rows change with the grouping: the devices selected now stay selected, never those of a
    /// collapsed group, which "every row" would add.</param>
    private TakenSelection TakeSelectionOff(bool exact = false, bool regrouped = false)
    {
        int rows = DeviceGrid.ItemsSource switch
        {
            DataGridCollectionView view => view.Count,
            System.Collections.ICollection list => list.Count,
            _ => int.MaxValue,
        };
        bool all = !exact && DeviceGrid.SelectedItems.Count >= rows;
        var keep = !all ? DeviceGrid.SelectedItems.Cast<object>().ToHashSet()
            : regrouped ? DeviceGrid.ItemsSource!.Cast<object>().ToHashSet() // the same rows, without the grid's look-ups
            : null;
        var paused = GridSelection.Pause(DeviceGrid);
        DeviceGrid.SelectedItems.Clear();
        return new TakenSelection(DeviceGrid, keep, paused, all);
    }

    /// <summary>
    /// A selection taken off the grid (<paramref name="keep"/> null: every row). Putting it back: every row in one step; in
    /// the plain grid each run of rows in one step (<see cref="GridRangeSelect"/>); otherwise row by row (the grid looks up
    /// each row it adds in the whole list), from the smaller side (in a grouped view removing a row makes the grid walk the
    /// whole selection). Across a switch of the grouping the devices stay selected: every row of a selected device in the
    /// new groups, every device of a selected row.
    /// </summary>
    private sealed class TakenSelection(DataGrid grid, HashSet<object>? keep, IDisposable paused, bool all)
    {
        private readonly HashSet<DeviceRowViewModel> _devices = keep is null ? [] : [.. DeviceTagGrouping.DistinctDevices(keep)];
        private readonly DeviceGrouping? _grouping = keep?.OfType<DeviceTagRow>().FirstOrDefault()?.Group.Grouping;

        private bool Kept(object row) => row switch
        {
            DeviceTagRow tagRow => all || tagRow.Group.Grouping != _grouping ? _devices.Contains(tagRow.Row) : keep!.Contains(tagRow),
            DeviceRowViewModel device => _devices.Contains(device),
            _ => all || keep!.Contains(row), // a header stands for no device
        };

        public void PutBack(System.Collections.IEnumerable? rows)
        {
            List<object> current = rows is null ? [] : [.. rows.Cast<object>()];
            List<object> selected = [];
            try
            {
                if (grid.SelectedItems.Count > 0)
                {
                    grid.SelectedItems.Clear(); // new rows without a selection: the grid selected its first row by itself
                }

                if (keep is null)
                {
                    grid.SelectAll();
                    selected = current;
                    return;
                }

                var kept = current.ConvertAll(Kept);
                selected = [.. current.Where((_, i) => kept[i])];
                if (selected.Count == current.Count && current.Count > 0)
                {
                    grid.SelectAll();
                }
                else if (selected.Count == 0 || GridRangeSelect.TrySelect(grid, Kept))
                {
                    // nothing to select, or the plain grid took the runs of rows in one step
                }
                else if (selected.Count * 2 > current.Count && grid.ItemsSource is not DataGridCollectionView)
                {
                    grid.SelectAll();
                    foreach (var row in current.Where((_, i) => !kept[i]))
                    {
                        grid.SelectedItems.Remove(row);
                    }
                }
                else
                {
                    foreach (var row in selected)
                    {
                        grid.SelectedItems.Add(row);
                    }
                }
            }
            finally
            {
                paused.Dispose();
                GridSelection.Sync(grid, selected); // the view model gets the selection of the current rows
            }
        }
    }

    /// <summary>Shows the ring over the grid, lets it paint, then runs <paramref name="action"/> on the UI thread.</summary>
    internal Task RunBusyAsync(string text, Action action) => RunBusyAsync(text, () =>
    {
        action();
        return Task.CompletedTask;
    });

    /// <summary>Shows the ring over the grid, lets it paint, then runs <paramref name="action"/> on the UI thread until it ends.</summary>
    internal async Task RunBusyAsync(string text, Func<Task> action)
    {
        GridBusy.Text = text;
        GridBusy.IsVisible = true;
        IsGridBusy = true;
        BusyRuns++;
        try
        {
            // One frame with the ring before the UI thread is busy; without a delay (tests) still after the current job, so
            // the work sees what the job still changes (a second items source when group by tag turns on).
            if (BusyPaintDelay > TimeSpan.Zero)
            {
                await Task.Delay(BusyPaintDelay);
            }
            else
            {
                await Task.Yield();
            }

            await action();
        }
        finally
        {
            GridBusy.IsVisible = false;
            IsGridBusy = false;
        }
    }

    /// <summary>
    /// The grouped rows were rebuilt (tags changed, another "Group by") while many rows are selected: regrouping them in
    /// place takes the grid 14 s at 30,000 devices. This handler runs before the grid's collection view: the grid gets a new
    /// view at once (the selection taken off first), then the selection comes back with the ring meanwhile.
    /// </summary>
    private void OnGroupRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset && _viewModel?.IsGrouped == true)
        {
            if (DeviceGrid.SelectedItems.Count < LargeSelection)
            {
                KeepSelection();
                return;
            }

            ReplaceItemsSource(onlyLargeSelection: true);
        }
    }

    /// <summary>
    /// The plain grid's rows change (a search, a filter, a device added or removed). This handler runs before the grid's,
    /// whose rows are still the old ones here (its view keeps its own copy until its handler runs).
    /// </summary>
    private void OnFilteredRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel is { IsGrouped: false } vm
            && ReferenceEquals(DeviceGrid.ItemsSource, vm.FilteredDevices)
            && TopLevel.GetTopLevel(this) is WindowBase { IsVisible: true })
        {
            KeepSelection();
        }
    }

    /// <summary>
    /// Before the grid takes changed rows: right after it did, exactly the rows selected now that are still shown are
    /// selected again. On its own the grid selects another row when a selected one goes, and one row only when rows change
    /// above it: an action or Export would then take a device nobody chose. Several changes of one job count from the
    /// selection before the first.
    /// A large selection comes off now and goes back in one step (<see cref="GridRangeSelect"/>, about 0.2 s): the grid
    /// looks up every selected row in the whole new list (quadratic: with 100,000 selected and sorted rows a search took
    /// 14 s and clearing it 19 s).
    /// </summary>
    private void KeepSelection()
    {
        if (_restoreSelection is not null)
        {
            return;
        }

        if (DeviceGrid.SelectedItems.Count >= LargeSelection)
        {
            var taken = TakeSelectionOff(exact: true);
            _restoreSelection = () => taken.PutBack(GridRows);
        }
        else
        {
            var chosen = DeviceGrid.SelectedItems.Cast<object>().ToHashSet();
            _restoreSelection = () => SelectOnly(chosen);
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(RestoreSelection, Avalonia.Threading.DispatcherPriority.Send);
    }

    private Action? _restoreSelection;

    /// <summary>Puts a kept selection back now (<see cref="KeepSelection"/>); nothing when none waits.</summary>
    private void RestoreSelection()
    {
        var restore = _restoreSelection;
        _restoreSelection = null;
        restore?.Invoke();
    }

    private void SelectOnly(HashSet<object> chosen)
    {
        foreach (var row in DeviceGrid.SelectedItems.Cast<object>().Where(r => !chosen.Contains(r)).ToList())
        {
            DeviceGrid.SelectedItems.Remove(row);
        }

        if (DeviceGrid.SelectedItems.Count == chosen.Count || GridRows is not { } rows)
        {
            return;
        }

        var selected = DeviceGrid.SelectedItems.Cast<object>().ToHashSet();
        foreach (var row in rows.Cast<object>().Where(r => chosen.Contains(r) && !selected.Contains(r)).ToList())
        {
            DeviceGrid.SelectedItems.Add(row);
        }
    }

    /// <summary>
    /// A new items source. With a large selection it comes off first and goes back after with the ring: the grid would
    /// look up every selected row in the whole new view. <paramref name="onlyLargeSelection"/>: nothing to do otherwise.
    /// </summary>
    private void ReplaceItemsSource(bool onlyLargeSelection = false)
    {
        if (DeviceGrid.SelectedItems.Count < LargeSelection || TopLevel.GetTopLevel(this) is not WindowBase { IsVisible: true })
        {
            if (!onlyLargeSelection)
            {
                ApplyItemsSource();
            }

            return;
        }

        var selection = TakeSelectionOff(regrouped: true);
        ApplyItemsSource();
        _ = RunBusyAsync("Selecting", () => selection.PutBack(GridRows));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_liveView is not null)
        {
            _liveView.PropertyChanged -= OnLiveViewPropertyChanged;
            _liveView = null;
        }

        RestoreSelection();

        // The view model lives longer than this view (a logout closes the window): nothing of the view stays in its events.
        _addRefusal?.Dispose();
        _addRefusal = null;
        _columnLayout?.Dispose();
        _columnLayout = null;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.TagGrouping.Rows.CollectionChanged -= OnGroupRowsChanged;
            _viewModel.FilteredDevices.CollectionChanged -= OnFilteredRowsChanged;
            _viewModel.Compliance.ChecksChanged -= OnComplianceChecksChanged;
            _viewModel.SelectRequested -= OnSelectRequested;
            _viewModel.ShownOrder = null;
            _viewModel = null;
        }

        if (DataContext is DevicesViewModel vm)
        {
            _viewModel = vm;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.TagGrouping.Rows.CollectionChanged += OnGroupRowsChanged; // before any collection view of the rows
            vm.FilteredDevices.CollectionChanged += OnFilteredRowsChanged; // before the grid's view of the rows
            ApplyItemsSource();
            vm.Toolbar.AttachTo(ToolbarPanel, vm.ToolbarContext, TrailingToolbarPanel);
            EmptyAddButton.Flyout = Toolbar.AddToolbarPlugin.CreateMenu(vm.ToolbarContext);
            _addRefusal = Toolbar.AddToolbarPlugin.FollowRefusal(EmptyAddButton, vm.ToolbarContext, null);
            _columnLayout = DeviceGridLayoutBinder.Attach(DeviceGrid, vm.Columns);
            _liveView = vm.LiveView;
            _liveView.PropertyChanged += OnLiveViewPropertyChanged;
            ApplyLiveViewColumns();
            vm.Compliance.ChecksChanged += OnComplianceChecksChanged;
            vm.SelectRequested += OnSelectRequested;
            vm.ShownOrder = ShownDevices;
            ApplyComplianceColumns();
            ApplySiteColumn();
        }
    }

    /// <summary>The devices in the order the grid shows them (copy, one per line); group headers stand for none.</summary>
    private IEnumerable<DeviceRowViewModel> ShownDevices() => DeviceGrid.CollectionView is { } view
        ? ((System.Collections.IEnumerable)view).Cast<object>().OfType<IDeviceGridItem>().Select(i => i.Row).OfType<DeviceRowViewModel>()
        : [];

    /// <summary>
    /// The view model asks for these rows to be selected (the Assistant's tables): the selection comes off and these go on in
    /// one step (a tag row of each in group mode), with the ring for a large one; the first one scrolls into view.
    /// </summary>
    private void OnSelectRequested(object? sender, IReadOnlyList<DeviceRowViewModel> rows)
    {
        RestoreSelection(); // the search or filter just cleared: its selection would come back over this one
        var paused = GridSelection.Pause(DeviceGrid);
        DeviceGrid.SelectedItems.Clear();
        var selection = new TakenSelection(DeviceGrid, [.. rows], paused, all: false);
        void PutBack()
        {
            selection.PutBack(GridRows);
            if (rows.Count > 0)
            {
                DeviceGrid.ScrollIntoView(DeviceGrid.SelectedItem ?? rows[0], null);
            }
        }

        if (rows.Count >= LargeSelection)
        {
            _ = RunBusyAsync("Selecting", PutBack);
        }
        else
        {
            PutBack();
        }
    }

    private const string CheckColumnPrefix = "check:";
    private IReadOnlyList<(string Id, string Name)> _checkColumns = [];

    private void OnComplianceChecksChanged(object? sender, EventArgs e) => ApplyComplianceColumns();

    /// <summary>
    /// The Compliance column (worst result), or with "Show each compliance check" one column per check that is on, after
    /// the Compliance column's place; none while the role may not see compliance.
    /// </summary>
    private void ApplyComplianceColumns()
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        var expanded = vm.ExpandCompliance && vm.HasCompliance && vm.ComplianceColumnOn;
        DeviceGrid.Classes.Set("complianceExpanded", expanded);
        DeviceGrid.Classes.Set("noCompliance", !vm.HasCompliance);
        if (DeviceGrid.Columns.FirstOrDefault(c => c.Tag as string == ColumnLayoutViewModel.ComplianceKey) is { } summary)
        {
            summary.IsVisible = (vm.Columns.Find(ColumnLayoutViewModel.ComplianceKey)?.IsVisible ?? true)
                && !DeviceGridLayoutBinder.HiddenByGroupMode(DeviceGrid, ColumnLayoutViewModel.ComplianceKey);
        }

        var wanted = expanded ? vm.Compliance.Checks.Where(c => c.Enabled).Select(c => (c.Id, c.Name)).ToList() : [];
        if (wanted.SequenceEqual(_checkColumns))
        {
            return;
        }

        _checkColumns = wanted;
        foreach (var column in DeviceGrid.Columns.Where(c => c.Tag is string tag && tag.StartsWith(CheckColumnPrefix, StringComparison.Ordinal)).ToList())
        {
            DeviceGrid.Columns.Remove(column);
        }

        var at = DeviceGrid.Columns.FirstOrDefault(c => c.Tag as string == ColumnLayoutViewModel.ComplianceKey)?.DisplayIndex ?? DeviceGrid.Columns.Count;
        foreach (var check in expanded ? vm.Compliance.Checks.Where(c => c.Enabled) : [])
        {
            var column = Compliance.ComplianceView.CheckColumn(vm.Compliance, check);
            DeviceGrid.Columns.Add(column);
            column.DisplayIndex = Math.Min(++at, DeviceGrid.Columns.Count - 1);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.ShownGrouping))
        {
            ReplaceItemsSource();
        }
        else if (e.PropertyName is nameof(DevicesViewModel.ExpandCompliance) or nameof(DevicesViewModel.HasCompliance) or nameof(DevicesViewModel.ComplianceColumnOn))
        {
            ApplyComplianceColumns();
        }
        else if (e.PropertyName == nameof(DevicesViewModel.HasSites))
        {
            ApplySiteColumn();
        }
    }

    /// <summary>The Site column shows while the server has sites and the column chooser has it on.</summary>
    private void ApplySiteColumn()
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        DeviceGrid.Classes.Set("noSites", !vm.HasSites);
        if (DeviceGrid.Columns.FirstOrDefault(c => c.Tag as string == DevicesViewModel.SiteColumnKey) is { } column)
        {
            column.IsVisible = (vm.Columns.Find(DevicesViewModel.SiteColumnKey)?.IsVisible ?? true)
                && !DeviceGridLayoutBinder.HiddenByGroupMode(DeviceGrid, DevicesViewModel.SiteColumnKey);
        }
    }

    /// <summary>
    /// Normal: the device rows. Group mode: the (device x group) rows in a collection view that keeps the groups in
    /// name order (the devices without one last) whatever column the user sorts by.
    /// </summary>
    private void ApplyItemsSource()
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        DeviceGrid.Classes.Set("tagGroups", vm.IsGrouped);
        DeviceGrid.Classes.Set("byTag", vm.ShownGrouping == DeviceGrouping.Tag);
        DeviceGrid.Classes.Set("bySite", vm.ShownGrouping == DeviceGrouping.Site);
        DeviceGrid.Classes.Set("byModel", vm.ShownGrouping == DeviceGrouping.Model);
        DeviceGrid.ItemsSource = vm.IsGrouped ? vm.TagGrouping.CreateView() : vm.FilteredDevices;
        ApplyGroupColumns(vm);
    }

    /// <summary>
    /// The column the grid is grouped by hides (the group headers name the tag, site or model); otherwise the column chooser
    /// decides.
    /// </summary>
    private void ApplyGroupColumns(DevicesViewModel vm)
    {
        foreach (var column in DeviceGrid.Columns)
        {
            if (column.Tag is "tags" or "model" or DevicesViewModel.SiteColumnKey)
            {
                var key = (string)column.Tag;
                column.IsVisible = (vm.Columns.Find(key)?.IsVisible ?? true) && !DeviceGridLayoutBinder.HiddenByGroupMode(DeviceGrid, key);
            }
        }
    }

    private void OnLiveViewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LiveViewViewModel.IsOpen))
        {
            ApplyLiveViewColumns();
        }
    }

    /// <summary>Open: device card and live view side by side with the splitter between. Closed: the card takes the row.</summary>
    private void ApplyLiveViewColumns()
    {
        ColumnDefinitions columns = DeviceRow.ColumnDefinitions;
        if (_liveView?.IsOpen == true)
        {
            columns[0].Width = _deviceColumn;
            columns[2].Width = _liveColumn;
            columns[0].MinWidth = Resource("Oadm.DevicesCardMinWidth");
            columns[2].MinWidth = Resource("Oadm.LiveViewMinWidth");
        }
        else
        {
            if (columns[2].Width.IsStar)
            {
                _deviceColumn = columns[0].Width;
                _liveColumn = columns[2].Width;
            }

            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[2].Width = new GridLength(0, GridUnitType.Pixel);
            columns[0].MinWidth = 0;
            columns[2].MinWidth = 0;
        }
    }

    private double Resource(string key) => this.TryFindResource(key, out object? value) && value is double d ? d : 0;

    /// <summary>Escape closes the live view.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _liveView?.IsOpen == true)
        {
            _liveView.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Del is Remove: the same rights and the same question.</summary>
    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Handled: false, Key: Key.Delete, KeyModifiers: KeyModifiers.None }
            && _viewModel is { MayRemove: true } vm && vm.RemoveCommand.CanExecute(null))
        {
            vm.RemoveCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Right-click on an unselected row selects it first, like ADM and Explorer.</summary>
    private void OnCellPointerPressed(object? sender, DataGridCellPointerPressedEventArgs e)
    {
        if (e.PointerPressedEventArgs.GetCurrentPoint(DeviceGrid).Properties.IsRightButtonPressed
            && e.Row.DataContext is IDeviceGridItem row
            && !DeviceGrid.SelectedItems.Contains(row))
        {
            DeviceGrid.SelectedItem = row;
        }
    }
}
