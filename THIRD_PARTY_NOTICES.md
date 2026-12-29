# Third-Party Notices

AirPlay for Windows is a modified version of [WinPlay](https://github.com/dineshdhotrad/WinPlay)
(Copyright (c) 2026 Dinesh Dhotrad). The changes of this fork are Copyright (c) 2026 qSbinA.
Both are licensed under **GPL-3.0-or-later** (see [`LICENSE`](LICENSE)). WinPlay's license choice
is dictated by the provenance of some components below — in particular a derivative of an
LGPL-3.0 project — and by the copyleft licensing that is standard across the open-source
AirPlay ecosystem.

AirPlay for Windows, like WinPlay, contains **no Apple source code.** Where it works with Apple's
protocols, it does so through code informed by public protocol documentation and the open-source
projects credited here. The FairPlay part does include **fixed key values and tables**: they come
from the open-source doubletake project, which published them (see below).

The full license texts are in the [`licenses`](licenses) folder: [LGPL-3.0](licenses/LGPL-3.0.txt),
[MIT, with each copyright line](licenses/MIT.txt), and
[the notices of .NET's own parts](licenses/dotnet-third-party-notices.txt). The GPL is in
[`LICENSE`](LICENSE).

---

## Ported / derivative code (carries the upstream license)

### airplay-sender-windows · GPL-3.0-or-later
- Upstream: <https://github.com/tling0001/airplay-sender-windows> (by tling0001), itself based on WinPlay
- Used in: `src/WinPlay.Core/Discovery/AirPlayDevice.cs`, `src/WinPlay.App/Services/StreamController.cs`,
  `src/WinPlay.App/ViewModels/PickerRowViewModel.cs`, `src/WinPlay.App/ViewModels/MainViewModel.cs`
  and `tests/WinPlay.Core.Tests/AirPlayParsingTests.cs`
- This fork started from WinPlay with that project's changes on top. What remains of them is the
  rule that offers mirroring to any TV or Mac that says it supports it, the test for that rule, and a
  few lines behind the Refresh button.

### doubletake — FairPlay SAP whitebox · LGPL-3.0-or-later
- Upstream: <https://github.com/omarroth/doubletake> (© omarroth)
- Used in: `src/WinPlay.Core/Fairplay/**`, and the test values in
  `tests/WinPlay.Core.Tests/FairplaySapTests.cs` and `FairplayPrimitiveTests.cs`
- WinPlay's FairPlay SAP module (the white-box substitution/permutation tables, the
  modified-MD5 compressor, the inverse-AES message cipher, the SAP-hash circuit, and the
  m2→m3 exchange) is a faithful C# port of doubletake's Go implementation, including its
  fixed key values.
  As a derivative work it remains available under **LGPL-3.0-or-later**; the combined
  WinPlay work is distributed under GPL-3.0-or-later, which is compatible.

### owntone / libairptp — PTP grandmaster · MIT
- Upstream: <https://github.com/owntone/owntone-server> `src/libairptp`, and <https://github.com/owntone/libairptp>
  (Copyright (c) 2026 OwnTone)
- Used in: `src/WinPlay.Core/Ptp/PtpMaster.cs`
- The AirPlay-profile PTP message construction (Announce/Sync/Follow_Up/Delay_Resp,
  the Apple-specific TLVs and field values) is ported from the MIT-licensed libairptp.

---

## Consulted for protocol understanding (no code copied)

These projects were read to understand Apple's undocumented AirPlay 2 wire protocols
(RTSP/RAOP flow, HAP pairing, plist/TLV formats, the mirroring SETUP contract). WinPlay's
implementations of those parts are original expression; protocols themselves are facts.

| Project | License | What it informed |
|---|---|---|
| [owntone-server](https://github.com/owntone/owntone-server) | GPL-2.0 | RAOP/RTSP sequence, ALAC framing, sync/timing packets, group handling |
| [pyatv](https://github.com/postlund/pyatv) | MIT | HAP transient/PIN pairing and pair-verify model |
| [airplay2-receiver](https://github.com/openairplay/airplay2-receiver) | — | Mirroring two-phase SETUP contract (receiver side) |
| [UxPlay](https://github.com/FDH2/UxPlay) | GPL-3.0 | Mirroring stream key derivation, receiver behavior |
| [shairport-sync](https://github.com/mikebrady/shairport-sync) | BSD/MIT | RTP timing behavior |
| [nqptp](https://github.com/mikebrady/nqptp) | GPL-2.0 | AirPlay-2 PTP behavior |
| [airplay-spec](https://github.com/openairplay/airplay-spec) | — | Device types and feature bits |

## Runtime dependencies (NuGet)

| Package | License |
|---|---|
| NAudio.Wasapi, NAudio.Core | MIT |
| BouncyCastle.Cryptography | MIT |
| Vortice.Direct3D11 / Vortice.MediaFoundation / Vortice.D3DCompiler, with Vortice.DXGI, Vortice.DirectX and Vortice.Mathematics | MIT |
| SharpGen.Runtime, SharpGen.Runtime.COM | MIT |
| System.Security.Cryptography.ProtectedData | MIT |
| Microsoft.Windows.SDK.NET and WinRT.Runtime, Microsoft's .NET bridge to Windows' own features | [Windows SDK license](https://aka.ms/WinSDKLicenseURL) |

The app runs on .NET 8 and WPF (MIT), which Setup includes. The installer is built with
[Inno Setup](https://jrsoftware.org/isinfo.php) (Inno Setup License). The tests use xUnit (Apache-2.0)
and Microsoft.NET.Test.Sdk (MIT); they are not part of the app.

The reference projects above are **not** redistributed with this app; they were used only
during development and are not part of the published source tree.
