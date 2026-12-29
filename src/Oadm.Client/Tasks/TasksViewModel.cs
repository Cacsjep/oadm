using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

using Oadm.Client.Api;
using Oadm.Client.Devices;
using Oadm.Client.Dialogs;
using Oadm.Client.Infrastructure;
using Oadm.Sdk.Client;

namespace Oadm.Client.Tasks;

/// <summary>The resizable, collapsible Tasks pane below the device grid.</summary>
public sealed partial class TasksViewModel : ObservableObject
{
    private readonly TaskStore _store;
    private readonly DeviceStore _devices;
    private readonly IOadmApi _api;
    private readonly IDialogService _dialogs;
    private readonly IClientSettingsStore _settings;
    private readonly ILogger<TasksViewModel> _logger;
    private readonly Shell.UserSession? _session;

    public const double DefaultPaneHeight = 260;
    public const double MinPaneHeight = 120;

    public TasksViewModel(TaskStore store, DeviceStore devices, IOadmApi api, IDialogService dialogs,
        IClientSettingsStore settings, ILogger<TasksViewModel> logger, Shell.UserSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);
        _session = session;
        if (session is not null)
        {
            // A role change: the pane's buttons follow what the role allows now.
            session.PermissionsChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(MayCancel));
                OnPropertyChanged(nameof(MayDelete));
                OnPropertyChanged(nameof(MayDeleteAll));
                NotifySelectionCommands();
                DeleteAllCommand.NotifyCanExecuteChanged();
            };
        }

        _store = store;
        _devices = devices;
        _api = api;
        _dialogs = dialogs;
        _settings = settings;
        _logger = logger;
        IsExpanded = settings.Current.BottomPaneExpanded;
        PaneHeight = settings.Current.TasksPaneHeight >= MinPaneHeight ? settings.Current.TasksPaneHeight : DefaultPaneHeight;
        store.Tasks.CollectionChanged += (_, _) =>
        {
            DeleteAllCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(IsEmpty));
        };
        SelectedTasks.CollectionChanged += (_, _) =>
        {
            NotifySelectionCommands();
            UpdateActions();
        };
        store.Changed += (_, task) =>
        {
            OnPropertyChanged(nameof(ActiveCount));
            OnPropertyChanged(nameof(HasActive));
            OnPropertyChanged(nameof(ActiveCountText));
            DeleteAllCommand.NotifyCanExecuteChanged();
            if (SelectedTasks.Count > 0 && (task is null || SelectedTasks.Contains(task)))
            {
                if (SelectedTasks.Any(t => store.Find(t.Id) != t))
                {
                    SelectedTasks.ReplaceAll([.. SelectedTasks.Where(t => store.Find(t.Id) == t)]); // deleted ones are gone
                }

                NotifySelectionCommands();
                UpdateActions();
            }
        };
    }

    public ObservableCollection<TaskRowViewModel> Tasks => _store.Tasks;

    /// <summary>No task in the history: the grid shows a one-line hint.</summary>
    public bool IsEmpty => _store.Tasks.Count == 0;

    public int ActiveCount => _store.ActiveCount;
    public bool HasActive => ActiveCount > 0;
    public string ActiveCountText => ActiveCount.ToString(CultureInfo.CurrentCulture);

    /// <summary>The selected tasks (Shift, Ctrl, Ctrl+A), kept in sync with the grid.</summary>
    public RangeObservableCollection<TaskRowViewModel> SelectedTasks { get; } = [];

    /// <summary>The one selected task; null while none or several are selected.</summary>
    public TaskRowViewModel? SelectedTask
    {
        get => SelectedTasks.Count == 1 ? SelectedTasks[0] : null;
        set => SelectedTasks.ReplaceAll(value is null ? [] : [value]);
    }

    private Func<IReadOnlyList<ITaskAction>>? _actions;
    private IToolbarContext? _actionContext;

    /// <summary>The commands of plugins on the selected tasks (Run again of Provisioning), in the pane's header.</summary>
    public ObservableCollection<TaskActionItem> SelectedActions { get; } = [];

    /// <summary>Whether <see cref="SelectedActions"/> has any (the header shows them).</summary>
    public bool HasSelectedActions => SelectedActions.Count > 0;

    /// <summary>
    /// The plugins' task commands the user may run now (<see cref="Devices.Toolbar.DeviceToolbar.TaskActions"/>) and the
    /// Devices page's context they run with; set by the Devices page.
    /// </summary>
    public void UseTaskActions(Func<IReadOnlyList<ITaskAction>> actions, IToolbarContext ctx)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _actionContext = ctx ?? throw new ArgumentNullException(nameof(ctx));
        UpdateActions();
    }

    /// <summary>Reads which plugin commands fit the selected tasks again (the selection, its state, the role or the plugins changed).</summary>
    public void UpdateActions()
    {
        var shown = new List<TaskActionItem>();
        if (SelectedTasks.Count > 0 && _actions is { } actions && _actionContext is { } ctx)
        {
            List<TaskActionTask> tasks = [.. SelectedTasks.Select(ToActionTask)];
            foreach (ITaskAction action in actions())
            {
                List<TaskActionTask> applies;
                try
                {
                    applies = [.. tasks.Where(action.AppliesTo)];
                }
#pragma warning disable CA1031 // A plugin that cannot answer shows no command; the tasks pane goes on.
                catch (Exception)
#pragma warning restore CA1031
                {
                    applies = [];
                }

                if (applies.Count > 0)
                {
                    shown.Add(SelectedActions.FirstOrDefault(a => a.Action == action && a.Tasks.SequenceEqual(applies)) ?? new TaskActionItem(action, applies, RunActionAsync));
                }
            }
        }

        if (!shown.SequenceEqual(SelectedActions))
        {
            SelectedActions.Clear();
            foreach (TaskActionItem item in shown)
            {
                SelectedActions.Add(item);
            }

            OnPropertyChanged(nameof(HasSelectedActions));
        }

        async Task RunActionAsync(TaskActionItem item)
        {
            if (_actionContext is not { } context)
            {
                return;
            }

            try
            {
                await item.Action.RunAsync(context, item.Tasks, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogActionFailed(_logger, ex, item.Action.Id, TasksText(item.Tasks.Count, item.Tasks[0].Name));
                await _dialogs.ShowMessageAsync(item.Action.Text, Oadm.Sdk.Client.ServerErrors.Message(ex)).ConfigureAwait(true);
            }
        }
    }

    /// <summary>A task row as a plugin's task command sees it.</summary>
    internal static TaskActionTask ToActionTask(TaskRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var device = Guid.TryParse(row.DeviceId, out var id) ? id : Guid.Empty;
        return new TaskActionTask(row.Id, row.PluginId, device, Oadm.Client.Plugins.TaskDialogContext.StateOf(row, row.Id, device).Status, row.Name);
    }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    /// <summary>Height of the expanded pane, changed by the splitter above it. Persisted per client.</summary>
    [ObservableProperty]
    public partial double PaneHeight { get; set; }

    partial void OnIsExpandedChanged(bool value)
    {
        _settings.Current.BottomPaneExpanded = value;
        _settings.Save();
    }

    partial void OnPaneHeightChanged(double value)
    {
        _settings.Current.TasksPaneHeight = value;
        _settings.Save();
    }

    /// <summary>Called by the view when the user finished dragging the splitter.</summary>
    public void CommitPaneHeight(double height)
    {
        if (double.IsFinite(height))
        {
            PaneHeight = Math.Max(MinPaneHeight, Math.Round(height));
        }
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Makes the pane visible, e.g. after a task was started.</summary>
    [RelayCommand]
    private void ShowTasks() => IsExpanded = true;

    /// <summary>The role may cancel tasks ("tasks.cancel"; without a session, in tests: yes).</summary>
    public bool MayCancel => _session?.Has(Oadm.Sdk.Plugins.HostPermissionKeys.TasksCancel) ?? true;

    /// <summary>The role may delete single tasks ("tasks.delete").</summary>
    public bool MayDelete => _session?.Has(Oadm.Sdk.Plugins.HostPermissionKeys.TasksDelete) ?? true;

    /// <summary>The role may delete the whole task list ("tasks.deleteAll").</summary>
    public bool MayDeleteAll => (_session?.Has(Oadm.Sdk.Plugins.HostPermissionKeys.TasksDeleteAll) ?? true) && (_session?.HasAllDevices ?? true);

    private bool HasOneSelected => SelectedTasks.Count == 1;
    private bool CanCancel => MayCancel && SelectedTasks.Any(t => t.IsActive);
    private bool CanDelete => MayDelete && SelectedTasks.Any(t => !t.IsActive);

    [RelayCommand(CanExecute = nameof(HasOneSelected))]
    private async Task DetailsAsync()
    {
        if (SelectedTask is { } task)
        {
            var details = new TaskDetailsViewModel(task, _devices);
            await details.LoadLogAsync(_api, CancellationToken.None).ConfigureAwait(true);
            await _dialogs.ShowTaskDetailsAsync(details).ConfigureAwait(true);
        }
    }

    /// <summary>Cancels the selected tasks that are not over yet; several ask first.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task CancelAsync()
    {
        List<TaskRowViewModel> tasks = [.. SelectedTasks.Where(t => t.IsActive)];
        if (tasks.Count > 1 && !await _dialogs.ConfirmAsync("Cancel tasks", $"Cancel {tasks.Count:N0} tasks?", "Cancel tasks").ConfigureAwait(true))
        {
            return;
        }

        await ForEachAsync("cancel", "Cancelling", "cancelled", tasks, _api.CancelTaskAsync).ConfigureAwait(true);
    }

    /// <summary>Deletes the selected tasks that are over; several ask first.</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        List<TaskRowViewModel> tasks = [.. SelectedTasks.Where(t => !t.IsActive)];
        if (tasks.Count > 1 && !await _dialogs.ConfirmAsync("Delete tasks",
            $"Delete {tasks.Count:N0} tasks from the history? This cannot be undone.", "Delete").ConfigureAwait(true))
        {
            return;
        }

        await ForEachAsync("delete", "Deleting", "deleted", tasks, _api.DeleteTaskAsync).ConfigureAwait(true);
    }

    /// <summary>Server calls at a time for the selected tasks.</summary>
    private const int ParallelCalls = 8;

    /// <summary>One server call per task; a failure does not stop the others, all of them make one message at the end.</summary>
    private async Task ForEachAsync(string verb, string doing, string done, List<TaskRowViewModel> tasks, Func<string, CancellationToken, Task> call)
    {
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        Task RunAsync() => Parallel.ForEachAsync(tasks, new ParallelOptions { MaxDegreeOfParallelism = ParallelCalls }, async (task, ct) =>
        {
            try
            {
                await call(task.Id, ct).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Reported below, with the other tasks that failed.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogActionFailed(_logger, ex, verb, task.Name);
                failures.Enqueue(ex);
            }
        });

        if (tasks.Count > 1)
        {
            await Work.RunAsync($"{doing} {tasks.Count:N0} tasks", RunAsync).ConfigureAwait(true);
        }
        else
        {
            await RunAsync().ConfigureAwait(true);
        }

        if (failures.TryPeek(out Exception? first))
        {
            string title = (verb == "cancel" ? "Cancel " : "Delete ") + (tasks.Count == 1 ? "task" : "tasks");
            string what = tasks.Count == 1 ? "The task" : $"{failures.Count:N0} of {tasks.Count:N0} tasks";
            await _dialogs.ShowMessageAsync(title, $"{what} could not be {done}: {first.Message}").ConfigureAwait(true);
        }
    }

    private static string TasksText(int count, string first) => count == 1 ? first : $"{first} and {count - 1} more";

    private bool HasTasks => MayDeleteAll && Tasks.Count > 0;

    [RelayCommand(CanExecute = nameof(HasTasks))]
    private async Task DeleteAllAsync()
    {
        int active = ActiveCount;
        string message = active > 0
            ? $"Delete all {Tasks.Count} tasks? Running tasks are cancelled first."
            : $"Delete all {Tasks.Count} tasks from the history? This cannot be undone.";
        if (!await _dialogs.ConfirmAsync("Delete all tasks", message, "Delete all").ConfigureAwait(true))
        {
            return;
        }

        try
        {
            await Work.RunAsync("Deleting the tasks", () => _api.DeleteAllTasksAsync(CancellationToken.None)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            LogActionFailed(_logger, ex, "delete", "all");
            await _dialogs.ShowMessageAsync("Delete all tasks", "The tasks could not be deleted: " + ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>The progress row of the tasks pane (Delete all on a long history).</summary>
    public Oadm.Client.Infrastructure.WorkIndicator Work { get; } = new();

    private void NotifySelectionCommands()
    {
        DetailsCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not {Action} task {Name}")]
    private static partial void LogActionFailed(ILogger logger, Exception ex, string action, string name);
}
