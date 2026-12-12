using Avalonia.Controls;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>The Virtual Loan tab. Layout only: hands the grid's selection over in one step and selects it again after a refill.</summary>
public partial class VirtualLoanView : UserControl
{
    private VirtualLoanViewModel? _viewModel;
    private bool _reselecting;

    public VirtualLoanView()
    {
        InitializeComponent();
        ProductsGrid.SelectionChanged += (_, _) =>
        {
            if (!_reselecting)
            {
                _viewModel?.SetSelection(ProductsGrid.SelectedItems.OfType<LoanProductRow>());
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.SelectionRestored -= OnSelectionRestored;
        }

        _viewModel = DataContext as VirtualLoanViewModel;
        if (_viewModel is not null)
        {
            _viewModel.SelectionRestored += OnSelectionRestored;
        }
    }

    private void OnSelectionRestored(object? sender, EventArgs e)
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        _reselecting = true;
        try
        {
            ProductsGrid.SelectedItems.Clear();
            foreach (var row in vm.Selected)
            {
                ProductsGrid.SelectedItems.Add(row);
            }
        }
        finally
        {
            _reselecting = false;
        }
    }
}
