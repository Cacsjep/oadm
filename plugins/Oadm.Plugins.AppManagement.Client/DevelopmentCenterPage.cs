using Avalonia.Controls;

using Oadm.Sdk.Client;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>
/// Rail page "Development Center" (docs/spec/development-center.md): the tabs Applications (the chosen devices and their
/// applications), Virtual Loan and My loans; the tasks pane below.
/// </summary>
public sealed class DevelopmentCenterPage : ICorePluginPage
{
    public string PluginId => AppManagementInfo.PluginId;

    public string Title => AppManagementInfo.DisplayName;

    public bool HasOwnCards => true;

    /// <summary>Start, Stop, Remove, the dialog's installs and Developer Mode run as tasks: their progress shows below the page.</summary>
    public bool ShowTasksPane => true;

    public Control CreateView(ICorePluginClientContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return new DevelopmentCenterView { DataContext = new DevelopmentCenterViewModel(ctx) };
    }
}
