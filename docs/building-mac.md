# Building the Mac app

How the Mac app works inside, and how to build it from source. For downloads and everyday use,
see the [README](../README.md). The Windows app has its own guide in
[windows/README.md](../windows/README.md).

## How it works

The AirPlay protocol work is done by [UxPlay](https://github.com/FDH2/UxPlay) (GPLv3), run as
a separate `uxplay` process per slot, each with its own name, ports and device ID (one uxplay
instance only accepts one phone at a time). Instead of letting uxplay draw its own window, each
process forwards the decrypted H.264 video over RTP to a localhost UDP port (`-vrtp`). The app
reassembles the frames, decodes them once with VideoToolbox, and shows each picture through an
`AVSampleBufferDisplayLayer` in the slot's tile and in its own window, if open.

Frames are shown as they arrive (`-vsync no`). With UxPlay's default timestamp sync, testing
showed the picture freezes for good after a phone sleeps and wakes; without it, it recovers.

| Slot | Name shown on the iPhone | AirPlay ports | Video RTP port (localhost) |
|------|--------------------------|---------------|----------------------------|
| 1    | Mirror Wall 1 · <Mac>    | 7300–7302     | 5600                       |
| 2    | Mirror Wall 2 · <Mac>    | 7400–7402     | 5602                       |
| n    | Mirror Wall n · <Mac>    | 7200+100n …   | 5598+2n                    |

`<Mac>` is the Mac's name without its owner, shortened to 14 characters (see Slot names in
[details.md](details.md)), so two Macs' slots can be told apart; a slot can be renamed. Android phones
reach a slot on its AirPlay base port + 50 (7350 for slot 1), see [mirror-wall-cast.md](mirror-wall-cast.md).

The Mac's own AirPlay Receiver (port 7000) can stay on; it doesn't conflict.

## Requirements

- macOS 14 or later, Xcode (or the Swift toolchain).
- A `uxplay` build that supports `-vrtp` (UxPlay 1.72 or later). Homebrew has no UxPlay
  formula; `scripts/build-uxplay.sh` builds the exact one releases use (UxPlay at a fixed commit
  with all five patches below) into `build/UxPlay/build/uxplay`, after
  `brew install cmake pkgconf libplist openssl@3 gstreamer`.
  Run from the checkout, the app looks for it in `/opt/homebrew/bin`, `/usr/local/bin` and
  `~/Documents/Claude Code/casting app/UxPlay`, or you can pick it with **File › Choose uxplay…**.
  `scripts/build-app.sh` looks in the same places, or takes `UXPLAY=/path/to/uxplay`.
- For the latency figure in Stats for Nerds, build uxplay with
  `patches/uxplay-latency-report.patch` (`git apply` it in the UxPlay checkout, then rebuild).
  It makes uxplay report one frame's timing a second at `-d 1`, converting the phone's frame
  timestamp with uxplay's clock-sync offset. Unpatched, uxplay only reports latency in its full debug
  mode (which also dumps every packet), and in UxPlay 1.74 that report always reads 0. Everything
  else works without the patch.
- For Smoother Motion, build uxplay with `patches/uxplay-frame-timestamps.patch` too. With
  `-vsync no`, uxplay otherwise forwards frames unstamped, so their RTP timestamps say when they
  reached the Mac rather than when the phone captured them. The patch stamps each frame with the
  phone's capture time (counted from the first frame); the app's `udpsink sync=false` still sends
  every frame on at once. Without the patch, Smoother Motion has nothing to pace frames by and
  shows them as they arrive.
- Build uxplay with `patches/uxplay-quiet-crash.patch` as well. In H.265 mode uxplay sometimes
  crashes as a phone disconnects, and macOS then puts up a "uxplay quit unexpectedly" dialog,
  possibly in front of what OBS is capturing. With the patch a crashing uxplay exits quietly
  (it logs that it crashed); the app starts a fresh one either way.
- And `patches/uxplay-stuck-stop-flag.patch`. An iPhone sometimes flags every frame it sends as
  "video stream is stopping" for minutes while it keeps mirroring; stock uxplay pauses its video
  output on that flag until a normal codec packet comes, so the picture freezes. The patch
  treats 20 such packets within 2 seconds as a running stream and keeps the video going until
  the flag clears. A phone that really stops sends one. It also resumes the video when 10 frames
  arrive more than a second after a stop flag: a locking phone sends a last frame or two at most.
- And `patches/uxplay-video-counts.patch`, which logs once a second (at `-d 1`) how many frames
  and parameter packets arrived from the phone, how many were flagged as stopping, and whether
  uxplay's video output is paused. With the app's own once-a-second counts (frames in, decoded,
  shown) a slot log shows where a frozen picture stops.

## Build and run

```sh
swift test                 # unit tests for RTP parsing and H.264 reassembly
swift run MirrorWall       # run straight from the checkout, using the uxplay on this Mac
scripts/build-app.sh       # build MirrorWall.app (ad-hoc signed unless MIRRORWALL_SIGN_IDENTITY is set) with uxplay and GStreamer inside
scripts/make-dmg.sh        # the same, packed into MirrorWall.dmg for another Mac
```

`scripts/bundle-receiver.py` does the packaging: it copies uxplay, eight GStreamer plugins and
the libraries they load into `MirrorWall.app/Contents/Resources/receiver`, and rewrites their
load paths so they find each other there instead of in Homebrew. Three of the plugins (libav,
playback, autodetect) are there only because uxplay won't start without them. The app runs that
uxplay with GStreamer pointed at those plugins alone. It also copies each bundled library's
licence files into `receiver/licenses`.

### Signing

macOS remembers what an app may do (Screen Recording, Camera…) by its signature. A build signed ad
hoc has a different signature every time, so each update is a new app to macOS: the old entry stays in
System Settings, switched on, but no longer matches. Builds are therefore signed with a certificate
of Mirror Wall's own, the same for every build. Without a paid Apple account it's self-made and free
(macOS doesn't vouch for it, so the first launch still needs **Open Anyway**), and it's made once. The
Developer ID certificate below replaces it when its secrets exist; these stay as the fallback:

1. On a Mac, run `scripts/make-mac-signing-cert.sh`. It writes a folder on the Desktop with the
   certificate (`mirror-wall-signing.p12`, keep a copy somewhere safe) and two text files.
2. Add them as repository secrets (Settings › Secrets and variables › Actions):
   `MAC_SIGNING_P12_BASE64` and `MAC_SIGNING_P12_PASSWORD`. Then delete the two text files.
3. The Release workflow runs `scripts/setup-signing-keychain.sh` to put the certificate in a keychain
   of its own, and `scripts/build-app.sh` signs with it and checks that the signature names the
   certificate. Without the secrets, the build is signed ad hoc as before.

### Developer ID, notarization and the Stage camera

With a paid Apple Developer Program account the builds can be properly signed and notarized by Apple
(no **Open Anyway**), and only such builds can carry the Stage camera, because macOS lets an app add a
camera extension only if it's signed that way. The camera is `Sources/MirrorWallCamera`, a Core Media I/O
camera extension that `scripts/build-app.sh` puts in `Contents/Library/SystemExtensions`; the app
(`Sources/MirrorWall/StageCamera.swift`) asks macOS to turn it on, redraws the Stage at 1280 × 720 while
an app has the camera open and pushes each picture into the camera's sink stream. The extension offers two cameras ("Mirror Wall Stage", 1280 × 720 at 30, and "Mirror Wall Stage (Small)", 640 × 360 at 15, each with its own device and streams), and the app feeds both from one rendering of the Stage. Without the profile
below the app has no camera and its menu item is hidden.

Set up once, on the Mac that holds the key:

1. `scripts/make-developer-id-request.sh` writes a certificate request and its private key to a folder on
   the Desktop. At developer.apple.com › Certificates, make a **Developer ID Application** certificate
   from the request (the account holder can) and download it.
2. Under Identifiers, register an App ID (type App) with the explicit Bundle ID
   `com.justfortonks.mirrorwall` and the **System Extension** capability. Under Profiles, make a
   profile of type **Distribution › Developer ID** for that App ID and the certificate; download it.
3. In App Store Connect › Users and Access › Integrations › App Store Connect API, make a team key with
   the Developer role. Download its `AuthKey_XXXX.p8` (once only) and note the Key ID and the Issuer ID.
4. `scripts/make-developer-id-secrets.sh --certificate … --profile … --notary-key …` writes the secrets
   as text files. Add them as repository secrets: `MAC_DEVELOPER_ID_P12_BASE64`, `MAC_DEVELOPER_ID_P12_PASSWORD`
   (kept apart from the self-made certificate's, so branches that expect that one still build),
   `MAC_PROVISIONING_PROFILE_BASE64`, `MAC_NOTARY_KEY_BASE64`,
   `MAC_NOTARY_KEY_ID` and `MAC_NOTARY_ISSUER_ID`. Then delete the text files.

The Release workflow then signs everything with the hardened runtime, builds the camera in, has Apple
notarize the app and the DMG (`scripts/notarize.sh`; not on pull requests) and staples the results. The
profile expires (a year, or when the certificate does): make a new one, update its secret, and run a
build. Every secret is optional: with fewer, the build falls back (signed but no camera, or not
notarized, or ad hoc). The first build signed by a new identity makes macOS ask for Screen Recording
once more. The camera has to be added from `/Applications`, and macOS asks for approval once (System
Settings › General › Login Items & Extensions › Camera Extensions).

Two things learned from the first runs. Core Media I/O gives stream directions from the Mac's side: the
stream apps watch is direction 1 and the sink Mirror Wall feeds is direction 0 (`StageCameraSink` picks
that one, falling back to the second stream). And a camera approved while Mirror Wall is running isn't
listed for that process until it restarts, so the app offers a restart if it can't see the camera 5
seconds after the extension was activated (once per five minutes). To read the extension's own log on a
Mac: `log show --last 10m --info --predicate 'subsystem == "com.justfortonks.mirrorwall.camera"'`; the
app's side is in `~/Library/Logs/MirrorWall/camera.log` (File › Collect Logs… includes it).

Losing the certificate isn't a disaster: the next one is a new identity, so macOS asks for the
permissions once more. If an app is listed under Screen Recording, switched on, yet still asks, its
entry belongs to an older signature: quit it and run `tccutil reset ScreenCapture com.justfortonks.mirrorwall`.

Each build of MirrorWall.app is numbered by the commits it was built from (0.61, 0.62…), and
Mirror Wall › About Mirror Wall also shows the commit (linked) and when it was built, so two Macs'
copies can be told apart, and what changed in that build. Changes are listed in `CHANGELOG.md`:
add an entry there with any change people will notice; it also starts each release's notes.

## Installing your own build on another Mac

`scripts/make-dmg.sh` builds `MirrorWall.dmg`, a disk image holding the complete app: it carries
its own uxplay and the parts of GStreamer uxplay needs, so the other Mac needs nothing installed
(no Homebrew, no Xcode). Install it the same way as a downloaded release (see the README).

The packaged app runs on the same kind of Mac and macOS version (or later) as the one that built
it: the libraries inside come from that Mac's Homebrew. Built on an Apple Silicon Mac with
macOS 27, it needs Apple Silicon and macOS 27. Releases are built on GitHub's macOS 26 machines,
so they run on macOS 26 or later.
