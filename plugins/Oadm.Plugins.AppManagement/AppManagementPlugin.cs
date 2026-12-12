using Oadm.Plugins.AppManagement.Loans;
using Oadm.Plugins.AppManagement.Reading;
using Oadm.Plugins.AppManagement.Tools;
using Oadm.Plugins.Shared;
using Oadm.Sdk.Plugins;

namespace Oadm.Plugins.AppManagement;

/// <summary>
/// Core plugin "Development Center" (docs/spec/development-center.md; id <c>oadm.app-management</c>), rail page Development Center
/// with the tabs Applications, Virtual Loan and My loans, and the task plugin Turn on Developer Mode
/// (<see cref="DeveloperModeTaskPlugin"/>). The Applications tab (docs/spec/app-management.md): the applications (ACAP) of
/// the chosen devices, read only on demand and kept per login session in memory, and the Applications plugin's actions for
/// many rows at once. The page changes nothing itself: Install, Install licenses, Start, Stop and Remove are <c>oadm.acap</c> tasks started through
/// the caller's task runner (Install and Install licenses from the page's own dialogs). Off by default
/// (plugin.json). Page backend methods: <see cref="AppManagementMethods"/>. The loan tabs (<see cref="LoanService"/>) and the loan
/// watch (<see cref="LoanWatch"/>) use the user's own MyAxis sign-in through the host; the session never reaches the plugin.
/// </summary>
public sealed class AppManagementPlugin : ICorePlugin, IAsyncDisposable
{
    private const string NotRunning = "The Application management plugin is not running.";
    private readonly AppManagementOptions _options;
    private AppReadService? _service;
    private LoanService? _loans;
    private ICorePluginContext? _ctx;
    private readonly DeveloperModeTaskPlugin _developerMode;

    public AppManagementPlugin()
        : this(new AppManagementOptions())
    {
    }

    public AppManagementPlugin(AppManagementOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _developerMode = new DeveloperModeTaskPlugin(_options.Time, _options.DeveloperModeVerifyInterval, _options.DeveloperModeVerifyTimeout);
    }

    public string Id => AppManagementInfo.PluginId;

    public string DisplayName => AppManagementInfo.DisplayName;

    public string? IconKey => AppManagementInfo.IconKey;

    public CorePluginGroup Group => CorePluginGroup.Maintenance;

    /// <summary>Turn on Developer Mode (context menu group Applications).</summary>
    public IReadOnlyList<ITaskPlugin> TaskPlugins => [_developerMode];

    /// <summary>The clock of the plugin (tests pass a fake one).</summary>
    internal TimeProvider Time => _options.Time;

    /// <summary>The loan tabs; refuses a call while the plugin is stopped.</summary>
    internal LoanService RunningLoans => _loans ?? throw new InvalidOperationException(NotRunning);

    /// <summary>The loan watch (tests).</summary>
    internal LoanWatch? Watch => _loans?.Watch;

    /// <summary>The running service (tests).</summary>
    internal AppReadService? Service => _service;

    /// <summary>The running service; refuses a call while the plugin is stopped.</summary>
    internal AppReadService RunningService => _service ?? throw new InvalidOperationException(NotRunning);

    /// <summary>The jobs of the users' reads.</summary>
    internal IPluginJobs Jobs => _ctx?.Jobs ?? throw new InvalidOperationException("This OADM server cannot read applications.");

    public async Task StartAsync(ICorePluginContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await StopAsync(ct).ConfigureAwait(false);
        _ctx = ctx;
        _service = new AppReadService(ctx, _options);
        var watch = new LoanWatch(ctx, _options.Time);
        watch.Changed += user => ctx.Events?.Publish(AppManagementMethods.LoansTopic, "{}", PluginEventAudience.User(user));
        await watch.LoadAsync(ct).ConfigureAwait(false);
        _loans = new LoanService(watch, _options.Time);
        if (_options.StartLoanWatch)
        {
            watch.Start();
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (_service is { } service)
        {
            _service = null;
            await service.DisposeAsync().ConfigureAwait(false);
        }

        if (_loans is { } loans)
        {
            _loans = null;
            await loans.Watch.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Nothing changes the server's configuration: every method is for operators, none is audited (the tasks are).</summary>
    public UserRole RequiredRole(string method) => UserRole.Operator;

    public bool IsAudited(string method) => false;

    /// <summary>
    /// Seeing the applications reads every chosen device: a right of its own (Administrator and Operator). "Loan devices": both
    /// loan tabs, Loan, Return and Copy password (Administrator and Operator).
    /// </summary>
    public IReadOnlyList<PermissionDefinition> Permissions { get; } =
    [
        new(AppManagementInfo.ViewPermission, "View applications", "See the applications of the chosen devices. Changes need the rights of Applications (ACAP)."),
        new(LoanInfo.LoanPermission, LoanInfo.LoanPermissionName, "Loan cameras from the AXIS Virtual Loan Tool with your own MyAxis sign-in, see and return your loans."),
    ];

    /// <summary>
    /// The tools (docs/spec/mcp.md "Plugins"): the applications the page read last in the caller's session (it reads no device),
    /// and the page's Read devices, Show log and Settings read with the rights of their page methods.
    /// </summary>
    public IReadOnlyList<PluginTool> Tools { get; } = [.. AppTools.All, .. AppPageTools.Set.Tools, .. LoanTools.Set.Tools];

    /// <summary>
    /// The loan methods (and their tools) need "Loan devices"; every other method needs "view" (a tool too); the actions also need
    /// the Applications plugin's task rights (checked by the run).
    /// </summary>
    public string? RequiredPermission(string method) =>
        AppManagementMethods.IsLoanMethod(LoanTools.Set.RulesMethodOf(method ?? string.Empty)) ? LoanInfo.LoanPermission : AppManagementInfo.ViewPermission;

    /// <summary>A user's call: the chosen devices must be the caller's; the rows belong to the caller's login session.</summary>
    public async Task<string?> InvokeAsync(ICallContext caller, string method, string? payloadJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var service = _service ?? throw new InvalidOperationException(NotRunning);
        if (LoanTools.Set.Handles(method) || AppManagementMethods.IsLoanMethod(method))
        {
            try
            {
                return LoanTools.Set.Handles(method)
                    ? await LoanTools.Set.InvokeAsync(this, caller, method, payloadJson, ct).ConfigureAwait(false)
                    : await InvokeLoanAsync(caller, method, payloadJson, ct).ConfigureAwait(false);
            }
            catch (AxisServiceException ex)
            {
                throw new InvalidOperationException(ex.Message, ex); // Axis's refusal, for the user
            }
        }

        var jobs = Jobs;
        if (AppPageTools.Set.Handles(method))
        {
            return await AppPageTools.Set.InvokeAsync(this, caller, method, payloadJson, ct).ConfigureAwait(false);
        }

        if (method == AppTools.Applications.Method)
        {
            var (rows, state) = await service.SnapshotAsync(caller, ct).ConfigureAwait(false);
            return AppTools.Answer(rows, state, payloadJson);
        }

        switch (method)
        {
            case AppManagementMethods.Read:
                return AppManagementJson.Serialize(await service.ReadAsync(caller, jobs, AppManagementJson.Deserialize<ReadRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.GetState:
                return AppManagementJson.Serialize(service.GetState(caller));
            case AppManagementMethods.GetRows:
                return AppManagementJson.Serialize(await service.GetRowsAsync(caller, AppManagementJson.Deserialize<RowsRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.Run:
                return AppManagementJson.Serialize(await service.RunAsync(caller, jobs, AppManagementJson.Deserialize<RunRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.GetLog:
                return AppManagementJson.Serialize(await service.GetLogAsync(caller, AppManagementJson.Deserialize<LogRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.GetSettings:
                return AppManagementJson.Serialize(await service.GetSettingsAsync(caller, AppManagementJson.Deserialize<SettingsRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.Follow:
                await service.FollowAsync(caller, jobs, AppManagementJson.Deserialize<FollowRequest>(payloadJson), ct).ConfigureAwait(false);
                return "{}";
            default:
                throw new ArgumentException($"Unknown method '{method}'.", nameof(method));
        }
    }

    private async Task<string?> InvokeLoanAsync(ICallContext caller, string method, string? payloadJson, CancellationToken ct)
    {
        var loans = RunningLoans;
        switch (method)
        {
            case AppManagementMethods.LoanProducts:
                return AppManagementJson.Serialize(await loans.ProductsAsync(caller, AppManagementJson.Deserialize<LoanProductsRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.Loans:
                var read = string.IsNullOrWhiteSpace(payloadJson) ? new LoansRequest() : AppManagementJson.Deserialize<LoansRequest>(payloadJson);
                return AppManagementJson.Serialize(await loans.LoansAsync(caller, remember: true, read.Refresh, ct).ConfigureAwait(false));
            case AppManagementMethods.LoanCreate:
                return AppManagementJson.Serialize(await loans.CreateAsync(caller, AppManagementJson.Deserialize<LoanCreateRequest>(payloadJson), ct).ConfigureAwait(false));
            case AppManagementMethods.LoanReturn:
                await loans.ReturnAsync(caller, AppManagementJson.Deserialize<LoanIdRequest>(payloadJson), ct).ConfigureAwait(false);
                return "{}";
            case AppManagementMethods.LoanPassword:
                return AppManagementJson.Serialize(await LoanService.PasswordAsync(caller, AppManagementJson.Deserialize<LoanIdRequest>(payloadJson), ct).ConfigureAwait(false));
            default:
                throw new ArgumentException($"Unknown method '{method}'.", nameof(method));
        }
    }

    /// <summary>In-process calls without a user (the host itself, tests): as a user with all devices.</summary>
    public Task<string?> InvokeAsync(string method, string? payloadJson, CancellationToken ct) =>
        InvokeAsync(new ContextCall(_ctx ?? throw new InvalidOperationException(NotRunning)), method, payloadJson, ct);

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);
}
