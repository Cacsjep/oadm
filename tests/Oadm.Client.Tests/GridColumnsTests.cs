using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Oadm.Sdk.Client.Controls;

namespace Oadm.Client.Tests;

/// <summary>
/// The shared column chooser pieces (docs/spec/visual-style.md "Small and scaled screens"): with many columns the grid
/// scrolls sideways, with few it does not; the saved order comes back and Reset restores the default columns.
/// </summary>
public sealed class GridColumnsTests
{
    private static DataGrid Grid(int columns)
    {
        var grid = new DataGrid();
        for (var i = 0; i < columns; i++)
        {
            grid.Columns.Add(new DataGridTextColumn { Header = "Column " + i, Tag = "c" + i, Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 120 });
        }

        return grid;
    }

    private static bool ScrollsSideways(DataGrid grid) =>
        grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().Any(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal && b.IsEffectivelyVisible);

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task Many_columns_scroll_sideways_and_few_do_not()
    {
        var done = await HeadlessSession.Shared.Dispatch(() =>
        {
            var grid = Grid(18);
            var layout = new GridColumnLayout([.. Enumerable.Range(0, 18).Select(i => new GridColumnDefinition("c" + i, "Column " + i))], [], _ => { });
            using var binder = GridColumnBinder.Attach(grid, layout);
            var window = new Window { Width = 1200, Height = 400, Content = grid };
            window.Show();
            Pump();

            Assert.True(ScrollsSideways(grid)); // many columns: the grid scrolls sideways

            // Few columns: the stars share the whole width.
            foreach (var option in layout.Columns.Skip(4))
            {
                option.IsVisible = false;
            }

            Pump();
            Assert.Equal(4, grid.Columns.Count(c => c.IsVisible));
            Assert.False(ScrollsSideways(grid)); // few columns fit
            window.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(done);
    }

    /// <summary>The user drags the right edge of the column's header.</summary>
    private static void DragEdge(Window window, DataGrid grid, string header, double by)
    {
        var head = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Single(h => h.Content as string == header);
        var edge = head.TranslatePoint(new Point(head.Bounds.Width - 2, head.Bounds.Height / 2), window)!.Value;
        window.MouseMove(edge);
        window.MouseDown(edge, MouseButton.Left);
        window.MouseMove(edge + new Point(by / 2, 0));
        window.MouseMove(edge + new Point(by, 0));
        window.MouseUp(edge + new Point(by, 0), MouseButton.Left);
        Pump();
    }

    /// <summary>
    /// Columns that do not fit can be resized (a DataGrid refuses it while star columns do not fit), the width survives a
    /// restart, and once they fit again they fill the grid as before.
    /// </summary>
    [Fact]
    public async Task Columns_that_do_not_fit_can_be_resized_and_keep_their_width()
    {
        var done = await HeadlessSession.Shared.Dispatch(() =>
        {
            GridColumnDefinition[] columns = [.. Enumerable.Range(0, 5).Select(i => new GridColumnDefinition("c" + i, "Column " + i))];
            IReadOnlyList<GridColumnState> saved = [];
            var grid = Grid(5);
            foreach (var column in grid.Columns)
            {
                column.MinWidth = 100;
            }

            var layout = new GridColumnLayout(columns, saved, s => saved = s);
            using var binder = GridColumnBinder.Attach(grid, layout);
            var window = new Window { Width = 400, Height = 400, Content = grid }; // 5 x 100 px do not fit
            window.Show();
            Pump();

            DragEdge(window, grid, "Column 1", 60);
            var widened = grid.Columns[1].ActualWidth;
            Assert.True(widened > 140, $"the drag widened the column (now {widened})");
            Assert.All(grid.Columns.Where((_, i) => i != 1), c => Assert.Equal(100, c.ActualWidth)); // the others stay
            Assert.True(ScrollsSideways(grid));
            var afterDrag = saved;

            // Room again: the columns fill the grid, the widened one stays the widest.
            window.Width = 1200;
            Pump();
            Assert.False(ScrollsSideways(grid));
            Assert.All(grid.Columns, c => Assert.True(c.Width.IsStar));
            Assert.Equal(grid.Columns[1], grid.Columns.MaxBy(c => c.ActualWidth));
            window.Close();

            // A restart in the small window with what the drag saved.
            var again = Grid(5);
            foreach (var column in again.Columns)
            {
                column.MinWidth = 100;
            }

            using var binder2 = GridColumnBinder.Attach(again, new GridColumnLayout(columns, afterDrag, _ => { }));
            var second = new Window { Width = 400, Height = 400, Content = again };
            second.Show();
            Pump();
            Assert.Equal(widened, again.Columns[1].ActualWidth, 1.0);
            second.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(done);
    }

    /// <summary>The Devices page in a window too small for its columns (a user's report: no resize cursor there).</summary>
    [Fact]
    public async Task The_device_columns_can_be_resized_in_a_small_window()
    {
        var done = await HeadlessSession.Shared.Dispatch(() =>
        {
            using var f = new DevicesFixture();
            f.SeedDevices(TestSupport.Device("1", "B8A44F631339", "10.0.0.48", "AXIS P3265-V"));
            var window = new Window { Width = 1100, Height = 800, Content = new Oadm.Client.Devices.DevicesView { DataContext = f.Devices } };
            window.Show();
            Pump();
            var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "DeviceGrid");
            var model = grid.Columns.Single(c => c.Tag as string == "model");
            var before = model.ActualWidth;
            Assert.True(ScrollsSideways(grid));

            DragEdge(window, grid, "Model", 80);

            Assert.True(model.ActualWidth > before + 40, $"Model was {before} wide and is {model.ActualWidth}");
            window.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(done);
    }

    /// <summary>A window made small and large again leaves the columns as they were.</summary>
    [Fact]
    public async Task A_small_window_for_a_while_changes_no_width()
    {
        var done = await HeadlessSession.Shared.Dispatch(() =>
        {
            var grid = Grid(5);
            for (var i = 0; i < 5; i++)
            {
                grid.Columns[i].MinWidth = 100;
                grid.Columns[i].Width = new DataGridLength(100 + (i * 50), DataGridLengthUnitType.Star);
            }

            using var binder = GridColumnBinder.Attach(grid, new GridColumnLayout([.. Enumerable.Range(0, 5).Select(i => new GridColumnDefinition("c" + i, "Column " + i))], [], _ => { }));
            var window = new Window { Width = 1200, Height = 400, Content = grid };
            window.Show();
            Pump();
            double[] before = [.. grid.Columns.Select(c => c.ActualWidth)];

            window.Width = 400;
            Pump();
            Assert.All(grid.Columns, c => Assert.False(c.Width.IsStar));
            window.Width = 1200;
            Pump();

            Assert.All(grid.Columns.Zip(before), p => Assert.Equal(p.Second, p.First.ActualWidth, 1.0));
            window.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(done);
    }

    /// <summary>A tab switch takes the grid away and back: the chooser still hides and shows its columns.</summary>
    [Fact]
    public async Task The_chooser_still_works_after_the_grid_was_away()
    {
        var done = await HeadlessSession.Shared.Dispatch(() =>
        {
            var grid = Grid(3);
            var layout = new GridColumnLayout([.. Enumerable.Range(0, 3).Select(i => new GridColumnDefinition("c" + i, "Column " + i))], [], _ => { });
            using var binder = GridColumnBinder.Attach(grid, layout);
            var window = new Window { Width = 800, Height = 400, Content = grid };
            window.Show();
            Pump();

            window.Content = new TextBlock(); // another page
            Pump();
            layout.Find("c1")!.IsVisible = false; // chosen while away
            window.Content = grid; // back
            Pump();
            Assert.False(grid.Columns[1].IsVisible);

            layout.Find("c2")!.IsVisible = false;
            layout.Find("c1")!.IsVisible = true;
            Pump();
            Assert.Equal([true, true, false], grid.Columns.Select(c => c.IsVisible));
            window.Close();
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(done);
    }

    [Fact]
    public void The_saved_order_comes_back_and_reset_restores_the_default_columns()
    {
        IReadOnlyList<GridColumnState> saved = [];
        GridColumnDefinition[] definitions = [new("a", "A"), new("b", "B"), new("c", "C", IsDefault: false)];
        var layout = new GridColumnLayout(definitions, [], s => saved = s);
        layout.Find("c")!.IsVisible = true;
        layout.Capture([("b", 0, 200), ("a", 1, 100)]);

        var again = new GridColumnLayout(definitions, saved, _ => { });
        Assert.Equal(["b", "a", "c"], again.VisibleKeys);

        again.ResetToDefault();
        Assert.Equal(["a", "b"], again.VisibleKeys);
    }
}
