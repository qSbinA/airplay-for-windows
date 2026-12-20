## What this changes

<!-- A short description, and the issue it fixes if there is one (for example "Fixes #12"). -->

## How you tested it

<!-- The devices you tried (for example "Apple TV 4K, HomePod mini"), and what you checked. -->

## Checklist

- [ ] `dotnet build WinPlay.sln -c Release -p:Platform=x64` has 0 warnings and 0 errors.
- [ ] `dotnet test tests\WinPlay.Core.Tests -c Release` passes, with new tests for protocol, parsing or queue changes.
- [ ] Capture or encoder changes were checked with `tools/FreezeTest`.
- [ ] UI changes were checked in light and dark mode (screenshots below).
- [ ] Nothing new runs on a timer while the panel is closed and nothing is casting.
- [ ] No keys, PINs or credential bytes are logged.
- [ ] Docs and `CHANGELOG.md` are updated if behaviour changed.
