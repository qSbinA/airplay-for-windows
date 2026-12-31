# Usage

AirPlay for Windows has two front ends on the same AirPlay engine (`WinPlay.Core`):

- **The app** (`WinPlay.App.exe`): a tray icon and one panel. This is what most people use.
- **The command-line tool** (`winplay.exe`, in `tools/WinPlay.DiscoveryCli`): for discovery,
  pairing, audio and mirroring tests without the panel. It is only in the source code, not in Setup.

Every feature and setting is listed in detail in [FEATURES.md](FEATURES.md). If something does not
work, see [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

---

## The app

### Open the panel
- **Click the AirPlay icon** next to the clock (the two-screens symbol; it may be behind the `^`
  arrow), or press **Ctrl+Alt+A**. The panel opens above the tray.
- Opening AirPlay for Windows from the Start menu while it is already running also opens the panel.
- On the main page, close it with the **X** at the top right or **Esc**. On other pages Esc goes back.
  Clicking anywhere else also closes it, except while it waits for a PIN. Closing the
  panel does not quit the app: it keeps waiting in the tray.

![The panel](images/home-light.png)

### Mirror your screen
1. Open the panel.
2. On the TV's row, click **Mirror Screen**. The row says "Starting mirroring...", then "Mirroring
   your screen". The row's badge and the tray icon turn blue.
3. While the panel is open, a line under the row shows the live picture size, frame rate and
   bitrate, for example "1728×1080 · 60 fps · 11 Mbps".
4. Click **Mirror Screen** again, or **Stop AirPlay**, to stop.

![Mirroring](images/casting-light.png)

**The first time**, a TV that needs pairing shows a 4-digit PIN. The panel shows **Pair with
<name>**. Type the PIN and click **Pair** (or press Enter). You only do this once per TV. The pairing
is saved, encrypted for your Windows user.

The sound goes with the picture unless **Include sound** is off in Settings. With **Laptop volume
controls AirPlay** on (the default), your PC stays silent and its volume keys set the TV volume. A
mirror with sound also shows a volume slider under the TV's row.

If your screen uses Windows HDR, the picture is converted to normal (SDR) colours on your graphics
card before it is sent (tone-mapped), so the TV shows the colours and contrast you see instead of a
washed-out picture. The **Match HDR colours** setting controls this conversion (see Settings below);
the default, **Auto**, does it whenever Windows HDR is on. Setup's **Match HDR colours on the TV
(recommended)** box sets the same setting: ticked means Auto, unticked means Off.

### Play sound only
- On a speaker (HomePod, stereo pair, group), click the **whole row**. A check mark appears and a
  volume slider shows under it.
- On a TV or Mac, click the **Audio** button.
- Several devices can play at the same time. Stereo pairs and groups play in sync.
- Drag the slider to set the volume. All the way left mutes. With the volume link on, every playing
  device and the Windows volume follow the slider.
- If the connection drops, the row shows "Reconnecting..." and comes back by itself.
- With **Show what's playing on the TV** on, the song title, artist and cover art appear on the
  device.

### Stop everything
**Stop AirPlay** (the blue button on the panel), or right-click the tray icon and choose **Stop
casting**. Both stop every stream, including one that is still connecting.

### Settings
Click **AirPlay Settings** at the bottom of the panel, or right-click the tray icon and choose
**Settings...**.

![Settings](images/settings-light.png)

- **General:** Start with Windows; Keyboard shortcut (shows "In use by another app" if another
  program already uses Ctrl+Alt+A); Appearance (System, Light or Dark);
  Language (System, English or Türkçe).
- **Screen mirroring:** Display to mirror (shown with more than one display; the panel names the
  chosen one under **Mirror Screen**, and a click on that line switches to the other display); Frame rate (30 or 60 fps); Quality (Auto, High 25 Mbps, Balanced 12 Mbps,
  Data saver 6 Mbps, and Ultra 25+ Mbps when the Ultra switch is on); Ultra; Include sound; Match
  HDR colours (Auto, On or Off) with a **Run HDR match** button. Quality and Ultra apply at once,
  even while you mirror. Display, frame rate, sound and HDR colours apply the next time you start mirroring.
- **Match HDR colours:** **Auto** (recommended): when Windows HDR is on, the picture is tone-mapped
  so the TV shows the colours and contrast you see; with HDR off nothing changes, and turning HDR on
  later needs nothing from you. **On**: always captures in HDR and maps it, even if the display does
  not report HDR. **Off**: standard capture; with Windows HDR on, the TV may look washed out.
  **Run HDR match** checks the display again and shows what it found (HDR on or off, and the SDR
  content brightness).
- **Audio:** Laptop volume controls AirPlay; Mute this PC while casting (only when the volume link
  is off); Starting volume; Show what's playing on the TV.
- **Devices:** the TVs you paired, with **Forget** for each one and **Forget all devices**. A
  forgotten TV asks for its PIN again.
- **Advanced:** Log level; Save log to file; Log file size; View logs; Open log folder; Reset all
  settings (paired devices are kept).
- **About:** the version, live memory use, the data folder, and **Quit AirPlay**.

#### How Auto quality works
In **Auto**, the app starts at a rate that suits your screen size and frame rate (or the best rate
it saw last time on that TV) and checks the connection once a second while you mirror. At the start
it raises the rate every 5 seconds while everything is clean. When frames start to queue up or drop,
it lowers the rate by about 30% and only raises it again after 20 clean seconds. If even the lowest
rate struggles, it drops to 30 fps until the network recovers. The picture size never changes during
a cast. **Ultra** works the same way, between 25 Mbps and the highest rate your TV and Wi-Fi allow.

### Logs and diagnostics
Settings > Advanced > **View logs**, or right-click the tray icon and choose **View logs...**.

![Logs](images/logs-light.png)

- The list follows new entries. Scroll up to stop following, and use the jump button to go back to
  the newest entry.
- Filter with the level buttons (All, Info+, Warnings+, Errors), **Filter** (categories) and the
  search box. Click a row to see all of it.
- Pause, Copy (the selected rows, or everything visible), Clear (the list only; files are kept),
  Open log file, Open folder.
- **Export diagnostics...** saves one zip with the logs, system and display information, the
  devices the app sees and your settings. It never contains pairing keys. Attach it to a bug report.
- While you mirror, a card at the top shows the picture size, frame rate, bitrate, keyframes,
  frames sent and dropped, HDR, the encoder, recoveries, encoder restarts, congestion and uptime.
- For more detail, set Settings > Advanced > **Log level** to Debug or Trace, try again, and set it
  back to Info afterwards.

The log file is `%LOCALAPPDATA%\AirPlayWindows\airplay.log` (older ones are `airplay.1.log` to
`airplay.4.log`). Settings are in `%LOCALAPPDATA%\AirPlayWindows\settings.json`, and pairings in
`%APPDATA%\WinPlay\credentials.dat`.

### Tray menu (right-click)
**AirPlay panel**, **Settings...**, **View logs...**, **Stop casting** (only while casting),
**Start with Windows** (with a check mark), **Quit**.

### Quit
Right-click the tray icon and choose **Quit**, or Settings > About > **Quit AirPlay**. Quitting stops
every stream and gives your PC its sound back first.

### Starting the app from a command line
`WinPlay.App.exe [--background]`. With `--background` it starts hidden in the tray (this is what
Start with Windows uses). Without it, the first start opens the panel, and starting it again opens
the running copy's panel.

---

## The command-line tool

`tools/WinPlay.DiscoveryCli` builds `winplay.exe`.

```powershell
dotnet run --project tools\WinPlay.DiscoveryCli -- <command> [options]
# or, after building WinPlay.sln with -p:Platform=x64:
tools\WinPlay.DiscoveryCli\bin\x64\Release\net8.0-windows10.0.22621.0\winplay.exe <command> [options]
```

Notes:
- The tool shares the pairing store with the app (`%APPDATA%\WinPlay\credentials.dat`). Pairing in
  the tool pairs the app too, and the other way round.
- It does not write the app's log file. It prints its steps to the console.
- `play` to a HomePod or Apple TV uses UDP ports 319 and 320 for its clock. If the app has already
  played to one of those since it started, it holds those ports: quit the app first, or use `--ntp`.
- Keep test volumes low.

### `discover` (default)
```powershell
winplay discover [--seconds N] [--verbose|-v]
```
Looks for devices for N seconds (default 8, range 1 to 300). Prints the grouped list (pairs and
groups as one entry) and the raw device list. `--verbose` also prints every TXT record.

### `info`
```powershell
winplay info --to "Living Room TV"
```
Asks the device for its information (`GET /info`: model, features, display size) and prints it.

### `play`
```powershell
winplay play --to "<name>[,<name>...]" [--minutes M] [--volume dB] [--tone | --lr-test] [--ntp] [--solo]
             [--title T --artist A --album B]
```

| Option | Default | Meaning |
|---|---|---|
| `--to` | required | One or more devices, comma-separated. Pairs and groups play together. |
| `--minutes` | 12 | How long to play. |
| `--volume` | -18 | Volume in dB (0 = full, -144 = mute). |
| `--tone` | off | A 440 Hz test tone instead of your PC's sound. |
| `--lr-test` | off | Left 440 Hz and right 880 Hz in turn, 4 s each (checks a stereo pair's sides). |
| `--ntp` | off | Use NTP timing instead of PTP (some third-party devices). |
| `--solo` | off | Only the named members, not the whole group. |
| `--title`, `--artist`, `--album` | | Send song information after the start. |

The tool plays your PC's whole sound output and does not mute the PC.

### `pair`
```powershell
winplay pair --to "Living Room TV" [--pin NNNN | --pin-file <path>]
```
Makes the TV show a PIN, then finishes with `--pin`, or reads the PIN from `--pin-file` (it checks
for up to 60 s). The pairing is saved in the shared store.

### `mirror`
```powershell
winplay mirror --to "Living Room TV" [--minutes M] [--fps N] [--mbps N] [--tone] [--volume-test] [--hdr-match auto|on|off] [--no-audio]
```

| Option | Default | Meaning |
|---|---|---|
| `--minutes` | 5 | How long to mirror. |
| `--fps` | 30 | Frame rate (the app defaults to 60). |
| `--mbps` | 12 | Fixed bitrate. `0` = an estimate from resolution × fps × 0.10 (4 to 60 Mbps). The tool has no adaptive bitrate. |
| `--tone` | off | A 440 Hz tone as the mirror's sound, instead of your PC's sound. |
| `--volume-test` | off | While mirroring, steps the TV volume down quietly: -26, -27, -28 dB, mute, back to -26, 5 s apart. It never turns the volume up. |
| `--hdr-match` | auto | The "Match HDR colours" mode for this run: `auto`, `on` or `off` (see FEATURES.md). The capture line printed at start shows the result. |
| `--no-audio` | off | Picture only: no sound is sent and the TV's volume is not touched. |

It needs a saved pairing. It warns, but carries on, when the device is not an Apple TV (for example
a TV with AirPlay built in). It prints each step and a frame count every 10 s.

---

## Tips
- Put names with spaces in quotes: `--to "Living Room"`.
- HomePods cannot show a picture. **Mirror Screen** appears only on devices that support it.
- If a device is missing, wait a few seconds or click the refresh button: devices answer at
  different times, and group members appear after their group leader.
