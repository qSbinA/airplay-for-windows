# Security policy

## Supported versions

| Version | Supported |
|---------|-----------|
| 1.0.x   | Yes       |
| < 1.0   | No        |

## Report a vulnerability

Please do not put the details of a security problem in a public issue. Anyone can read those.

GitHub's private report form is not turned on for this project. Instead,
[open a normal issue](https://github.com/qSbinA/airplay-for-windows/issues) that only says
you have a security report and would like a private way to send it. The maintainer will answer there
with one.

When you send the report, please include what you found, how to reproduce it, and which version you
used. You will get a reply as soon as possible, and a fix will be released before details are made public.

## What the app does and does not do

AirPlay for Windows talks to AirPlay 2 devices on your local network.

- **Pairing keys** are stored encrypted for your Windows user (DPAPI) in
  `%APPDATA%\WinPlay\credentials.dat`. They never leave your PC. The diagnostics zip never
  includes them, and the log never records keys or PINs.
- **No telemetry.** The app makes no internet connections. It only talks to devices on your local
  network.
- **Device identity is not pinned between sessions.** Like other open-source AirPlay senders, the
  app checks the pairing but cannot detect another computer on your network pretending to be your
  TV. Use it on a network you trust.
- **Fixed FairPlay values are part of the code.** They come from the open-source doubletake project
  and are the same in every copy. They are not your keys and do not unlock your devices.
- The app runs as your user and never asks for administrator rights.
