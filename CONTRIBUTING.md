# Contributing to AirPlay for Windows

Thanks for helping. Bug reports, device compatibility notes, ideas and pull requests are all
welcome. Please follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Report a bug

Open an issue and pick **Bug report**. Please include:

- Your Windows version (Settings > System > About) and graphics card.
- The AirPlay for Windows version (Settings > About in the panel).
- The device you cast to (for example "Apple TV 4K" or the TV brand and model) and whether it is
  mirroring or audio only.
- What you did, what you expected, and what happened.
- If you can, a diagnostics zip: Logs page > **Export diagnostics...**. It never contains your
  pairing keys. For hard problems, set Settings > Advanced > Log level to Debug, try again, and then
  export.

First check [Troubleshooting](docs/TROUBLESHOOTING.md). Many problems have a quick fix there.

## Suggest a feature

Open an issue and pick **Feature request**. Tell us what you want to do and why. The app is meant
to stay small and light when idle, so not every idea will fit, but every idea gets read.

## Build and test

You need Windows 11, the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and Git.

```powershell
git clone https://github.com/qSbinA/airplay-for-windows.git
cd airplay-for-windows
dotnet build WinPlay.sln -c Release -p:Platform=x64   # expect 0 warnings and 0 errors
dotnet test tests\WinPlay.Core.Tests -c Release       # every test must pass
```

Build `WinPlay.sln`, not `WinPlay.slnx` (many .NET 8 SDKs cannot read `.slnx`).
[Architecture](docs/ARCHITECTURE.md) explains how the code fits together, including how to add a
setting, a page, a log category or a statistic. After a change to `src/WinPlay.Capture`, run
[FreezeTest](tools/FreezeTest/README.md) and compare with its reference results.

## Ground rules

- **No Apple code, and no new key material.** This is an interoperability project. Do not paste Apple
  source, disassembly or private keys. The fixed FairPlay values already here come from doubletake. Protocol facts and behaviour seen on the wire are fine.
- **Mind the licenses.** The project is GPL-3.0-or-later. Ported code must have a compatible
  license and be credited in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). New files start
  with `// SPDX-License-Identifier: GPL-3.0-or-later`.
- **Keep `WinPlay.Core` free of UI and GPU code.** Platform code belongs in `WinPlay.Capture` or
  `WinPlay.App`.
- **Light when idle.** Nothing may run on a timer, poll or animate while the panel is closed and
  nothing is casting. Live pages subscribe only while they are visible.
- **Logging.** Use `WinPlay.Core.Diagnostics.Log` with a lower-case category. Busy code paths log
  at Trace, behind `Log.IsEnabled`. **Never log keys, PINs, credential bytes or the `pk` TXT
  value**, and never add `credentials.dat` to the diagnostics zip.
- **Quiet audio.** Any new default or test volume must be quiet (about -24 dB or lower) and must never
  step up to a loud level.
- **Keep the program name.** The exe stays `WinPlay.App.exe`: the Start menu shortcut, Start with
  Windows and the pinned tray icon point at it.
- **UI.** Colours come from `Theme/Colors.Light.xaml` and `Theme/Colors.Dark.xaml` through
  `DynamicResource` (no hard-coded colours). Blue (#0A84FF) means "casting". Check every changed
  page in light and dark mode.
- **Texts and translations.** Write texts in English, as `{loc:T 'Text'}` in XAML and `Loc.T("Text")`
  in code, and add them to every file in `src/WinPlay.App/Languages` (a test checks this). To add a
  language, copy `tr.json` to `<language code>.json` and translate the right-hand side. Log lines
  stay in English.
- No new NuGet packages or UI frameworks without a measured reason.
- Follow [.editorconfig](.editorconfig): UTF-8, LF line endings (CRLF for `.ps1`), a final
  newline.

## Pull request checklist

- [ ] `dotnet build WinPlay.sln -c Release -p:Platform=x64` has 0 warnings and 0 errors.
- [ ] `dotnet test tests\WinPlay.Core.Tests -c Release` passes, with new tests for protocol,
      parsing or queue changes.
- [ ] Capture or encoder changes were checked with FreezeTest.
- [ ] UI changes were checked in light and dark mode (screenshots in the pull request).
- [ ] Docs and `CHANGELOG.md` are updated if behaviour changed.
- [ ] The change is small and focused on one thing.

By contributing, you agree that your work is released under the project's license,
GPL-3.0-or-later. See [LICENSE](LICENSE).
