# Changelog

Notable changes to OADM, newest first. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions:
[Semantic Versioning](https://semver.org/). New changes go under **Unreleased**; a release renames that section to its
version and date, and the release workflow copies it into the GitHub release (the client's new version notice shows it).
Each entry is one short line in plain words (what the user gets, not how); no nested lists, no bold, no code.

## [Unreleased]

## [5.7.0] - 2026-12-29

### Added

- Devices: filter the list by status, model, device type, AXIS OS version, SoC, architecture, tag or site.
- Devices: Change device login in the context menu stores another login for devices that accept it.
- Devices: Copy address and Copy MAC address in the context menu.
- Set password works with any saved credential, not only root: in Provisioning, on Add devices and in the context menu.
- Provisioning: the Users step can take users from the saved credentials.
- Credentials and the Provisioning steps show when a password is too weak for AXIS OS 13.
- Web View: save a custom path; saved paths are in the page list for everyone.
- Action Rule Editor: Generate PDF report of the rules, recipients and schedules of the chosen devices.
- Scheduled tasks: Save snapshots stores a picture of every camera in a folder on the server.

### Changed

- Event rules and PKI are at the top of the navigation, apart from the plugins that can be turned off.
- Text overlays is always on and no longer listed on the Plugins page.

### Fixed

- Devices: columns can always be resized, also in a small window.
- Action Rule Editor: Edit shows the event, schedule and recipient the rules have now.
- Upgrade AXIS OS with a factory default sees the device as soon as it is back, shows how long it waits and says what to do next.
- Trust new certificate works for a device in factory default.
- Devices: the selection no longer moves to another device when a selected one is hidden or removed.

## [5.6.0] - 2026-12-21

### Added

- Devices and Compliance: Group by is a menu now and also groups by site or by model.
- Tasks: select several with Shift, Ctrl or Ctrl+A, then cancel or delete them together, also with the Del key.
- Upgrade AXIS OS: Choose files takes several files, or a folder: each device gets the newest file of its AXIS OS version line, else the newest one.
- Devices: right-click a column header to hide the column.
- Devices: the Del key removes the selected devices, after the same question as Remove.

### Changed

- Upgrade AXIS OS runs on up to 32 devices at a time instead of 4; Parallel tasks per plugin sets how many upgrade and upload, also at a site once its site node is updated.
- Parallel tasks per plugin is 32 by default instead of 16, for servers that still use the default.
- Finding and adding devices checks, logs in to and adds up to 64 devices at a time.
- New installations start with the plugins DHCP server, NTP server and Text overlays off; existing servers keep them as they are.

### Fixed

- Devices no longer turn Unreachable in groups after a short network hiccup, and slow ones come back without Refresh.
- Add devices: a device whose site was busy is checked again and no longer stays at Checking.
- OADM Site Node: the line at the top moves while the node connects to a server address, and an old error goes when you save a new address.

## [5.5.2] - 2026-12-13

### Added

- Development Center: a Developer Mode switch in the Loan dialog, on by default, to loan an AXIS OS 13 camera without it.

### Changed

- Virtual Loan: the AXIS OS, Platform and Type filters are always shown.

### Fixed

- Development Center: an AXIS OS 13 loan camera no longer shows Developer Mode as Not available right after it is added.
- Development Center: Return in My loans removes the loan from the list at once.
- Development Center: Turn on Developer Mode tries Axis's other service when the connection to one fails.
- Virtual Loan: AXIS OS versions are sorted by number, newest first.

## [5.5.1] - 2026-12-12

### Changed

- Every kind of AXIS device has its own icon: dome, PTZ, thermal, radar, horn speaker, door controller, recorder, siren and more.

### Fixed

- Development Center: a radar, a door controller or an I/O module on loan shows its own icon instead of a camera or an intercom.

## [5.5.0] - 2026-12-12

### Added

- License Plate Center: one plate list with tags for every camera with License Plate Verifier, with a live log and events for the rules.
- Development Center: loan cameras from the AXIS Virtual Loan Tool and turn on Developer Mode on AXIS OS 13.

### Changed

- The Applications page is now the Applications tab of Development Center.
- Plugins page: plugins are tiles you click to turn on or off, with a search and filters for on, off and optional plugins.
- Snapshot report and Text overlays are under Maintenance.
- OADM PRO is gone: every plugin, the EST server and the 802.1X server included, is free for everyone.
- The EST server and the 802.1X server are open source under the Apache-2.0 license like the rest of OADM.
- OADM is made with the support of Blickholm GmbH, which offers Enterprise Support.

### Removed

- The OADM PRO license, its 30-day trial and the Activate license page.
- The Support Forum: questions and bugs go to GitHub issues.

### Fixed

- A ZIP with ACAP apps whose content does not match its checksum is refused as damaged, also on newer .NET versions.

## [5.4.3] - 2026-11-25

### Added

- Autofocus in the Maintenance menu focuses every lens of the selected cameras.
- Live view: save the current PTZ position to the chosen preset.
- Add devices: with more than 4 credentials, choose which 4 OADM tries, so cameras do not block it.

### Changed

- Schedules is now Scheduled tasks, always on, right above Sites in the navigation.
- Provisioning: the autofocus now focuses every lens of a camera with several sensors.
- Tasks: the Start time column comes first.

### Fixed

- Live view: a camera with PTZ and remote focus shows both bars, no longer on top of each other.
- Live view: a multisensor camera paired with a PTZ camera no longer shows PTZ controls for its own pictures.
- Add devices: a camera that blocks logins after failed tries now says so instead of "not an Axis device", and gets no more tries.

## [5.4.0] - 2026-11-24

### Added

- Schedules: upgrade AXIS OS, apply a configuration, restart and more on chosen devices at a set time, optionally rolled out in stages.
- Plugin SDK 0.16.0: work a user set up runs later with that user's current rights, and the shared pane header, progress cell and wizard overview.

### Fixed

- Certificates: cameras that do not list their key types get an RSA certificate instead of an error.

## [5.3.1] - 2026-11-21

### Changed

- Text overlays: cameras with several sensors get the overlays on every sensor.

## [5.3.0] - 2026-11-21

### Added

- Text overlays: the new Overlays menu adds, replaces or removes text overlays such as date, time and camera name on many cameras, or copies them from one camera.
- Provisioning: turn it on in the Devices toolbar and every factory-new camera OADM finds gets its password, AXIS OS, settings and address by a profile you build as a flow.
- Logs: a date range on every tab, an audit search that finds every entry, and Export to a CSV or PDF file of up to 5,000 entries.
- DHCP server: set the lease time, from 1 hour to 30 days.
- Set password of factory-default devices: administrators can pick a saved password of root from the credential list, with an eye to show it.
- Audit log: every task run shows how it ended, with the devices that failed.
- Linux: RPM packages for Fedora and RHEL, also of the site node; self update installs them.
- Windows: the installers put OADM and the site node app on the desktop.
- Plugin SDK 0.15.0: the first set up of factory-new cameras, the DHCP server's leases, a plugin's own files for its tasks, the node canvas, commands on a task in the tasks pane, tasks that sit last in their menu, and a date range, date and time input and Export button.

### Changed

- Import configuration: a configuration file also works on other models; each camera takes the settings it has.
- Import configuration: cameras with AXIS OS older than 12.5 take the parameters of a configuration file.
- Devices: the toolbar shows Add, Export and Provisioning first, then Remove and Refresh for the selection.
- Tasks: names hold up to 120 characters, so file names and texts are no longer cut.
- Settings: one column of settings with a search and one Save, in the look of the Windows settings.
- Linux: the app menu and the dock show the OADM icon sharp in every size.

### Fixed

- Windows: removing the server or the site node no longer fails now and then with error 1409.
- VPN Fleet: a camera no longer stops with "ended without a result" when the WireGuard server finishes at that moment.

## [5.2.0] - 2026-11-18

### Added

- MCP: a desktop extension for Claude Desktop, with a guided setup of its access key.
- Plugin SDK 0.14.0: a check right before a device write that the user still has the access, and whether the connection uses a certificate pin.
- VPN Fleet, a community plugin by Mo3he: see, set up, install and upgrade the VPN apps of your cameras.
- Assistant: ask what a CVE is and it answers from OADM's CVE list, also for agents.

### Changed

- Assistant: Look up online reads all of axis.com, also product pages, datasheets and security advisories.
- Assistant: the answer shows above its table or plan.
- Add devices: the title names the way you add, the counts show in colour and the Address column fits the addresses.
- New version: the download button opens oadm.app.
- Vulnerabilities: the built-in CVE list has 6 more Axis CVEs.

### Fixed

- Assistant: Look up online can be clicked, and Anthropic no longer answers with an error after the offer, during the lookup or after many steps.
- Assistant: a page Look up online cannot read no longer says the server may have no internet.
- Install applications: a package without a manifest is refused on AXIS OS 13 and later before anything is sent.
- Date and time: a device on AXIS OS 13 without a time zone setting OADM can change is refused before anything is written.
- VAPIX Commander: storage cleanup, file system and image rotation no longer fail on devices without them.

## [5.1.0] - 2026-11-16

### Added

- MCP server: AI agents such as Claude Code work in OADM with an access key of their own, set up on the new page MCP & Assistant.
- Assistant: chat with an AI model about your devices in OADM; it prepares changes and you press Run.
- Agents and the Assistant can do what you can in OADM, with your rights, and the AI never sees a password.
- Applications: install several builds of one application at once, also from a vendor's ZIP with its mapping file; each camera gets the one that fits, or none.
- Tasks: a run with settings the task does not accept starts no task and says why.
- Audit log: adding devices is recorded, also by an agent.
- Plugin SDK 0.13.0: tools, task inputs, secrets and files for AI agents, and the certificates of the servers OADM runs.

### Fixed

- Applications (ACAP): a package built with ACAP Native SDK 1.15.4 installs again on AXIS OS 11.11 to 12.3; it was refused as needing 12.4.

## [5.0.0] - 2026-11-13

### Added

- Event rules: Recipients, shared targets for Send email, Send HTTP request and Send TCP message; change one and all its rules follow.
- Event rules: MQTT, Modbus and OPC UA recipients, with actions that publish a message or write a value.
- Text recognition reads an area row by row at any turn, so an article and its price stay together.
- Vision Center, an optional plugin: run your own detection models on the cameras and count objects in areas or over lines for the event rules.
- Plugin SDK 0.12.0: recipient sessions, GuardedRun, ByteSize, PluginJson and one call that reads and watches a page's events.

### Changed

- Event rules: rules from older versions show Choose a recipient until you pick one.
- Event rules: an action that cannot start within a minute is skipped and the event log says so.
- Event rules: Send HTTP request no longer follows a redirect.
- Event rules: a VAPIX command that counts as dangerous sends nothing until Allow dangerous commands is ticked.
- Text recognition: the word order changes on turned or tabular text, and Text read holds a line break between rows.
- VAPIX Commander: the server decides whether a request is dangerous; a restart, reset, upgrade or user change always asks, also in rollouts.
- Import configuration: settings areas OADM does not know and users in a file are not imported.
- Install certificates: a private key goes to a device over HTTP only after Send the keys anyway was ticked.
- Login: after 50 failed logins from one address in 5 minutes, that address waits until the 5 minutes end.
- Web View: a link to a website opens in the system browser.
- The client starts faster after an update, and tasks start faster on thousands of devices.

### Fixed

- Applications (ACAP): a package built with ACAP Native SDK 1.15.4 installs again on AXIS OS 11.11 to 12.3; it was refused as needing 12.4.
- A pasted password that starts with a line break no longer leaves the password field empty.
- Text recognition: the package for Intel Macs has its recognition library, it was missing since 4.10.0.
- After a logout the next user no longer sees the last user's devices, tasks or page values.
- Operators and custom roles can again use the Edge storage tools, Action Rule Editor runs and VAPIX Commander rollouts.
- Add devices: a found device no longer stays on "logging in" after its login worked.
- A task started from a dialog also finishes when more than 10,000 tasks are in the list.
- Live video no longer uses more and more memory while the window is busy.
- Event rules: a target that does not answer, such as a mail server that is down, no longer delays other rules.
- Event rules and the event log stay fast during a flood of events and when thousands of devices change.
- Upgrade AXIS OS: a missed status check is no longer reported as a rollback, and the same version is Done only after a real restart.
- Network settings and Assign IP address follow a device that changed its address before it answered.
- Users: a user name that contains "error" no longer fails the task.
- Date and time: Set manually no longer sets the last devices of a large run behind.
- Install certificates: a certificate that is not valid yet is refused before anything changes.
- Dashboards and Live View no longer show a load error after you leave the page.
- Plugins page: Restart server waits while an update or another plugin's install runs.
- Security: fixes for site nodes, Web View on macOS, plugin folders, the client settings file and very long login names.

## [4.11.0] - 2026-11-05

### Added

- Event rules: the action Log entry writes a message to the server log, good for testing a rule.
- Optional plugins keep running after an OADM update; the Plugins page says Up to date or Update available, and Administrators get a dialog when one needs an update.
- Optional plugins: after installing an update, Restart server starts the new version from the Plugins page.
- Text recognition: a lightning icon on On action readers reads now and fires the event, to test a rule.
- Text recognition: the event No text read tells a rule when text left an area or Read text found nothing.

### Changed

- Text recognition: new readers start at 4 frames per second, so a text change shows after about a second.
- Text recognition: Text read fires only when text was read, so an empty read no longer runs a rule or holds back the next read. Move a rule that alerts on a failed read to No text read.

### Fixed

- Event rules: Send email works in installed versions; its mail library was missing, so tests failed and rules with it could not be saved.
- Event rules: a failed Send test always says why, and the reason is in the server log and the audit log.
- Text recognition: the Linux ZIP holds the picture library it needs.
- Tooltips on status icons open on the whole icon, and the tooltip of the Clock column anywhere in its cell.
- Applications: a package that states its AXIS OS range now installs on every version in that range, also older ones such as 11.11.

## [4.10.1] - 2026-11-04

### Added

- Text recognition: the format @@@? ###### # reads containers and chassis in one area and checks their check digit.
- Text recognition: the events Reader problem and Any reader problem tell a rule when a text reader stops reading.
- Event rules: the event Optional plugin not loaded tells a rule when an optional plugin must be installed again after an update.

### Changed

- Text recognition: Use read text as format gives @@@? ###### # for a container or chassis number, so its check digit is checked, and asks you to check the format.
- Text recognition: a format such as @@@Z ###### # now refuses numbers with a wrong check digit. Use @@@@ for codes that are no container numbers.

### Fixed

- Text recognition: the container check digit also works for chassis numbers (Z), container equipment (J) and a lower-case u in the format.

### Thanks

- Thanks to Matthew Visher for the check digit fix and the reports that led to the new reader events.

## [4.10.0] - 2026-11-04

### Added

- Text recognition (OCR): a new optional plugin reads container numbers, meters, signs and labels.
- Dashboards: Table widget that lists each event's text with its time, the last 1,000 rows, with a search.
- Dashboards: a Text recognition widget shows one area of its reader and uses the reader's camera by itself. Widgets on a reader with several areas ask for the area once.
- Applications: install from a vendor's ZIP file, alone or together with .eap files.
- Dashboards: Button widget that can trigger event rules.
- Update every client: older clients cannot open Dashboards once a dashboard has a Button or Table widget.
- Plugin SDK 0.10.0.
- Administrators update the server and their client from inside OADM with Install now.
- The Sites page says which site nodes are older than the server, with a link to the download page.
- Servers and clients before this version are updated by hand once; from then on Install now does it.
- Navigation rail: the new group Vision holds Text recognition.

### Changed

- Optional plugins: download the ZIP from the link on the Plugins page and install it through the client, online or offline; after an OADM update, install it again.
- Firmware is now called AXIS OS, as Axis names it: Upgrade AXIS OS, the AXIS OS column.
- The device list export names its Firmware column AXIS OS now; scripts that read the export need the new header.
- Event rules: events are chosen from a tree with search (Devices, Certificates, Sites), so an event is quick to find.
- Event rules: the info of Dead time and Max per minute shows a small pulse diagram of what they do, following the number you type.
- Plugins page: a plugin that is being turned on or off shows a ring and takes no second click.

## [4.9.0] - 2026-11-02

### Added

- Online Upgrade firmware =): Choose a version from axis.com per device (Recommended, Latest LTS, Latest active); the server downloads it with your MyAxis sign-in.
- Event rules: check the values of an event, such as a temperature above 40.
- Devices list: Vulnerabilities in the context menu lists the CVEs of the selected devices with the full description and a link to the Axis advisory.
- Plugin SDK 0.9.0.

### Fixed

- Vulnerabilities: a CVE of one chip, such as ARTPEC-8, no longer shows on devices with another chip.
- Vulnerabilities: on an LTS track, a CVE whose fix for that track is only in the advisory shows as possible and is not counted.

## [4.8.0] - 2026-11-01

### Added

- Devices list: Vulnerabilities column shows the Axis CVEs a device may be affected by and the firmware that fixes them; search a CVE ID to see the devices.
- Settings: Vulnerabilities, update the list online by the server or by the clients (off by default).
- Devices with Certificate changed: Trust new certificate in the context menu shows the new certificate and keeps the device with its tags and history.
- Security radars get the live preview and can be added to Live view and Dashboards.
- Plugin SDK 0.8.0.

### Changed

- Devices list: SoC, HTTPS and IEEE 802.1X columns are hidden by default; turn them on with the columns button.
- Devices list and Applications: the SoC is shown short, A8 for ARTPEC-8 and CV25 for Ambarella CV25.
- One OADM server now manages up to 100,000 devices (was 30,000).
- Device status and details: OADM checks every device, then waits 60 seconds, and reads all details, then waits 10 minutes; the two polling settings are gone, large installations need no tuning.
- Live video no longer shows a warning when the processor decodes it instead of the graphics card; Settings still says why.
- Devices list: the Clock column shows only a warning icon when the clock is off; hover it to see how far.
- Devices list: MAC address, SoC and Architecture are shown dimmed.

### Fixed

- Devices with older firmware (for example AXIS OS 6.x or the AXIS A1001) are found and can be added and polled.
- Add devices: an address that answers but not as an Axis device no longer says the device did not answer.
- Add devices: model, firmware and device type show right after adding, so live view is no longer offered for a door controller or other device without video.
- Windows moved to a larger monitor now maximize to fill it.
- Devices list: sorting with many devices selected no longer holds the window for seconds, and turning on Group by tag keeps the selected devices.
- Every other list with many rows selected (Compliance, waiting devices, Applications, SD cards, action rules, certificates) sorts at once.
- Group by tag stays quick with many devices: turning it on, select all, sorting and collapsing a group.
- Group by tag: the group headers no longer show a colored dot, and the devices line up with the column headings.

## [4.8.0-rc.1] - 2026-11-01

### Added

- Devices with Certificate changed: Trust new certificate in the context menu shows the new certificate and keeps the device with its tags and history.
- Security radars get the live preview and can be added to Live view and Dashboards.
- Plugin SDK 0.8.0.

### Changed

- One OADM server now manages up to 100,000 devices (was 30,000).
- Device status and details: OADM checks every device, then waits 60 seconds, and reads all details, then waits 10 minutes; the two polling settings are gone, large installations need no tuning.
- Live video no longer shows a warning when the processor decodes it instead of the graphics card; Settings still says why.
- Devices list: the Clock column shows only a warning icon when the clock is off; hover it to see how far.
- Devices list: MAC address, SoC and Architecture are shown dimmed.

### Fixed

- Devices with older firmware (for example AXIS OS 6.x or the AXIS A1001) are found and can be added and polled.
- Add devices: an address that answers but not as an Axis device no longer says the device did not answer.
- Add devices: model, firmware and device type show right after adding, so live view is no longer offered for a door controller or other device without video.
- Windows moved to a larger monitor now maximize to fill it.
- Devices list: sorting with many devices selected no longer holds the window for seconds, and turning on Group by tag keeps the selected devices.
- Every other list with many rows selected (Compliance, waiting devices, Applications, SD cards, action rules, certificates) sorts at once.
- Group by tag stays quick with many devices: turning it on, select all, sorting and collapsing a group.
- Group by tag: the group headers no longer show a colored dot, and the devices line up with the column headings.

## [4.7.1] - 2026-10-30

### Changed

- Applications page: Open app page shows greyed out while Web View is off, with how to turn it on.
- Docs: the sidebar lists sorted A to Z.
- Upgrade firmware: an upgrade from an LTS version to the next major is no longer marked Not recommended; Details asks to be on the latest LTS first.
- Upgrade firmware: upgrades to AXIS OS 13 show a link to the Axis guide of its breaking changes.
- Upgrade firmware: devices with an unsigned application, or one that does not support AXIS OS 13, are skipped and the application is named.

## [4.7.0] - 2026-10-29

### Added

- Clock column and the event Any device: clock off: devices whose clock drifts or loses NTP.
- Compliance check Clock: the device clock matches the server's and NTP is synced.
- Plugin SDK 0.7.0.
- Applications plugin: a page to install, license, start, stop and remove the applications of many devices, with their log and settings.

### Changed

- Snapshot report is off by default; an administrator turns it on on the Plugins page.
- The DHCP column is hidden by default; turn it on with the columns button.
- Installing an application on AXIS OS 13 warns that the device accepts only signed applications.

## [4.6.0] - 2026-10-28

### Added

- Load test: puts the chosen cameras under load and shows whether the network and the cameras carry it.
- Help: the user docs open from the title bar, also without internet.
- Plugin SDK 0.6.0.

### Changed

- On a new server the 802.1X trusted CA policy of the first CA carries the CA's real name.
- The NTP, DHCP, 802.1X and EST servers say the same thing when another program uses their port.
- A refused firmware downgrade names the checkbox to turn on.

## [4.5.2] - 2026-10-27

### Added

- A notice at client start when a new OADM version is available, with its release notes.
- Upgrade firmware takes one file per model at once.
- Plugin SDK 0.5.0.

### Changed

- New login window, with clearer messages when the server cannot be reached.
- Upgrade firmware skips devices that are up to date or have no file for their model.

### Fixed

- AXIS OS 12.11 cameras log in at the switch after Enable IEEE 802.1X.
- Upgrade firmware commits the new firmware on AXIS OS 12.11.

## [4.5.0] - 2026-10-26

### Added

- PKI page: certificates, policies, 802.1X server and EST server in one place.
- Create root and intermediate CAs.
- Certificates, HTTPS and IEEE 802.1X from AXIS OS 6.53.
- 802.1X server (OADM PRO): only the cameras OADM manages get onto the network.
- 30-day OADM PRO trial in Settings > License.
- Device groups: limit a user to some devices.
- Architecture column in the device list.
- Web View: Apps, Recordings and Security pages.
- Plugin SDK 0.4.0.

### Changed

- The EST and 802.1X servers are tabs of the PKI page.
- Delete replaces Revoke for certificates.
- The Users page is now Permissions.
- Flat toolbar buttons everywhere.

### Fixed

- The built-in Enrollment and Expiry warning policies can change their devices.
- The OADM PRO trial shows its policies at once.
- Settings opens a card with a wrong value.
- Metadata Monitor shows Stopped for a stream that is gone.

## [4.5.0-rc.1] - 2026-10-25

### Added

- PKI page with the tabs Certificates, Policies, 802.1X server and EST server.
- Certificates tab: every CA and certificate OADM uses; create, import, export, delete.
- Policies tab: every certificate rule in one table; 4.1 settings become policies.
- Several CAs can issue certificates; each policy names its CA.
- Enable HTTPS and Enable IEEE 802.1X pick a policy and check the camera's clock first.
- Certificates, HTTPS and IEEE 802.1X from AXIS OS 6.53 (was 11.11).
- 802.1X server (OADM PRO): only the cameras OADM manages get onto the network.
- Start a 30-day OADM PRO trial in Settings > License, no account needed.
- Device groups: limit a user to some devices; existing users keep all devices.
- Architecture column in the device list (off by default).
- Web View: Apps, Recordings and Security pages.
- Plugin SDK 0.4.0.

### Changed

- The EST and 802.1X servers are tabs of the PKI page; a server that was on stays on.
- The 802.1X and EST servers share one certificate from the Certificates list.
- A new IEEE 802.1X policy uses the camera's IP address as identity.
- HTTPS tasks wait for the camera's web server to restart.
- The Users page is now Permissions; This computer in Settings is now Client.
- Buttons look the same everywhere: flat in toolbars, one filled button per dialog.

### Fixed

- Settings opens a card with a wrong value; polling up to 86,400 s is accepted.
- Metadata Monitor shows Stopped for a stream that is gone.

## [4.1.0] - 2026-10-23

### Added

- OADM PRO: License card in Settings to import, remove or try a license.
- OADM PRO plugins carry a chip and stay off without an active license.
- EST server (OADM PRO): cameras from AXIS OS 12.10 get and renew their certificates.
- EST server at sites: cameras get their certificates through their site node.
- EST server page: choose the network card, list enrollments and certificates not renewed.
- Certificate enrollment in the Security menu: set up or remove enrollment profiles.
- Events Certificate enrolled, Enrollment refused and Certificate not renewed.
- Create support report in Settings: logs and a server summary in one ZIP.
- Plugin SDK 0.3.0.

### Changed

- A camera's renewed certificate from the OADM CA no longer shows Certificate changed.
- A renewed certificate is trusted only when it names this camera alone.
- The server ID shows only in Settings > License.
- Turning off Allow Basic login over HTTP ends such streams and live videos at once.
- Updated libraries for email and certificates.

### Fixed

- The OADM Site Node retries the server every 10 s (was 60 s) and logs a failure once.
- Configure devices refuses a host name of spaces only or with a tab.

## [4.0.2] - 2026-10-22

### Added

- Settings: Allow Basic login over HTTP, for devices without HTTPS (off by default).

### Fixed

- Devices that accept only Basic login say so, instead of "wrong user name or password".
- Configure devices accepts several host names separated by spaces, such as NTP servers.

## [4.0.0] - 2026-10-22

### Added

- Sites: manage devices in networks the server cannot reach, through an OADM Site Node.
- OADM Site Node for Windows and Linux; it only connects out, no port to open at the site.
- Sites page: accept site nodes, bind them with a pairing code, rename, replace, remove.
- Discovery, network range, imports and the waiting list find devices at every site.
- Site column in the device list; devices that move between sites follow.
- Devices of an offline site show Site offline and are left alone until it is back.
- Events Site offline and Any site offline for the event rules.
- Site node app shows the link state, the pairing code and the networks it reaches.
- NTP server serves the devices at all sites or at the sites you choose.
- Roles: a start page per role, the page its users see first.

### Changed

- Plugin SDK 0.2.0.
- The Plugins page shows which plugins work at sites.
- The Windows firewall opens the site node port only while Accept site nodes is on.
- Applications (ACAP): wider window, installed applications left, install card right.

### Fixed

- Applications (ACAP): installing failed with "storage is full" on AXIS OS 12 devices.

## [3.6.2] - 2026-10-21

### Added

- VAPIX Commander: Siren and light commands for AXIS strobes and sirens.
- VAPIX Commander: commands can send a file of up to 1 MB.

### Fixed

- The main window returns to full screen after it was minimized.

## [3.6.0] - 2026-10-19

### Added

- Compliance page: which devices need attention at first glance (off by default).
- Compliance checks: certificate, firmware, application running, configuration, SD card.
- A failing compliance check is an event, so it can send an email.
- Compliance column in the device list, and one column per check on request.
- Roles: See compliance and Change compliance checks.
- Plugin SDK: plugins can add their own compliance checks.

### Changed

- Count cards have the same background as every other card.
- Add devices: devices OADM logged in to are checked, so Add works right away.
- Add devices: an import offers to add the devices that do not answer yet later.

## [3.5.1] - 2026-10-18

### Changed

- Select and number fields show the accent border while they have the focus.

### Fixed

- Dialogs open on the monitor of the window they belong to.
- The mouse wheel over a select or number field scrolls the page instead of changing it.

## [3.5.0] - 2026-10-17

### Added

- Event rule action Send TCP message, for building, alarm and video systems.
- Licenses for commercial plugins: enter or remove license keys on the Plugins page.
- Plugin SDK on NuGet: write plugins with the .NET SDK alone, with templates.
- Portable server and client ZIP files that run without installing.
- Server log on the Logs page, with level filter and search.
- Failed event rule actions are written to the server log with their reason.

### Changed

- Plugins built against older SDK versions keep loading.
- A plugin can be rebuilt while the client runs.
- Settings: Full refresh interval is now Read device details every (min).
- Action Rule Editor: the grouping by event is called Event.

### Fixed

- Add devices: a Retry at the end of a search no longer loses other login results.

## [3.4.0] - 2026-10-17

### Added

- Imported devices that are off are added once they come online.
- Waiting devices: see the last try, try now, export or remove them.
- Settings: Try waiting devices every (min), 15 by default.
- Gauge widget on dashboards: a number on an arc with colored thresholds.

### Changed

- Import from file and Import from ADM take up to 30,000 devices per file.
- Imports are faster: 30,000 devices take about 12 to 15 minutes on a LAN.
- Tags can have up to 64 characters; longer imported tags are shortened.
- Dashboards: a new threshold takes a color not used yet.
- Settings: IP range scan timeout is now Scan timeout and also applies to imports.

## [3.3.1] - 2026-10-16

### Fixed

- Windows and dialogs fit on small and scaled screens, such as Full HD at 125 %.
- Toolbar buttons that do not fit go into a More menu.
- The main window can be made as small as 1200 x 640.

## [3.3.0] - 2026-10-16

### Added

- Dashboards (off by default): live event values and live video on saved dashboards.
- Dashboard widgets: On / Off, Text and Number with thresholds; up to 16 cameras.
- Any device events: unreachable, credentials required and certificate warnings.

### Changed

- Event rules: a device trigger's values are listed as placeholders.
- Live View: in edit mode every camera has a thin frame and a red remove button.

## [3.2.0] - 2026-10-16

### Added

- Up to 30,000 devices per server.
- Pages that read many cameras start from the devices you choose.
- Metadata Monitor and I/O Monitor pick their device with a search.
- Loading and progress shown while the device list, tasks and large actions load.

### Changed

- A device that does not answer is asked once more before it shows Unreachable.
- 30,000 devices are checked every minute.
- The server needs much less memory for large device lists.
- System report: at most 50 devices at once.
- Device triggers watch at most 10,000 devices.
- Hardening scan: one Scan button for the chosen devices.
- View certificates and Delete certificates: at most 5,000 devices at once.

### Fixed

- Tagging, sorting and grouping thousands of devices no longer freezes the window.

## [3.1.0] - 2026-10-15

### Added

- Action Rule Editor (off by default): change camera action rules for many at once.
- Action Rule Editor: edit only the checked parts; everything else stays per camera.
- Action Rule Editor: new rule, copy to devices, turn on, turn off, delete.
- Action Rule Editor: undo every change for 30 days.
- Action Rule Editor: Recipients and Schedules tabs.
- Action Rule Editor works on AXIS OS 10, 11 and 12.

### Changed

- VAPIX Commander: read commands show only the values a camera has.

## [3.0.8] - 2026-10-14

### Added

- Import from ADM also reads the newer AXIS Device Manager export format.

## [3.0.7] - 2026-10-14

### Added

- Server and client packages for Linux ARM64, such as Raspberry Pi 4 and 5.

### Fixed

- The release uses the fixed version of an email and PDF library.

## [3.0.6] - 2026-10-14

### Added

- Upgrade firmware warns when an upgrade is off the upgrade path Axis recommends.
- Import from ADM: add the devices of an AXIS Device Manager export with logins and tags.

## [3.0.5] - 2026-10-14

### Added

- Import from file first shows the columns and an example file.

### Changed

- The changelog page on the website has smaller text.

## [3.0.4] - 2026-10-14

### Added

- Live View: a click on a camera opens it alone in its own tab.
- Live View: the camera under the mouse gets a thin frame.

### Fixed

- The client could crash while showing live video of some sizes.

## [3.0.3] - 2026-10-14

### Changed

- Your user name and Log out moved to the top right of the window.

## [3.0.2] - 2026-10-14

### Added

- Web View opens the camera's Overlays and Privacy masks pages.

### Fixed

- Logins saved to the credential list show up without a client restart.
- Web View no longer fails with "Access is denied" on Windows.

## [3.0.0] - 2026-10-13

### Added

- Edge storage page: the SD cards of the cameras and their tools (off by default).
- Light appearance in Settings, next to Dark.
- Add devices by their DNS name instead of their IP address.
- Configure devices: set chosen settings on many devices at once, like ADM.
- Create configuration file: save settings of one device as an ADM configuration file.
- Applications (ACAP) installs license key files, also many at once or as a ZIP.
- Backup and restore of the whole server, also every day and on another computer.
- The server copies its database before every upgrade.

### Fixed

- Configure devices marks ports, HTTPS and login as dangerous; never IP addresses.
- Applications (ACAP): a device gets the license key that fits its installed version.
- Applications (ACAP) is offered on cameras that do not list it (AXIS OS 11.9).
- Applications (ACAP): clearer errors with what to do.
- A restore cut off by a crash is put back at the next start.
- VAPIX Commander: PTZ, privacy mask and application commands work on current cameras.

### Changed

- The add page decides between host name and IP address; the server setting is gone.
- Settings: server settings in four cards, saved together.
- The client asks for the terms of use on its first start; installers no longer do.
