using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Oadm.Client.Tags;

/// <summary>
/// The "Group by" icon button of the Devices and Compliance toolbars: a menu No groups, Tag, Site (greyed out with the
/// reason while the server has no sites) and Model with a check mark at the shown one; class <c>active</c> while the grid is grouped.
/// </summary>
public sealed class GroupByButton : Button
{
    public static readonly StyledProperty<DeviceGrouping> GroupingProperty =
        AvaloniaProperty.Register<GroupByButton, DeviceGrouping>(nameof(Grouping), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> HasSitesProperty =
        AvaloniaProperty.Register<GroupByButton, bool>(nameof(HasSites));

    private static readonly (DeviceGrouping Grouping, string Text)[] Choices =
    [
        (DeviceGrouping.None, "No groups"),
        (DeviceGrouping.Tag, "Tag"),
        (DeviceGrouping.Site, "Site"),
        (DeviceGrouping.Model, "Model"),
    ];

    public GroupByButton()
    {
        ToolTip.SetTip(this, "Group by");
        foreach ((DeviceGrouping grouping, string text) in Choices)
        {
            var item = new MenuItem { Header = text, Tag = grouping, ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_, _) => SetCurrentValue(GroupingProperty, grouping);
            Menu.Items.Add(item);
        }

        // A click toggles the check mark of its entry by itself: every opening sets them anew.
        Menu.Opening += (_, _) => UpdateMenu();
        Flyout = Menu;
        UpdateMenu();
    }

    /// <summary>The user's choice; "Site" shows as no groups while there are no sites.</summary>
    public DeviceGrouping Grouping
    {
        get => GetValue(GroupingProperty);
        set => SetValue(GroupingProperty, value);
    }

    public bool HasSites
    {
        get => GetValue(HasSitesProperty);
        set => SetValue(HasSitesProperty, value);
    }

    internal MenuFlyout Menu { get; } = new() { Placement = PlacementMode.BottomEdgeAlignedRight };

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupingProperty || change.Property == HasSitesProperty)
        {
            UpdateMenu();
        }
    }

    private void UpdateMenu()
    {
        DeviceGrouping shown = DeviceGroupings.Shown(Grouping, HasSites);
        Classes.Set("active", shown != DeviceGrouping.None);
        foreach (MenuItem item in Menu.Items.OfType<MenuItem>())
        {
            var grouping = (DeviceGrouping)item.Tag!;
            if (grouping == DeviceGrouping.Site)
            {
                item.IsEnabled = HasSites;
                ToolTip.SetTip(item, HasSites ? null : Devices.DevicesViewModel.NoSitesText);
                ToolTip.SetShowOnDisabled(item, true);
            }

            item.IsChecked = grouping == shown;
        }
    }
}
