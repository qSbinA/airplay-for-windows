# Troubleshooting

Find your problem below: what you see, what to check, and what it means. How the parts work is in
[ARCHITECTURE.md](ARCHITECTURE.md).

## First steps for any problem

1. **Read the log.** Right-click the tray icon and choose **View logs...**, or open
   `%LOCALAPPDATA%\AirPlayWindows\airplay.log`. Pick **Warnings+** first.
2. **Ask for more detail.** Settings > Advanced > Log level **Debug** (or **Trace** for every
   network request and frame), try again, then set it back to Info.
3. **Export diagnostics** (Logs page > **Export diagnostics...**). The zip holds the logs,
   `system.txt` (Windows build, graphics card, display modes, HDR, memory, live mirroring stats),
   `devices.txt` (what the app sees on the network) and `settings.json`. It never contains pairing
   keys. Attach it when you [open an issue](https://github.com/qSbinA/airplay-for-windows/issues).
4. **While mirroring,** open the Logs page: the card at the top shows the frame rate, bitrate,
   dropped frames, congestion, recoveries and encoder restarts live.

---

## Installing and starting

### "Windows protected your PC"
The app and its Setup are not code-signed yet, so Microsoft Defender SmartScreen does not know them
and shows a blue box. Click **More info**, then **Run anyway**. Your browser may also warn that the
file is not commonly downloaded: choose **Keep** (in Edge: **...** > **Keep** > **Show more** >
**Keep anyway**).

### The app is blocked from starting
If Microsoft Defender's **Use advanced protection against ransomware** rule (an attack surface
reduction rule) is on, Defender may block unsigned programs from starting, and you may see a
"Windows Security" notification. To allow AirPlay for Windows:

1. Open **Windows Security > Virus & threat protection > Protection history**.
2. Find the blocked item for `WinPlay.App.exe` and choose **Allow on device**, if it is offered.
3. If that is not offered (for example when an administrator manages these rules), the rule needs
   an exclusion for `WinPlay.App.exe`. An administrator can add one with
   `Add-MpPreference -AttackSurfaceReductionOnlyExclusions "<path to WinPlay.App.exe>"` in an
   elevated PowerShell.

### Windows Firewall asks about the app
Allow it on **private** networks. The app needs the network to find your devices (mDNS on UDP
port 5353) and to stream to them. If you clicked Cancel by mistake, open **Windows Security >
Firewall & network protection > Allow an app through firewall** and tick **Private** for it.

---

## The app and the panel

### The tray icon is missing
- It may be behind the `^` arrow next to the clock. Drag it next to the clock, or turn it on in
  Settings > Personalization > Taskbar > Other system tray icons.
- Is the app running? Task Manager > Details > `WinPlay.App.exe`. If not, start it from the Start
  menu.
- After Windows Explorer restarts, the icon comes back by itself. If the log says
  `tray icon unavailable; the panel opens on launch only`, start the app again from the Start menu
  to get the panel.

### Clicking the icon does nothing, or the panel closes at once
- A click right after the panel closed (within 0.4 s) is ignored on purpose. Click again.
- The panel closes when it loses focus. A program that takes the focus (an overlay app) closes it.

### Ctrl+Alt+A does not open the panel
Look at Settings > General > Keyboard shortcut. "In use by another app" (orange) means another
program took Ctrl+Alt+A first. The log shows
`[tray] panel shortcut Ctrl+Alt+A is in use by another app (error 1409)`. Close that program, then
turn the switch off and on again. The shortcut itself cannot be changed yet.

### The panel is in the wrong place or cut off
- The panel is placed above the taskbar, also with an auto-hiding taskbar or a taskbar on another
  edge. After a monitor change, close and open the panel again: it is placed fresh every time.
- Its height is at most 85% of the screen; longer pages scroll. If buttons at the bottom of a page
  are cut off, please report it with a screenshot.

### Starting the app again opens nothing, or two copies run
Only one copy runs at a time. Starting it again asks the running copy to open its panel. Two copies
can only appear for two different Windows users. If the panel does not open on a second start, look
for `[app] another launch asked for the panel` in the log.

### It does not start with Windows
Check Settings > General > Start with Windows. Task Manager > Startup apps can also turn it off
separately: make sure it is **Enabled** there.

---

## Finding devices

### No devices, or a device is missing
- Your PC and the device must be on the **same network**. Guest networks, some mesh routers and
  "AP isolation" or "client isolation" block devices from finding each other. Some routers also
  block it between wired and Wi-Fi devices.
- Allow the app through Windows Firewall on **private** networks, and make sure your network is set
  to **Private**, not Public (Settings > Network & internet > your network).
- Click the refresh button. Group members appear after their group leader.
- Is AirPlay turned on on the TV? On many TVs it is in the settings under AirPlay or Apple AirPlay
  & HomeKit.
- `devices.txt` in a diagnostics zip shows exactly what the app sees.
- `[discovery] mDNS could not start: ...` means UDP port 5353 could not be used. Another program
  may hold it.

### A TV has no "Mirror Screen" button
Mirroring is offered only when the device says it supports AirPlay screen mirroring, or is an Apple
TV. HomePods never mirror. Check the `Mirroring:` and `Features:` lines for the device in
`devices.txt`.

---

## Pairing

### "Pair with <name>" keeps coming back, or "Pairing needed — try again"
- The TV no longer accepts the saved pairing (it was reset, or the pairing was removed on the TV).
  Settings > Devices > **Forget** that TV, then start again and type the new PIN.
- The PIN box waits up to 120 s. After that it closes and the start fails
  (`[pairing] pairing with <name> cancelled or timed out`).
- A wrong PIN fails with `[pairing] pairing with <name> failed` and the reason. Try again.

### Where the pairings are kept
`%APPDATA%\WinPlay\credentials.dat`, encrypted for your Windows user (DPAPI). Another user or
another PC cannot use it. Deleting it forgets every paired TV (the same as **Forget all devices**).

---

## Mirroring

### It does not start
Find the last `[mirror]` line before the error:

| Last line or error | Meaning and fix |
|---|---|
| `does not advertise AirPlay screen mirroring support` | The device cannot mirror (see above). |
| `has no IPv4 address yet`, or the row says "Device not ready yet — try again" | The app has not found the device's address yet. Wait a moment or click refresh. |
| stuck at `connecting to ...:7000`, then "Couldn't reach the device" or "Cancelled" | The network or the firewall, or the TV is asleep. Wake the TV and check that AirPlay is on. The app gives up after 25 s. |
| `pair-verify (stored credentials)`, then a failure | The saved pairing is out of date: Forget the TV and pair again. |
| `receiver has no FairPlay (404) - using pair-verify keys only` | **Normal** for many TVs with AirPlay built in. Not an error. |
| `SETUP ...` with 400 | The device did not accept the stream setup. The device's answer is in the log as a `[mirror]` warning. The request itself is never logged in full, because it can carry keys. Please report it. |
| `MF_E_INVALIDMEDIATYPE` or encoder errors at the start | The video encoder did not accept the size or format. Try 30 fps. If no hardware encoder works, the app uses Windows' software encoder (`hardware encoder unavailable (...); using software`). |

### The picture on the TV freezes
Check the log around the freeze:

| Log line | Meaning |
|---|---|
| `[capture] capture lost (...) - re-acquiring the desktop`, then `capture recovered after N attempt(s)` | Normal after a display change, a UAC prompt, the lock screen or turning HDR on or off. The last picture is repeated meanwhile. |
| `[encoder] encoder stopped producing frames - restarting encoder`, then `encoder restarted` | The graphics card's encoder stalled after a display change and was restarted. One restart per change is normal. |
| `[encoder] ... is wedged - abandoning it without release` | Expected after a display change on some AMD drivers. The app starts a fresh encoder. |
| `[mirror] network congestion: dropped N queued frames - waiting for a fresh keyframe`, then `video resumed on a fresh keyframe` | The Wi-Fi could not keep up. Short pauses are expected. In Auto and Ultra the app lowers the bitrate by itself (see the `[bitrate]` lines). If it keeps happening, pick Balanced or Data saver, or 30 fps. |
| `[mirror] encoder parameters changed - resending codec packet` | Normal after an encoder restart. |
| `warning: encoder keyframe interval could not be set` | The encoder does not support a setting the app uses. Recovering from congestion may be slow. Please report it with a diagnostics zip. |
| nothing at all, and the frame rate on the Logs card is 0 | Capture or encoding is stuck. Please report it with a diagnostics zip. |

If the app disappears while mirroring and the log has no error, a graphics driver crashed it. Check
Event Viewer > Windows Logs > Application for a ".NET Runtime" or "Application Error" entry, and
include it in a bug report.

### "Mirroring ended by the device"
The TV closed the session: it changed input, went to standby, or lost Wi-Fi. The log shows
`[mirror] mirroring to <name> ended by the receiver`. Start mirroring again. Mirroring does not
reconnect by itself yet.

### Colours or contrast look wrong on the TV
- With Windows HDR on, the log should show
  `[capture] HDR desktop: FP16 scRGB capture, tone-mapped to SDR BT.709`, and the Logs card HDR
  "On (tone-mapped)". If HDR is on but the log says `SDR desktop: 8-bit BGRA capture`, the HDR
  capture failed: please report it with a diagnostics zip.
- Check Settings > Screen mirroring > **Match HDR colours**. It should be **Auto** (or **On**).
  Click **Run HDR match**: it checks the display again and says whether HDR is on and whether your
  graphics driver can capture it. If it says the driver can't capture HDR, turn HDR off in Windows
  display settings while you mirror.
- At Debug level, `[capture] luma Y min=... max=...` should stay between 16 and 235. A max of 255 or
  a min of 0 means crushed blacks and clipped whites: please report it.
- In HDR mode, the brightness of normal content follows Windows' **SDR content brightness** slider
  (Settings > System > Display > HDR).
- The TV's own picture mode matters too. Compare with the TV's other inputs.

### The picture is choppy or the frame rate is low
Look at the Logs card: frame rate (actual / target), Mbps, dropped frames, congestion. Congestion
means the network is the limit: in Auto and Ultra the app already lowers the bitrate, so lower the
Quality only if it keeps happening. A low frame rate without congestion means the PC is the limit:
check the encoder name (software encoding is slower) and try 30 fps.

### The picture is blurry, or the bitrate keeps changing
In Auto and Ultra the bitrate goes up and down with your Wi-Fi; filter the Logs page by the
`bitrate` category to see why. Right after the start the picture can be a little soft while the
rate climbs (about 20 s to the top in Auto, about 35 s with Ultra on). For a steady rate, pick High, Balanced or Data saver. The
picture size never changes during a cast, and is never bigger than the size the TV reports (often
1920×1080).

### Mirroring with no sound
- **The row says "Mirroring · no sound output on this PC"**, or the log has
  `Windows has no playback device`: Windows itself has no working speaker or output, so there is
  nothing to send. Check that your PC plays sound on its own. Fix it in Windows (Settings > System >
  Sound > Output, update or restart the audio driver, or restart the PC).
- Settings > Screen mirroring > **Include sound** must be on (it applies at the next start).
- The line `mirroring to <name> (sound off)` in the log tells you whether sound was included. It is
  off when the TV did not accept a sound stream
  (`receiver did not grant an audio stream — mirroring video only`).
- A TV takes one stream from a PC at a time. Starting mirroring closes an Audio-only stream to the
  same TV (the mirror carries the sound). Turning Audio on while it mirrors shows
  "Sound plays through mirroring".

---

## Audio

### No sound from the PC speakers
The app mutes your PC while its sound plays on AirPlay, and unmutes the same device when the last
stream stops, when you quit, and when you sign out. If the app was ended (Task Manager, a crash)
while casting, it could not unmute: click the speaker icon on the taskbar, unmute, and set the
volume again. The log shows `laptop volume controls AirPlay: "<device>" muted` without a later
`laptop volume released` (or, with that setting off, `muted local output` without `unmuted`).

With **Laptop volume controls AirPlay** on, your PC is muted for the whole cast and gets its own
volume and mute state back when you stop (`[audio] laptop volume released: "<device>" back to N%`).

### The sound plays twice (echo)
**Mute this PC while casting** is off and the volume link is off, or the log says
`process loopback unavailable (...); falling back to endpoint loopback without local mute`. In that
fallback the PC cannot be muted, because the app would then record silence.

### The volume keys do not change the TV volume
Settings > Audio > **Laptop volume controls AirPlay** must be on. The link stays on the speaker or
headphones that were the default when casting started: plugging in headphones during a cast does
not move it.

### Audio stops after about 30 s, or keeps reconnecting
The device stopped hearing from the app: a network hiccup. The app reconnects by itself
(`[audio] connection to <name> lost`, `reconnect ... failed (attempt N)`,
`reconnected to <name>`). If it never reconnects, check the device's network.

### Only one speaker of a stereo pair plays
Both speakers must be found on the network. Wait a few seconds or click refresh, and check
`devices.txt` for both. `winplay play --to "<pair>" --lr-test` checks the left and right sides (see
[USAGE.md](USAGE.md#play)).

### `cannot bind PTP ports 319/320`
Another program that uses the PTP clock protocol, or a second copy of the AirPlay engine (the
command-line tool while the app is running), holds those ports. Close the other one.

### "Show what's playing" shows nothing
It works for **audio** streams, not for mirroring alone. The playing app must use Windows media
controls (Spotify and browsers do). The log shows `[nowplaying] started`.

---

## Settings and logs

### Settings are not kept, or reset themselves
`[settings] settings.json could not be read; using defaults` means the file is damaged. Delete
`%LOCALAPPDATA%\AirPlayWindows\settings.json` and set your choices again. Values outside the allowed
range are corrected when the file is read (for example the frame rate to 30 or 60).

### The log file is missing or stops growing
- Settings > Advanced > **Save log to file** must be on.
- Files rotate at the chosen size, and five are kept: `airplay.log` is the newest.
- If the folder cannot be written, entries are kept in memory and the file later gets a
  `N log entries were not written to the file (file error)` note.

---

## FAQ

**Does it need iTunes or Bonjour?** No. Finding devices, pairing and streaming are all built in.

**Can it mirror Netflix or other protected video?** No. DRM-protected video shows up black. That is
how Windows screen capture works.

**Does it send data anywhere?** No. It talks only to AirPlay devices on your local network. Pairing
keys stay on your PC, encrypted.

**Which graphics cards work?** Any card with Direct3D 11. The app uses the card's H.264 encoder
(AMD, Intel, NVIDIA, Qualcomm) and falls back to Windows' software encoder.

**Does it send HDR to the TV?** No. An HDR screen is converted to SDR (the **Match HDR colours**
setting, Auto by default), so the TV matches what you see on your screen. HEVC and HDR10 output are not supported.

**Why is the picture 1080p on my 4K TV?** The app never sends a picture bigger than the size the TV
reports, and many TVs report 1920×1080 for AirPlay.

**Can it mirror a second monitor?** Yes. Click the display name under **Mirror Screen**, or choose it in Settings > Screen mirroring > **Display to mirror** (shown when more than one display is connected), then start mirroring again.
