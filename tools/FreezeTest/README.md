# FreezeTest

Hardware-path harness for the "frozen picture on the TV" class of bugs (a picture that
stops after a display mode change or an encoder stall). It runs the real capture and encode
pipeline, `WinPlay.Capture.ScreenMirrorSource`, with no receiver attached. It counts encoded
frames per second, logs every keyframe and every `Diagnostic` message (capture lost or
recovered, encoder restarted), and in its default mode forces the failure that used to freeze
the stream.

Use it after any change to `src/WinPlay.Capture` (`DesktopDuplicator`, `HardwareH264Encoder`,
`MediaFoundationH264Encoder`, `CodecApi`, `HdrToSdrConverter`, `GpuColorConverter`,
`ScreenMirrorSource`).

## Build and run

```powershell
# from the repo root
dotnet build tools\FreezeTest\WinPlay.FreezeTest.csproj -c Release -p:Platform=x64
$exe = "tools\FreezeTest\bin\x64\Release\net8.0-windows10.0.22621.0\WinPlay.FreezeTest.exe"

& $exe "$env:TEMP\freeze.txt"            # default: refresh-rate switch
& $exe "$env:TEMP\freeze-kf.txt" kf      # keyframe check
& $exe "$env:TEMP\freeze-list.txt" list  # list modes, no switch
& $exe "$env:TEMP\freeze-br.txt" br      # live bitrate change, no switch
& $exe "$env:TEMP\freeze-brstill.txt" brstill  # still desktop at 25 Mbps, no switch
Get-Content "$env:TEMP\freeze.txt"
```

Arguments: `WinPlay.FreezeTest.exe [outFile] [mode]`.
- `outFile` defaults to `freezetest.txt` in the current directory.
- The file is **appended to**, never truncated. Use a new name or delete it before each run.
- It is a `WinExe` (no console window) and writes only to that file. Each run takes 8 to 15 s.
  The process exits when it is done. `br` takes about 25 s.

The source is configured as if the receiver display were 1920x1080 (`Configure(1920, 1080)`),
at 60 fps, with the automatic bitrate (`br`: a fixed 25 Mbps start).

## Modes

| Mode | What it does | Takes |
|---|---|---|
| *(none)* | Captures for 4 s. Then `ModeSwitch.Flip` switches the primary display to another refresh rate at the same resolution (the first one listed, 60 Hz to 120 Hz in the reference run) with `CDS_FULLSCREEN`, so the change is temporary. It holds that for 3 s and restores the registry mode. A mode change causes DXGI `ACCESS_LOST` and `DEVICE_REMOVED`, and on AMD it wedges the H.264 MFT. The run stops at 14 s. | ~15 s |
| `list` | The same timeline, but at the 4 s mark it only logs the current mode and the refresh rates available at this resolution. Nothing is switched. Use it to check that an alternate rate exists before relying on the default mode. | ~15 s |
| `kf` | After 3.3 s it calls `RequestKeyframe()`, then runs 5 s more. It checks the GOP set through ICodecAPI (one keyframe per 120 frames, or 2 s at 60 fps) and how fast a forced keyframe arrives. | ~9 s |
| `br` | Adaptive-bitrate check. Starts at 25 Mbps (`new ScreenMirrorSource(60, 25)`). At 12 s it calls `SetTargetBitrate(8)`, the call the adaptive controller makes, which tries the live ICodecAPI change (`TrySetBitrate`: MeanBitRate, MaxBitRate = 1.5x) and restarts the encoder at the new rate if the encoder refuses. Runs to 24 s. A 1280x720 window of random noise in the top-left corner keeps the encoder at its target. PASS needs after/before < 0.60 and the 4-12 s average under 1.2× the 25 Mbps target (the encoder must hold its target; before peak-constrained VBR the AMD MFT ran at 2×). Never switches the display mode. | ~25 s |
| `displays` | Captures every connected display for 4 s each through `ScreenMirrorSource(displayId:)`, with no receiver size, so each must be encoded at its own size. PASS needs that size and at least 120 frames per display. Never switches the display mode. | ~4 s per display |
| `brstill` | Same as `br` without the noise window: measures a still desktop. Healthy: a few Mbps at target 25 (peak-constrained VBR). CBR would pad it to 25. No verdict line. | ~25 s |

The screen flickers during the default mode. Do not run it while you are casting or using
the display for something else. If the run dies mid-switch, `ChangeDisplaySettingsEx(null, null)`
restores the mode, and so does a sign-out.

## Reading the output

Each line is `HH:mm:ss.fff <text>`:
- `diag: ...` lines come from `ScreenMirrorSource.Diagnostic`. The first two describe the
  pipeline: HDR state, capture format, tone mapping, capture size, encode size, fps, bitrate,
  and the encoder name. The `luma Y min/max/mean` line shows that conversion produced
  studio-range BT.709 (values 16 to 235).
- `t=Ns frames/s=N` lines are encoded frames in the last second, sampled once a second.
- `keyframe at frame N` is logged for each IDR frame the encoder outputs.
- `--- ... ---` lines mark the harness's own actions.
- `switch to @NHz ... result=0` and `restored original mode result=0`: 0 is
  `DISP_CHANGE_SUCCESSFUL`. Any other value means the mode change did not happen, and the run
  proves nothing.

## Expected healthy results

Reference runs on a laptop with an AMD Radeon 890M (HDR on, 2880x1800):
[last-result.txt](last-result.txt) for the default mode and
[last-keyframe-result.txt](last-keyframe-result.txt) for `kf` (adaptive-bitrate build; the
`luma` line is now Debug-level and not shown), [last-bitrate-result.txt](last-bitrate-result.txt)
for `br`.

Default mode, healthy:
1. The first diag lines show the hardware encoder. The current code names it
   `Hardware H.264 (AMD)` (`HardwareH264Encoder.Name`). last-result.txt (default mode) was made
   by an older build and shows `H.264 hardware (AMDh264Encoder)`; the kf and br references show
   the current `Hardware H.264 (AMD)`. With HDR on they show
   `R16G16B16A16_Float → tone-mapped to SDR BT.709`.
2. About 60 frames/s before the switch. The first second is lower because of warm-up.
3. After the switch: `capture lost (DXGI_ERROR_ACCESS_LOST ...)`, then
   `capture recovered after N attempt(s)`. A second loss (`DEVICE_REMOVED`, then
   `E_ACCESSDENIED ... retrying`) when the mode is restored is normal.
4. If frames stop for about 1.5 s: `encoder stopped producing frames - restarting encoder`,
   then `encoder restarted`. **At most one restart per mode change.**
5. frames/s goes back to about 60 within 1 to 2 s after `--- back to desktop ---`, and stays
   there until `done`.

`kf` mode, healthy:
- `keyframe at frame 1`, then one every 120 frames (121, 241 ...).
- The forced keyframe arrives within about 2 frames of the `--- RequestKeyframe at frame N ---`
  line (175 then 176 in the reference; 159 then 161 in the older one). After that, the regular
  GOP continues from the forced keyframe (296, 416).
- 60 frames/s throughout.

`br` mode, healthy:
- A `t=Ns frames/s=N Mbps=X target=T fps=F` line each second: about 60 frames/s throughout,
  `target=8` after the change, and the measured Mbps dropping by about the same ratio. On the
  AMD 890M (peak-constrained VBR) the noise window holds the target: 25.5 Mbps at 25
  and 8.0 Mbps at 8 ([last-bitrate-result.txt](last-bitrate-result.txt), PASS 0.31). About 2x
  the target (50 at 25) means the rate-control mode was not set and fails the 'before < 30' check.
- `diag: bitrate 25 → 8 Mbps (live)` right after `--- SetTargetBitrate(8) ... ---`, and
  `TrySetBitrate returned true`. `false (encoder restarted at the new rate)` is acceptable: the
  fallback worked; it shows `encoder restarted at 8 Mbps` and `encoder restarts 1`.
- The last lines: the two averages (4-12 s and 16-24 s) and `PASS: after/before = 0.3x`.
  `FAIL` means the encoder ignored the new rate: check `CodecApi.MeanBitRate` and the restart path.

Unhealthy, and what each sign points to:
- frames/s stays 0 until `done`: capture did not recover (`DesktopDuplicator`), or the encoder
  watchdog did not fire (`IsStalled`).
- Repeated `restarting encoder` lines in steady state: a false stall. Brand-new encoders must
  set `_createdTicks` at the end of the constructor.
- The process vanishes with no `done`: a native access violation, usually from calling into a
  wedged AMD MFT. Wedged encoders must be abandoned without any COM call. Check Event Viewer,
  Windows Logs, Application, for a .NET Runtime or Application Error entry.
- Only a keyframe at frame 1 in `kf` mode: the GOP was not applied (`CodecApi`, ICodecAPI
  `GopSize`).
- `luma` max above 235 or min below 16: a full-range output. The TV will show crushed blacks
  and clipped whites.
