# Text overlays

Status: **built 2026-11-20**.

Part of the OADM spec (`CLAUDE.md` "Feature specs"): read it before you change this area, update it in the same change.

The text overlays of many cameras, like the Overlay page of a camera's web interface: add the same date, time or camera
name to every selected camera, copy one camera's text overlays to many, or remove them.

Package `plugins/Oadm.Plugins.Overlays` (+ `.Client`), id `oadm.overlays`, free, always on (not on the Plugins
page, `docs/spec/plugins.md` "Plugins on and off"): four task plugins in the context menu group **Overlays** (decision
2026-11-21, one entry per action): **Add overlays** (`oadm.overlays.add`), **Replace overlays** (`oadm.overlays.replace`),
**Remove matching overlays** (`oadm.overlays.remove-matching`) and, last after a separator (`ITaskPlugin.IsDestructive`),
**Remove all overlays** (`oadm.overlays.remove-all`). Details, steps and the recorded API in the plugin's README.

## Rules that never break

1. **Text only.** Only text overlays are listed, added and removed. Image overlays, widgets, the streaming indicator,
   scene annotations and privacy masks are never touched; a Replace leaves image overlays where they are.
2. **Every sensor, its first view area** (decision 2026-11-21, no choice in the dialog). Every overlay goes to the
   first view area of each sensor (`GetVideoSourcesAsync`: per `Sensor` the lowest `Camera`; view area 1 when the
   camera does not list its sources), and only their text overlays are planned and removed. A camera with one sensor
   and 8 view areas gets view area 1 only; the AXIS P4708-PLVE gets view areas 1 and 2, never its Group View
   (`Source=1,0`, read as sensor 0). Other view areas stay as they are. The dialog has no view area field; Read from a
   camera reads view area 1.
3. **Compatibility first.** API discovery id `dynamicoverlay`, major version 1: `CanRun` on the cached list, the task
   on a fresh one before the first request to the API ("The camera does not support text overlays. Nothing was
   changed.").
4. **Everything checked before the first write**: the payload's rules (`OverlayRules`: at most 8 overlays, a text of at
   most 512 characters without tabs or control characters, a size from 1 to 999, a custom place of two numbers from -1
   to 1), then per camera its text length, size range and the free slots of every sensor's view area from
   `getOverlayCapabilities`; one full view area stops the task before any write.
5. **No stored identities.** Overlays are listed right before the writes and found by their content; an identity is
   used only in the same task, right after the list that returned it.
6. **One request per step**, additions before removals while the free slots take them (a refused add leaves the old
   overlays in place), else removals first; a refusal after an earlier write says what was already done.
   Errors in an HTTP 200 answer are failures with a plain message.
7. **Never the deprecated parameters** `reference` and `scrollSpeed`.
8. **The same twice changes nothing**: an overlay the camera already shows exactly like this is not added again.
9. **Scale**: the dialog reads one camera when it opens and one on Read from a camera, never one per selected device;
   it counts the compatible devices in one pass (100,000 devices, `ScaleTests`).
10. **Task names say what is set, with the whole text** ("Set text overlay "Lobby floor 1 %F %X"", line breaks as
    spaces), shortened only past `TaskPluginNames.MaxTaskNameLength` (120).

## What happens on each camera

- **Add overlays**: the list goes next to the camera's overlays.
- **Replace overlays**: every sensor ends up with exactly this list of text overlays; at least one overlay
  ("Add an overlay."). The dialog shows a short warning above the table.
- **Remove matching overlays**: removes the text overlays whose text equals one in the list; only the text counts, the
  dialog shows only the Text column, **Add text** adds a row and its main button is red.
- **Remove all overlays**: removes every text overlay of every sensor; image overlays stay. No form: only a confirmation
  (`ui:MessageWindow`, red Remove): "Remove all text overlays of 243 cameras? Image overlays stay." with the line of
  unsupported cameras below when there are some. Task name "Remove all text overlays".

## Dialog

One dialog for Add, Replace and Remove matching overlays, titled like the menu entry, its main button naming the action
(Add overlays, Replace overlays, Remove overlays). **Read from a camera** sits in the title bar left of the X
(`DialogTitleBar.Actions`, a flat command button) and fills the list from one camera the user may see (the read-only
query `listOverlays`). No device count: only "7 of 250 cameras are not supported." when some selected cameras are not
(nothing when all are). View area 1 is not named in the dialog.

A table of at most 8 text overlays, one line each with the column headers once above (no card per overlay, no heading
that repeats the title bar): Text (one line high, keeps line breaks, a thin 4 px scroll bar from the theme under a long
text; the icon-only button Insert a value adds a modifier at the end of the text: date, time, day of the week, date and
time, camera name, IP address, MAC address, frame rate, bitrate, dynamic text 1 to 16), Position (Top left, Top, Top
right, Bottom left, Bottom, Bottom right; Custom position only for an overlay read from a camera with its own place,
which is kept when copied), Size (optional, the camera's default when empty), Text colour (Black, White, Red; a camera's
own transparent text only on its row), Background, Outline (Black, White, Red, Transparent, Semi-transparent; new
overlays white on black). Every error sits below its field; the list's own error ("Add an overlay.") below the list. The
window is 1180 px wide and takes the height of its content.

## AI agents

Each task is offered on its own: Add, Replace and Remove matching take `{"overlays": [...]}` (`OverlayListPayload`), Remove
all takes no settings (`RemoveAllPayload`); no secrets. `ValidatePayload` holds the dialog's rules at their fields; the
plan skips devices that cannot run it and says what the task removes. The read is `oadm_task_query` with `listOverlays`
on any of the four tasks.

## Facts from the cameras

Recorded on AXIS OS 12.11.147 (P3265-V, M3215-LVE) and 10.12.363 (M3206-LVE), 2026-11-20:

- **The slot limit is per view area.** `numAvailableSlots` is the total of one view area and does not drop after an add.
  On the M3215-LVE (8 view areas) view area 1 took 8 text overlays, the ninth was refused with 300, and view area 2
  still took one. The free slots are counted from the list.
- **Multi-sensor** (AXIS P4708-PLVE, AXIS OS 13.0.114, 2026-11-21): `Image.I0` "Camera 1" `Source=0`, `Image.I1`
  "Camera 2" `Source=1`, `Image.I2` "Group View" `Source=1,0`; `dynamicoverlay` 1.8, 8 slots. `addText` with `camera` 1
  and 2 showed each text on its own sensor; the Group View showed neither.
- In the JSON body a real line break makes a new line; "%0A" is read as the modifier `%A` (seen on a snapshot).
- `remove` takes only the identity; `list` needs a `params` object.
- **Open: whether overlays survive a restart.** The VAPIX documentation says only that "Overlay IDs may change after a
  reboot"; no camera was restarted for this. The plugin never relies on either: it lists before every write.
