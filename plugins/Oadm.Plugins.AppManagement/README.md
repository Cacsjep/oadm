# Development Center (`oadm.app-management`)

Core plugin with the rail page **Development Center** (group Maintenance, icon `app`) and its tabs:

- **Applications**: the applications (ACAP) of the chosen devices (the cards Devices left and Apps right), the
  Applications plugin's actions for many rows at once, per application its log and settings, the column Developer Mode
  and the command Turn on Developer Mode.
- **Virtual Loan** and **My loans**: cameras of the AXIS Virtual Loan Tool with the user's own MyAxis sign-in.

Free, off by default. Specs: `docs/spec/app-management.md`, `docs/spec/development-center.md`.

## Parts

- `AppManagementPlugin` (server): permission `view` ("View applications", Administrator and Operator); every method
  needs it. Methods (`AppManagementMethods`): `read`, `getState`, `getRows` (pages of 1,000 devices), `run`, `follow`,
  `getLog`, `getSettings`. Events to the caller's session only: `rows` (whole devices, removed ids), `state` (progress).
- `Reading/AppReadService`: per login session (`ICallContext.SessionId`, at most 32 sessions, least recently used
  dropped) the rows of the chosen devices, in memory only. A read is a job of the caller (`IPluginJobs.Start`) through the
  caller's view, 16 devices at once over every session, 15 s per device. A device that is not Ok is not contacted
  ("Not checked: <status>"); one without `application` 1.x in its cached API list neither ("Applications cannot be
  managed on this device"); a failed read keeps the device with the error.
- `Shared/AppManagementModels.cs`: requests, replies, texts, `AppLicenses` (missing, invalid, ends within 5 days).
- Client (`Oadm.Plugins.AppManagement.Client`): `ApplicationsViewModel` (device choice, filters, the device selection, actions),
  `AppIndex` (the rows in one pass), `AppRows` (`AppRow`, `AppDeviceRow`), `AppRows`, `AppLogViewModel` / `AppLogWindow`,
  `AppSettingsViewModel` / `AppSettingsWindow`, `InstallAppsViewModel` / `InstallAppsWindow` (Install applications),
  `InstallLicensesViewModel` / `InstallLicensesWindow` (Install licenses).

## Loans and Developer Mode

- `Loans/LoanService`: the loan methods (`loanProducts`, `loans`, `loanCreate`, `loanReturn`, `loanPassword`; permission
  `loan` "Loan devices", Administrator and Operator) over the caller's `ICallContext.AxisLoans` (SDK 0.17.0; the host
  calls Axis, the plugin never sees the session). Products kept 60 s per user; one request per product, a refusal per
  product; checks in `Shared/LoanModels.cs` (`LoanChecks`, the same in the dialog, the server and the tools).
- `Loans/LoanWatch`: the users with a loan that is not ended (plugin setting `loanWatch`), one Axis read per user every
  60 s while a loan waits, else every 10 min, and at a scheduled start; ends by the clock (`TickAsync` every 10 s on the
  plugin's `TimeProvider`). Lists a page read are queued and applied at the next tick. `LoanService.LoansAsync` serves
  the kept list; Axis only for the first list or Refresh, at most once a minute per user. Active: `AddToOadmAsync` with the tag
  Virtual Loan; AXIS OS 13+ once Ok: the task `oadm.developer-mode` as the user (`IUserCalls`). Ended, returned or gone:
  `AutoAdd.RemoveAsync`, only for devices the watch added (a device already at that address is never removed). An
  expired sign-in stops the reads; the end time still removes. Every change sends the event `loans` to that user only.
- `DeveloperModeTask/DeveloperModeTaskPlugin` (task `oadm.developer-mode`, permission `run`): fresh API check (`oak` 1.x,
  `application` 1.x) and AXIS OS 13, `OakClient` (`oak.cgi getOAK`; error 1100 = no internet), the app from
  `ITaskExecutionContext.AxisDeveloperMode`, `EapReader` + `AcapCompatibility.Check` before `UploadAsync` (nothing is
  uploaded on a refusal), then listed (OADM never starts it), the vendor ID in the log. The key lives only in
  the step that reads and sends it.
- `Tools/LoanTools`: `oadm_loan_products`, `oadm_loans_list`, `oadm_loans_create` and `oadm_loans_return` (preview then run).
- Client: `DevelopmentCenterViewModel` (tabs by permission), `VirtualLoanViewModel` (grid, search, filter chips, Only
  available), `LoanDialogViewModel` / `LoanDialogWindow` (Loan devices), `MyLoansViewModel` (rows, Open in OADM through
  `ShowDevicesAsync`, Copy password, Return).
- Tests: `FakeAxisLoans`, `FakeAxisDeveloperMode` and `FakeDeviceAutoAdd` of `Oadm.Sdk.Testing`; never a real loan.

## Reused code (linked source, never copied)

`plugins/Oadm.Plugins.Acap/ApplicationApiClient.cs` and `Shared/*.cs`: list.cgi and its parser, `EapReader`,
`EapPackageFiles` (a pick with ZIPs as `.eap` paths, the same class as the Applications dialog's) and
`AcapCompatibility.Preview` (the install check per device), `LicenseKeySet` and `LicenseKeyMatcher` (key files, the key
per device and application), `AcapPayload` (the
dialog's payload, parsed by its own `Parse` before a run), `AcapPermissions`, `AppLogReader`, `AppSettings`
(`TryNormalize` checks every settings field on the page). `plugins/Shared/CachedApiCheck.cs`, `ContextCall.cs`
(`CallDevices`), and on the client `SweepRows.cs` (`AddressSortKeys`).

## Device safety

The page never writes to a device. Start, Stop, Remove and Change settings are `oadm.acap` tasks started through
`ICallContext.Tasks` (the caller's device group), one run per application, after the permission check the task service
does (`task:oadm.acap:startStop`, `remove`, `settings`, `install` (+ `downgrade`), `license`), with all devices checked
before the first task. Install and Change settings take one application per run (the settings' values belong to it).
Install and Install licenses are the page's own dialogs: the files are read and every row checked
with the Applications plugin's rules on the client, the packages uploaded (`ICorePluginClientContext.UploadAsync`, SDK
0.7.0), then the server part starts the runs (Install: one run for the devices that fit, the task checks each again
before it uploads; Install licenses: one run per application with the keys of its devices). After the
page's tasks end (`ITaskRunner.IsActive`, every 2 s) the server part asks `ITaskRunner.GetOutcomeAsync` (SDK 0.7.0) how
each ended, keeps the messages of Failed and Done with warnings tasks per device and application
(`DeviceApps.TaskResults`, dropped by the next read the user starts) and reads the devices again; `AppRow.StatusText`
shows "<state>. <message>". The settings window offers **Open app page** for one device when list.cgi names a
`ConfigurationPage` and Web View is on (`ICorePluginClientContext.OpenDevicePage`, SDK 0.7.0); while Web View is off the
link is greyed out with "Turn on Web View on the Plugins page." (the row's ⋯ menu: the same entry greyed out, that text as
its tooltip). Setting values go only to
callers with `task:oadm.acap:settings`, travel only in the task payload and are never logged.

## MCP

The read-only tool `oadm_app_management_applications` (`Tools/AppTools.cs`, docs/spec/mcp.md "Plugins"): the rows the
page read last in the caller's login session (`AppReadService.SnapshotAsync`: no device read, no new session), of the
devices the caller sees now; a summary per application (at most 30), then one row per device and application, paged.
An MCP access key has its own session, so it sees nothing until it reads; the assistant has the user's. Tests:
`ToolTests`.

The page's reads as tools (`Tools/AppPageTools.cs`, `PluginPageTools`, decision 2026-11-15), each with "View applications"
like its page method, one tool each (the page reads without asking): `oadm_app_management_read` (`read`: the host's device
filter, at most 500, or `all_devices`; fills the caller's session), `oadm_app_management_log` (`getLog`: one device and
application, the newest lines, at most 200 of 300 characters within about 24 KB) and `oadm_app_management_settings`
(`getSettings`: the chosen devices, per setting its most common values with device counts, at most 40 settings and 10
values). Values only with the right to change settings (the page's rule), never of a password or a setting whose name
names a key, password, token or secret. Installs and setting changes stay `oadm.acap` tasks. Tests: `PageToolTests`.

## Tests

`tests/Oadm.Plugins.AppManagement.Tests`: server reads, group scope, refusals, the actions' payloads (FakeCoreContext's
task runner), follow and read again, log and settings, the page's view model, a Perf test with 100,000 devices x 10
applications, headless screenshots (OADM_SCREENSHOT_DIR, OADM_TEST_APPEARANCE=Light for the light ones).
