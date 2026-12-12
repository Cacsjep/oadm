using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Oadm.Sdk.Client;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement.Client;

/// <summary>The windows and the clipboard of the loan tabs (the view implements it, so the view models stay testable).</summary>
public interface ILoanDialogs
{
    /// <summary>Loan devices; true when at least one loan was made.</summary>
    Task<bool> ShowLoanAsync(LoanDialogViewModel loan);

    /// <summary>Puts a text on the clipboard.</summary>
    Task CopyAsync(string text);
}

/// <summary>One tab of the page: Applications, Virtual Loan or My loans.</summary>
public sealed partial class CenterTabViewModel : ObservableObject
{
    public CenterTabViewModel(string title, Action<CenterTabViewModel> activate)
    {
        Title = title;
        ActivateCommand = new RelayCommand(() => activate(this));
    }

    public string Title { get; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    public IRelayCommand ActivateCommand { get; }
}

/// <summary>
/// Page "Development Center" (docs/spec/development-center.md): the tabs Applications ("View applications"), Virtual Loan and
/// My loans ("Loan devices"), each a view model of its own. A loan tab reads when it is shown.
/// </summary>
public sealed partial class DevelopmentCenterViewModel : ObservableObject, IDisposable
{
    private readonly ICorePluginClientContext _ctx;
    private bool _isActive; // the page is shown: only then a tab reads

    public DevelopmentCenterViewModel(ICorePluginClientContext ctx, TimeProvider? time = null)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        var clock = time ?? TimeProvider.System;
        Applications = new ApplicationsViewModel(ctx, clock);
        VirtualLoan = new VirtualLoanViewModel(ctx, clock);
        MyLoans = new MyLoansViewModel(ctx, clock);
        ApplicationsTab = new CenterTabViewModel(AppManagementInfo.ApplicationsTab, Show);
        VirtualLoanTab = new CenterTabViewModel(LoanInfo.VirtualLoanTab, Show);
        MyLoansTab = new CenterTabViewModel(LoanInfo.MyLoansTab, Show);
        VirtualLoan.Loaned += (_, _) => Show(MyLoansTab);
        MyLoans.LoanDevicesChanged += (_, ids) => _ = Applications.IncludeLoanDevicesAsync(ids);
        MyLoans.ChangedWhileHidden += (_, _) =>
        {
            if (IsApplicationsTab)
            {
                MyLoans.ReadIfChanged();
            }
        };
        ctx.PermissionsChanged += OnPermissionsChanged;
        BuildTabs();
    }

    public ApplicationsViewModel Applications { get; }

    public VirtualLoanViewModel VirtualLoan { get; }

    public MyLoansViewModel MyLoans { get; }

    public CenterTabViewModel ApplicationsTab { get; }

    public CenterTabViewModel VirtualLoanTab { get; }

    public CenterTabViewModel MyLoansTab { get; }

    /// <summary>The tabs the role may see, in order.</summary>
    public ObservableCollection<CenterTabViewModel> Tabs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApplicationsTab), nameof(IsVirtualLoanTab), nameof(IsMyLoansTab))]
    public partial CenterTabViewModel? ActiveTab { get; private set; }

    public bool IsApplicationsTab => ActiveTab == ApplicationsTab;

    public bool IsVirtualLoanTab => ActiveTab == VirtualLoanTab;

    public bool IsMyLoansTab => ActiveTab == MyLoansTab;

    /// <summary>"Loan devices": the two loan tabs.</summary>
    public bool MayLoan => _ctx.Has(PermissionKeys.Of(AppManagementInfo.PluginId, LoanInfo.LoanPermission));

    public bool MayView => _ctx.Has(PermissionKeys.Of(AppManagementInfo.PluginId, AppManagementInfo.ViewPermission));

    /// <summary>The loan tabs' windows and clipboard (the view).</summary>
    public ILoanDialogs? Dialogs
    {
        get => VirtualLoan.Dialogs;
        set
        {
            VirtualLoan.Dialogs = value;
            MyLoans.Dialogs = value;
        }
    }

    /// <summary>Shows a tab; a loan tab reads when it is first shown.</summary>
    public void Show(CenterTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        foreach (var t in Tabs)
        {
            t.IsActive = t == tab;
        }

        ActiveTab = tab;
        if (tab != MyLoansTab || !_isActive)
        {
            MyLoans.Hidden(); // My loans reads only while it is shown
        }

        if (!_isActive)
        {
            return; // the page is not shown (a permission change, the start): nothing is read
        }

        if (tab == VirtualLoanTab)
        {
            VirtualLoan.Shown();
        }
        else if (tab == MyLoansTab)
        {
            MyLoans.Shown();
        }
        else if (tab == ApplicationsTab && MayLoan)
        {
            MyLoans.ReadIfChanged(); // a loan camera that came or went joins or leaves the choice
        }
    }

    /// <summary>The page is shown: the shown tab reads, My loans follows the watch's changes.</summary>
    public void Activate()
    {
        _isActive = true;
        if (MayLoan)
        {
            MyLoans.Activate();
        }

        if (ActiveTab is { } tab)
        {
            Show(tab); // the shown tab reads now (the first time, or what changed while the page was hidden)
        }
    }

    public void Deactivate()
    {
        _isActive = false;
        MyLoans.Hidden();
        MyLoans.Deactivate();
    }

    public void Dispose()
    {
        _ctx.PermissionsChanged -= OnPermissionsChanged;
        Applications.Dispose();
        MyLoans.Dispose();
    }

    private void BuildTabs()
    {
        Tabs.Clear();
        if (MayView || !MayLoan)
        {
            Tabs.Add(ApplicationsTab);
        }

        if (MayLoan)
        {
            Tabs.Add(VirtualLoanTab);
            Tabs.Add(MyLoansTab);
        }

        Show(ActiveTab is { } active && Tabs.Contains(active) ? active : Tabs[0]);
    }

    private void OnPermissionsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(MayLoan));
        OnPropertyChanged(nameof(MayView));
        BuildTabs();
    }
}
