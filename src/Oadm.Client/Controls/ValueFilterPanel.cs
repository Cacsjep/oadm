using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;

using Oadm.Sdk.Client.Controls;

namespace Oadm.Client.Controls;

/// <summary>
/// The editor of a filter chip whose values can be many (the DataTemplate of <see cref="ValueFilter"/>, Devices page): a
/// search above a virtualized list of check boxes with counts. Short fixed lists use <see cref="CheckChoicePanel"/>.
/// </summary>
public sealed class ValueFilterPanel : UserControl
{
    public ValueFilterPanel()
    {
        var search = new SearchBox { Margin = new Thickness(0, 0, 0, 8) };
        search.Bind(SearchBox.TextProperty, new Binding(nameof(ValueFilter.SearchText)) { Mode = BindingMode.TwoWay });
        search.Bind(IsVisibleProperty, new Binding(nameof(ValueFilter.HasSearch)));
        DockPanel.SetDock(search, Dock.Top);

        var items = new ItemsControl
        {
            Name = "FilterValues",
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<CheckChoice>((_, _) =>
            {
                var box = new CheckBox { Margin = new Thickness(0, 2) };
                box.Bind(ContentProperty, new Binding(nameof(CheckChoice.Name)));
                box.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(CheckChoice.Chosen)) { Mode = BindingMode.TwoWay });
                return box;
            }),
        };
        items.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(ValueFilter.Items)));
        Content = new DockPanel
        {
            MinWidth = 220,
            MaxHeight = 400,
            Children =
            {
                search,
                new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = items },
            },
        };
    }
}
