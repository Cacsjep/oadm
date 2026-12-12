using Avalonia.Controls;

using Microsoft.Extensions.Time.Testing;

using Oadm.Plugins.AppManagement.Client;

namespace Oadm.Plugins.AppManagement.Tests;

/// <summary>
/// Renders the tabs Virtual Loan and My loans and the dialog Loan devices offscreen like the client shell; OADM_SCREENSHOT_DIR
/// writes PNGs (dark, or light with OADM_TEST_APPEARANCE=Light).
/// </summary>
public sealed class LoanScreenshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_loan_tabs_render()
    {
        var suffix = Headless.Appearance;
        await Headless.Session.Dispatch(async () =>
        {
            var ctx = new FakePageContext().WithEmptyServer();
            ctx.Answers[AppManagementMethods.LoanProducts] = _ => AppManagementJson.Serialize(new LoanProductsReply { Products = LoanPageTests.Products() });
            ctx.Answers[AppManagementMethods.Loans] = _ => AppManagementJson.Serialize(new LoansReply { Loans = LoanPageTests.Loans() });
            var vm = new DevelopmentCenterViewModel(ctx, new FakeTimeProvider(Now));
            var view = new DevelopmentCenterView();
            var window = Headless.Host(view, 1900);
            window.Show();
            view.DataContext = vm;

            vm.Show(vm.VirtualLoanTab);
            await vm.VirtualLoan.Loading;
            vm.VirtualLoan.OnlyAvailable = false;
            Headless.Pump();
            var grid = view.FindControl<VirtualLoanView>("VirtualLoanPage")!.FindControl<DataGrid>("ProductsGrid")!;
            grid.SelectedItems.Add(vm.VirtualLoan.Products[1]);
            Headless.Pump();
            Assert.True(vm.VirtualLoan.LoanCommand.CanExecute(null));
            Assert.True(view.FindControl<VirtualLoanView>("VirtualLoanPage")!.IsVisible);
            Headless.Capture(window, $"development-center-virtual-loan-{suffix}.png");

            vm.VirtualLoan.Apply(new LoanProductsReply { Message = "Sign in to MyAxis to loan devices.", NeedsSignIn = true });
            Headless.Pump();
            Headless.Capture(window, $"development-center-virtual-loan-sign-in-{suffix}.png");

            vm.Show(vm.MyLoansTab);
            await vm.MyLoans.Loading;
            Headless.Pump();
            Assert.Equal(3, vm.MyLoans.Loans.Count);
            Assert.True(view.FindControl<MyLoansView>("MyLoansPage")!.IsVisible);
            Headless.Capture(window, $"development-center-my-loans-{suffix}.png");

            vm.Show(vm.ApplicationsTab);
            vm.Applications.ApplyRows(
            [
                Samples.Device("10.0.0.1", Samples.App("developermode", "Developer Mode", "1.0.0", vendor: "Axis Communications")) with { Firmware = "13.1.8" },
                Samples.Device("10.0.0.2") with { Firmware = "13.1.8" },
                Samples.Device("10.0.0.3"),
            ]);
            Headless.Pump();
            Headless.Capture(window, $"development-center-applications-{suffix}.png");
            window.Close();
            vm.Dispose();
            return true; // a value: Dispatch waits for the whole lambda
        }, CancellationToken.None);
    }

    [Fact]
    public async Task The_Loan_dialog_renders_with_a_refusal_and_an_error()
    {
        var suffix = Headless.Appearance;
        await Headless.Session.Dispatch(async () =>
        {
            var ctx = new FakePageContext();
            ctx.Answers[AppManagementMethods.LoanCreate] = _ => AppManagementJson.Serialize(new LoanCreateReply
            {
                Results =
                [
                    new LoanCreateResult { ProductId = 12, LoanId = 2012 },
                    new LoanCreateResult { ProductId = 13, Error = "The device is not available." },
                ],
            });
            var dialog = new LoanDialogViewModel(ctx, LoanPageTests.Products().Take(2).ToList(), new FakeTimeProvider(Now));
            var window = new LoanDialogWindow { DataContext = dialog };
            Oadm.Client.App.ApplyCrispText(window);
            window.Show();
            Headless.Pump();
            Headless.Capture(window, $"loan-dialog-{suffix}.png");

            await dialog.LoanCommand.ExecuteAsync(null);
            dialog.Duration = LoanDialogViewModel.DurationChoices[3];
            dialog.CountText = "45";
            dialog.StartLater = true;
            dialog.Reason = LoanDialogViewModel.ReasonChoices[^1];
            Headless.Pump();
            Assert.NotNull(dialog.ErrorOf(nameof(LoanDialogViewModel.CountText)));
            Headless.Capture(window, $"loan-dialog-errors-{suffix}.png");
            window.Close();
            return true; // a value: Dispatch waits for the whole lambda
        }, CancellationToken.None);
    }
}
