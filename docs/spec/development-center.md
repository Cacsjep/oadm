# Development Center

Status: **built 2026-12-12** (real Axis services and hardware runs open).

Part of the OADM spec (`CLAUDE.md` "Feature specs"): read it before you change this area, update it in the same change.

Application management grows into one place for developers and installers: the applications of many devices (as
today), cameras of the AXIS Virtual Loan Tool, and ACAP Developer Mode for AXIS OS 13. Decisions of 2026-12-12, asked
one by one.

Same package and id `oadm.app-management` (a new id would delete its state, [plugin-removal.md](plugin-removal.md)),
free, **off by default**. The rail page **Applications** is renamed **Development Center** (group Maintenance, icon
`app`) with three tabs: **Applications** (today's page, [app-management.md](app-management.md), plus Developer Mode),
**Virtual Loan** and **My loans**.

## Rules that never break

1. **The user's own MyAxis sign-in.** Loans and Developer Mode use the session of the user who acts, as AXIS OS
   downloads do ([myaxis.md](myaxis.md)); never another user's, never a shared account. Without a sign-in the tabs say
   "Sign in to MyAxis to loan devices." and the tasks fail with the MyAxis texts ("Nothing was changed").
2. **The host makes the calls, the plugin never sees the session** ([myaxis.md](myaxis.md) rules 4 and 5, extended
   2026-12-12): server SDK `AxisLoans` and `AxisDeveloperMode` (default interface members on the call and task
   contexts) with typed methods only; the session goes only to the two Axis services below, over HTTPS, no redirects.
3. **Each user sees and returns only their own loans.** A loan belongs to the MyAxis account that made it.
4. **Loan cameras come and go by themselves.** A loan that becomes ready is added to OADM; it is removed when the loan
   ends, is returned or is no longer in the user's list. Nothing else is ever removed by this plugin.
5. **Developer Mode only through Axis's signed app.** OADM reads the serial number and the OAK from the camera, asks
   Axis for that camera's Developer Mode app and installs it as an `oadm.acap` task with all its checks. Never a
   custom firmware certificate, never any other unlock. AXIS OS 13 and later only.
6. **Secrets.** The loan password is a device credential (encrypted, never logged); the OAK is held in memory for the
   one request and never stored, logged or shown.

## Axis services

Unofficial APIs, as used by Axis's own pages and the MIT tool rs4a (`crates/vlt`); no code copied. Answers are JSON
`{ "success": bool, "data": ... }`; `success: false` is Axis's refusal.

- **Virtual Loan Tool**, `https://www.axis.com/partner_pages/adp_virtual_loan_tool/api/`:
  - `GET user/devices`: the products (id, model, type, image, AXIS OS, the AXIS OS versions to choose
    `available_fw_versions` separated by `;`, platform, architecture, resolution, SD card, release year, status 1
    available / 3 on loan, `booked`). Devices on loan to the user are not in it.
  - `POST user/loans` `{reason, loan_start, loan_end, loanable_id, selected_firmware, time_option: "hours"|"days"}`:
    the new loan with user name and password.
  - `GET user/loans`: the user's loans; status 1 Active, 2 Expired, 3 Cancelled, 4 Scheduled, 5 Upgrading AXIS OS.
  - `POST user/loans/{id}/cancel`: return.
  - Address: `195.60.68.14`; the loan's `internal_ip` port (e.g. `11060`) gives the forwards by its first digit: 1 HTTP,
    4 HTTPS, 3 RTSP, 2 SSH (`41060` = HTTPS).
- **Developer Mode**: two services with the same calls below `developermode/`. TIP partners use the partner portal's
  (`https://acap-sp-ext-api.axis.com/ebizz-acap-web/api/`, page axis.com/partner_pages/compatible_applications,
  tab Developer Mode), everyone else the community one (`https://acap-community.axis.com/ebizz-acap-community-web/api/`,
  page www.axis.com/support/acap-developer-mode); both answer 401 without a session. OADM tries the partner service
  first and, when it refuses the session (401, 403), the community service; when both refuse, the sign-in has expired.
  - `POST validateoak` `{serial, oak}`, `POST device` `{serial, oak}` (the `.eap`, file name in `Content-Disposition`),
    `GET manifestinfo` (the vendor ID unsigned apps must use).
- **On the camera**: `oak.cgi` `getOAK` (API `oak` 1.x, Administrator; the camera needs direct internet access, a proxy
  gives error 1100) and the serial number OADM already has.
- **Open, check on the first real run**: whether both Developer Mode services accept `axis_connect_session_sid`; the
  answer of `manifestinfo`; the installed Developer Mode app's name (for the column); whether a loan can be extended
  (no call known).

## Virtual Loan tab

- A virtualized grid like the Virtual Loan Tool: image, model and type, AXIS OS, platform, architecture, resolution,
  SD card, audio in, year, availability ("Available", "Available in 15 h"). Search and filters: type, AXIS OS,
  platform, architecture, SD card, audio in, year, **Only available**. Read when the tab opens and on **Refresh**,
  kept in server memory per user for 60 s.
- **Loan** (command button, the selected products, also several) opens the dialog **Loan devices**: AXIS OS (the
  product's versions, newest first; several products: per product), duration (2 hours, 24 hours, or a number of hours
  or days), start (now or a time: a scheduled loan), reason (ACAP test, AXIS OS test, Integration test, Feature test
  device, Other with a text). One request per product; a refusal stays in that product's row.

## My loans tab

- One row per loan: image, model, AXIS OS, status (Scheduled, Upgrading AXIS OS, Ready, Ended), start, end and the time
  left, address (`195.60.68.14:41060`), user name, Developer Mode (On, Turning on, Failed with the reason, Not
  available below AXIS OS 13). Row actions: **Open in OADM** (selects it in the device grid), **Copy password**
  (read on demand for the loan's own user, audited), **Return** (confirmation "Return AXIS M3138-LVE? It is removed
  from OADM.").
- Read when the tab opens, on Refresh, and by the server's watch below.

## Loan cameras in OADM

- **Watch**: for each user with a loan that is not ended, the server reads `user/loans` every 60 s (one call per user)
  and at each loan's start and end time. An expired sign-in stops the watch for that user (removal by end time still
  happens).
- **Ready** (status Active): the camera is added like Add manually with `https://195.60.68.14:<4xxxx>`, the loan's user
  and password as its credential (not in the saved credentials list), its RTSP port (`Devices.RtspPorts`, 3xxxx) and the
  tag **Virtual Loan**. It is seen by Administrators and by users whose device group includes the tag. Audited as
  "Loan camera added" with the user.
- **Ended** (end time passed, Expired, Cancelled, returned, or gone from the list): the device is removed like Remove
  device, its tasks cancelled first. A device that was added by hand at the same address is never touched.
- **AXIS OS 13 and later**: right after it is added and Ok, Developer Mode is turned on (below) as a task owned by the
  loan's user. No question.

## Developer Mode

- Task plugin `oadm.developer-mode` in this package, context menu group Applications, **Turn on Developer Mode**:
  devices on AXIS OS 13 or later with `oak` 1.x and `application` 1.x; no warning dialog (decision 2026-12-12); needs
  the user's MyAxis sign-in. Steps:
  1. "Read the owner authentication key" (`getOAK`, fresh API check first).
  2. "Get the Developer Mode app from Axis" (`validateoak`, then `device`).
  3. "Install the Developer Mode app" (the `oadm.acap` install with its checks, signed app).
  4. "Check that Developer Mode is on" (the app is listed and running).
  The log ends with "Vendor ID for your apps: <id>" from `manifestinfo`.
- Errors: no internet on the camera ("The camera cannot reach axis.com. Developer Mode needs direct internet access.
  Nothing was changed."), Axis refused the key or the serial number (Axis's message), sign-in expired (the MyAxis text).
- **Applications tab**: column **Developer Mode** (On, Off, "Not available" below AXIS OS 13) and the command
  **Turn on Developer Mode** for the selected devices. Removing the Developer Mode app removes every unsigned app on
  the camera: Remove's confirmation says so for that app.

## Permissions

- `oadm.app-management:view` as today (the page).
- New `oadm.app-management:loan` "Loan devices" (Administrator, Operator by default): both loan tabs, Loan, Return,
  Copy password.
- `task:oadm.developer-mode:run` (Administrator, Operator by default).

## MCP

Tools in the same change (`ICorePlugin.Tools`, [mcp.md](mcp.md)): `oadm_loan_products` (the products, filters, pages),
`oadm_loans_list` (the caller's loans, never a password; the host names tools `oadm_<area>_<name>`), `oadm_loans_create` and `oadm_loans_return` (preview then Run),
Developer Mode through the task tools. So an agent can loan an AXIS OS 13 camera, wait until it is ready with
Developer Mode on, install an app and return the camera.

## Built 2026-12-12: choices of the build

- The picture column shows the device kind's icon (camera, speaker, intercom, encoder), never a picture from axis.com: the
  client loads nothing from Axis.
- Loan limits: at most 20 products at once, 720 hours or 30 days, a start within 90 days.
- Open in OADM: client SDK `ICorePluginClientContext.ShowDevicesAsync` (0.17.0; older hosts open the Devices page only).
- The Developer Mode column of the Applications tab finds the app by its name (`developermode`, `devmode`) until the
  real name is known (open item above).
- My loans follows the server's watch through the plugin event `loans`, sent only to the loan's user.
- The product filters are chips (`FilterButton`, `FilterBar`) with check boxes (`CheckChoicePanel`), as in License Plate
  Center's log.

## Tests

Recorded answers of both Axis services (fixtures without passwords or sessions) for the parsers, the port rule, the
watch with a `FakeTimeProvider` (added at Active, removed at end, a hand-added device untouched, an expired sign-in),
the Developer Mode task with a fake camera and fake Axis (each step, each error, nothing installed on a refusal), the
permissions, the MCP tools' preview and run, headless screenshots of both tabs and the dialog in both appearances.
Hardware: a real loan and a Developer Mode install only when the maintainer asks.
