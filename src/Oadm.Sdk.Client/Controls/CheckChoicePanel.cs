using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;

namespace Oadm.Sdk.Client.Controls;

/// <summary>
/// The editor of a filter chip with check boxes (SDK 0.17.0, <see cref="FilterBar"/>): the entries of a
/// <see cref="CheckChoiceList"/> (its DataContext), All first, one check box each, scrolling above 360 px. License Plate Center's
/// Result and Tags, Development Center's product filters. Give it as the DataTemplate of <c>ui:CheckChoiceList</c>.
/// </summary>
public sealed class CheckChoicePanel : UserControl
{
    public CheckChoicePanel()
    {
        var items = new ItemsControl
        {
            MinWidth = 220,
            ItemTemplate = new FuncDataTemplate<CheckChoice>((_, _) =>
            {
                var box = new CheckBox { Margin = new Avalonia.Thickness(0, 2) };
                box.Bind(ContentProperty, new Binding(nameof(CheckChoice.Name)));
                box.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(CheckChoice.Chosen)) { Mode = BindingMode.TwoWay });
                return box;
            }),
        };
        items.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(CheckChoiceList.Entries)));
        Content = new ScrollViewer
        {
            MaxHeight = 360,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = items,
        };
    }
}
