using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>
/// The Development Center page. Layout only: the tabs, the Loan dialog and the clipboard (<see cref="ILoanDialogs"/>); the
/// view model follows the server while the view is in the visual tree.
/// </summary>
public partial class DevelopmentCenterView : UserControl, ILoanDialogs
{
    private DevelopmentCenterViewModel? _viewModel;

    public DevelopmentCenterView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var old = _viewModel;
        _viewModel = DataContext as DevelopmentCenterViewModel;
        if (ReferenceEquals(old, _viewModel))
        {
            return;
        }

        old?.Deactivate();
        if (_viewModel is { } vm)
        {
            vm.Dialogs = this;
            if (TopLevel.GetTopLevel(this) is not null)
            {
                vm.Activate();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel?.Activate();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _viewModel?.Deactivate();
        base.OnDetachedFromVisualTree(e);
    }

    public async Task<bool> ShowLoanAsync(LoanDialogViewModel loan)
    {
        ArgumentNullException.ThrowIfNull(loan);
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return false;
        }

        var window = new LoanDialogWindow { DataContext = loan };
        loan.CloseRequested += (_, result) => window.Close(result);
        return await window.ShowDialog<bool>(owner).ConfigureAwait(true);
    }

    public async Task CopyAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }
}
