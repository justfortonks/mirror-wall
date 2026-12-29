# Mirror Wall: licences and source code

Mirror Wall is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License, version 3 (the `LICENSE` file, also inside the app at
`Mirror Wall.app/Contents/Resources/LICENSE`, and `LICENSE.txt` in the Windows version's
install folder). It comes with no warranty.

Mirror Wall's source code, including the changes it makes to UxPlay, is at
<https://github.com/justfortonks/mirror-wall>. Each release on that page also carries the exact
UxPlay source its receiver was built from (`UxPlay-source-<commit>.tar.gz`; the Windows
receiver also has `uxplay-windows.patch`, included in that archive, applied on top). If you were given
the app some other way and can't reach that page, ask whoever gave it to you for the source:
under the GPL they must provide it.

The app icon was made for Mirror Wall by its author and is covered by the same licence.

Mirror Wall is not affiliated with or endorsed by Apple. AirPlay and iPhone are trademarks of
Apple Inc.

The phone frames for the Zebra HC50, Honeywell CT37 and Spectralink Versity 95/96 and 97
(`Sources/MirrorWall/Resources/Bezels`) are cut from the makers' own product photographs, with
the printed brand names removed; those photographs remain their owners'. Mirror Wall is not
affiliated with or endorsed by Zebra Technologies, Honeywell or Spectralink, whose names and
product names are their trademarks.

## What the app includes

### UxPlay (GNU GPL v3)

The AirPlay receiver inside the app (`Contents/Resources/receiver/bin/uxplay`) is
[UxPlay](https://github.com/FDH2/UxPlay) by the UxPlay developers, built from commit
`ec203121355220dd90278a369eeabb0b8ba4f14a` with the five patches in this repository's
`patches/` folder applied (`scripts/build-uxplay.sh` does exactly that). UxPlay is licensed
under the GNU GPL v3 and includes code from RPiPlay (GPL v3), ShairPlay and AirplayServer
(LGPL v2.1 or later), PlayFair (GPL) and llhttp (MIT); see UxPlay's README for details.

Because the app ships UxPlay, Mirror Wall as a whole is distributed under the GPL v3.

### GStreamer and the libraries it loads (mostly LGPL)

The receiver carries the parts of [GStreamer](https://gstreamer.freedesktop.org) (LGPL v2.1 or
later) it needs, and the libraries those load, among them GLib (LGPL v2.1 or later), FFmpeg
(through GStreamer's libav plugin), OpenSSL 3 (Apache 2.0) and libplist (LGPL v2.1 or later).
They are the unmodified builds from [Homebrew](https://brew.sh). The exact list, with each
library's version and licence, and the licence files themselves, are inside the app in
`Contents/Resources/receiver/licenses/`. Their source is available from each project's homepage
(listed there) and from Homebrew.

They are separate dynamic libraries: you can replace any of them in
`Contents/Resources/receiver/lib/` with your own build.

### Syphon (BSD licence)

The OBS feed uses the [Syphon framework](https://github.com/Syphon/Syphon-Framework),
`Contents/Frameworks/Syphon.framework`, built from commit
`f4761677a45b8034a3c2069ec0f3d2553da81fba`. Its licence:

```
Copyright 2010 bangnoise (Tom Butterworth) & vade (Anton Marini).
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

* Neither the name of the Syphon Project nor the names of its contributors
may be used to endorse or promote products derived from this software
without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDERS BE LIABLE FOR ANY
DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## The Windows version

The Windows version (`MirrorWall-Setup.exe`, installed to `C:\Program Files\Mirror Wall`) is
covered by the same licence and carries the same UxPlay, built for Windows with
`windows/receiver/build-uxplay.sh`, which applies `windows/receiver/uxplay-windows.patch` on top
of the patches above.

- **GStreamer, FFmpeg and the libraries they load** (mostly LGPL v2.1 or later) are the
  unmodified builds from [MSYS2](https://www.msys2.org) (UCRT64). `receiver\licenses\packages.txt`
  lists the MSYS2 package and version each one came from, with each package's licence files
  beside it; their source is on MSYS2's package pages. They are separate DLLs in the `receiver`
  folder that you can replace with your own builds. The app itself decodes and records with the
  same FFmpeg DLLs, through [FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen) (LGPL v3).
- **Spout2** (BSD 2-clause licence, `Spout2-LICENSE.txt` in the install folder): the OBS feed's
  `MirrorSpout.dll` is built from [Spout2](https://github.com/leadedge/Spout2) release 2.007.018.
- **Spout2 plugin for OBS** (GNU GPL v2): the unmodified [Spout2 plugin installer](https://github.com/Off-World-Live/obs-spout2-plugin/releases/tag/1.15.0)
  is version 1.15.0. The installed app's `obs-spout2-plugin` folder contains `LICENSE.txt` and
  `Spout2-plugin-source.zip`, with the plugin source at commit
  `6fcd49fe04820087b08f0906f3521bf02ff832cf` and its Spout2 dependency at commit
  `a26f74a11d43ef74778d73b6741d6805462702c0`. The dependency's licence is included in the zip.
- **.NET** (MIT licence): the app includes Microsoft's .NET runtime and WPF.
- **QRCoder** (MIT licence, Copyright (c) 2013-2018 Raffael Herrmann): draws the QR code on a slot's
  Android Address window, from [QRCoder](https://github.com/codebude/QRCoder) 1.6.0.

## Mirror Wall Cast (Android)

Mirror Wall Cast (`android/`) is covered by the same licence. To scan a slot's or a pairing QR code it
uses Google's code scanner, `com.google.android.gms:play-services-code-scanner` 16.1.0, which runs
inside Google Play services on the phone and is covered by Google's own terms. It is the only
library the app adds to the Android and Kotlin ones it is built with.

## The Stream Deck plugin

The [Mirror Wall Stream Deck plugin](stream-deck/) is covered by the same licence. It bundles the
[Elgato Stream Deck SDK](https://github.com/elgatosf/streamdeck) (`@elgato/streamdeck`),
`@elgato/utils`, `@elgato/schemas` and `@streamdeck/core` (MIT), as well as
[ws](https://github.com/websockets/ws) (MIT), [Zod](https://github.com/colinhacks/zod) (MIT) and
[tslib](https://github.com/microsoft/tslib) (0BSD).

The property inspector includes [SDPI Components 4.0.1](https://github.com/geekyeggo/sdpi-components/tree/v4.0.1)
(MIT), which bundles [Lit](https://github.com/lit/lit), including `@lit-labs/task` (BSD 3-clause).
The plugin carries the full [third-party licence texts](stream-deck/com.justfortonks.mirrorwall.sdPlugin/THIRD_PARTY_NOTICES.txt).
