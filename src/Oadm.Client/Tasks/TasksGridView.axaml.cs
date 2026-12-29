using System.Collections.Specialized;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

using Oadm.Client.Controls;

namespace Oadm.Client.Tasks;

public partial class TasksGridView : UserControl
{
    private TasksViewModel? _viewModel;
    private bool _puttingBack;

    public TasksGridView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.Tasks.CollectionChanged -= OnTasksChanged;
        }

        _viewModel = DataContext as TasksViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Tasks.CollectionChanged += OnTasksChanged; // before the grid's view of the rows
        }

        TaskGrid.ItemsSource = _viewModel?.Tasks;
    }

    /// <summary>Del is the pane's Delete: the same tasks, rights and question.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None } && _viewModel?.DeleteCommand is { } delete && delete.CanExecute(null))
        {
            delete.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Tasks came or went: the grid would drop a selection of several rows (down to one). This handler runs before the grid's:
    /// the selection comes off without telling the view model and the rows still there go back once the grid took the change.
    /// </summary>
    private void OnTasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_puttingBack)
        {
            return; // several changes in one step: the first one took the selection
        }

        _puttingBack = true;
        HashSet<object> keep = [.. TaskGrid.SelectedItems.Cast<object>()];
        IDisposable paused = GridSelection.Pause(TaskGrid);
        TaskGrid.SelectedItems.Clear();
        Dispatcher.UIThread.Post(() => PutBack(keep, paused), DispatcherPriority.Send);
    }

    private void PutBack(HashSet<object> keep, IDisposable paused)
    {
        _puttingBack = false;
        List<object> selected = [.. (_viewModel?.Tasks ?? []).Where(keep.Contains)];
        try
        {
            TaskGrid.SelectedItems.Clear(); // the grid may have selected a row by itself
            if (selected.Count > 0 && !GridRangeSelect.TrySelect(TaskGrid, keep.Contains))
            {
                foreach (object row in selected)
                {
                    TaskGrid.SelectedItems.Add(row);
                }
            }
        }
        finally
        {
            paused.Dispose();
            GridSelection.Sync(TaskGrid, selected);
        }
    }
}
