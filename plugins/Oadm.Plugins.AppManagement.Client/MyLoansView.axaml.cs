using Avalonia.Controls;
using Avalonia.Interactivity;

using Oadm.Sdk.Client.Controls;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>The My loans tab. Layout only: a row's ⋯ menu.</summary>
public partial class MyLoansView : UserControl
{
    public const string OpenInOadm = "Open in OADM";
    public const string CopyPassword = "Copy password";
    public const string OpenWebInterface = "Open web interface";

    public MyLoansView()
    {
        InitializeComponent();
    }

    /// <summary>The entries of a row's menu: Open in OADM and Open web interface (Web View on) while the camera is in OADM, Copy password, then Return apart and red.</summary>
    public static IReadOnlyList<IssuedCertificateAction> MenuOf(MyLoansViewModel vm, MyLoanRow row)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(row);
        List<IssuedCertificateAction> items = [];
        if (row.IsInOadm)
        {
            items.Add(new(OpenInOadm, vm.OpenInOadmCommand, row));
            if (vm.CanOpenWebInterface)
            {
                items.Add(new(OpenWebInterface, vm.OpenWebInterfaceCommand, row));
            }
        }

        if (row.CanReturn)
        {
            items.Add(new(CopyPassword, vm.CopyPasswordCommand, row));
            items.Add(IssuedCertificateAction.Separator);
            items.Add(new(MyLoansViewModel.ReturnText, vm.ReturnCommand, row, IsDanger: true));
        }

        return items;
    }

    private void OnRowActions(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MyLoanRow row } button && DataContext is MyLoansViewModel vm && MenuOf(vm, row) is { Count: > 0 } items)
        {
            RowActions.Show(button, items);
        }
    }
}
