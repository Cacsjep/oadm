using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;

namespace Oadm.Client.Tasks;

/// <summary>A plugin's command on the selected tasks it applies to (<see cref="ITaskAction"/>) as a button of the tasks pane's header.</summary>
public sealed class TaskActionItem
{
    internal TaskActionItem(ITaskAction action, IReadOnlyList<TaskActionTask> tasks, Func<TaskActionItem, Task> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        Action = action ?? throw new ArgumentNullException(nameof(action));
        Tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        RunCommand = new AsyncRelayCommand(() => run(this));
    }

    public ITaskAction Action { get; }

    public IReadOnlyList<TaskActionTask> Tasks { get; }

    public string Text => Action.Text;

    public string? IconKey => Action.IconKey ?? "plugin";

    public string? Tooltip => Action.Tooltip;

    /// <summary>Runs the action; disabled while it runs.</summary>
    public IAsyncRelayCommand RunCommand { get; }
}
