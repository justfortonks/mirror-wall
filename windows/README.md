# Mirror Wall for Windows

The Windows version of Mirror Wall: the same tile wall of mirrored iPhones and Android phones,
each slot's own window for OBS, an OBS feed per slot (Spout instead of the Mac's Syphon), and a
Stage that arranges phones, windows and cameras into scenes.
It's a separate app from the Mac one, written in C# with WPF, and it uses the same receiver
(UxPlay with Mirror Wall's patches) built for Windows. Its menus, buttons and wording match the
Mac's (see the [README](../README.md) for using it); what differs is listed under
[Not on Windows](#not-on-windows).

## Install

**[Download MirrorWall-Setup.exe](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWall-Setup.exe)**
(the newest release; all of them are on the [Releases](https://github.com/justfortonks/mirror-wall/releases)
page) and run it. Test builds from pull requests are on the Actions tab: open a **Windows** run
and download **MirrorWall-Setup** from the bottom of the page.

1. Windows SmartScreen may say it protected your PC, because the installer isn't signed. Click
   **More info**, then **Run anyway**. This is needed once per installer.
2. The installer asks for administrator rights to add Windows Firewall rules that let iPhones
   reach the receiver, and Android phones reach Mirror Wall (TCP 7350, 7450, ... 8050). They
   cover every network type, so the PC's network can stay **Public**. On Public networks they
   only let in devices on the PC's own subnet (the same Wi-Fi); untick **Also allow phones on
   Public networks** in the installer to limit Mirror Wall to Private and work networks.
3. The installer also clears any Block rule Windows made for Mirror Wall when someone cancelled
   its "Allow access?" prompt. A PC whose firewall is run by an organization (Intune or Group
   Policy) may ignore rules added on the PC; there, IT has to allow Mirror Wall.

Then on the iPhone: Control Center › Screen Mirroring › **Mirror Wall 1 · &lt;PC name&gt;**.

To update, choose Help › **Check for Update…** (it's also in the notification area icon's menu): it
downloads the newest release, checks it, runs the installer and reopens Mirror Wall. File › Settings ›
General › Updates can switch it to Beta, which lists every test build on offer as well.

## Android phones

Android phones (Android 10 or newer) share their screens with the **Mirror Wall Cast** app (see
the main README), the same app that works with the Mac. Open it, tap a slot, and allow Android's
"Start recording or casting?" prompt. The phone gets a tile like an iPhone, with its own window,
Spout feed, recording, screenshots and Stats for Nerds; iPhones and Android phones can share at
once in different slots. A slot busy with one phone turns the other away, and drops out of the
app's list until it's free.

- Each running slot listens for Android phones on its own port (7350 for slot 1, 7450 for slot 2,
  ...) and lists itself on the network (`_mirrorwall._tcp`, with Windows' own mDNS, which needs
  Windows 10 1809 or newer). The phone and the PC must be on the same network with multicast
  allowed for the list; otherwise type the PC's address in the app.
- While an Android phone has a slot, the slot's uxplay is stopped, so iPhones don't list it. When
  the phone leaves, the slot shows Disconnected and starts a fresh uxplay, as after an iPhone.
- The allow-list in Settings › Phones covers Android phones too: one turned away shows up there to
  tick. With Settings › Phones › Android phones › **Require pairing** on, each Android phone pairs once
  (a QR code and a six-digit code, shown in a window) and being paired is what lets it in instead.
- A slot's ⋯ menu › Connection › **Android Address…** shows a QR code and the address to type for
  phones that can't find the slot (guest Wi-Fi, say); empty slots on the wall show the code too
  (Settings › Phones › Android phones › Show a QR code on empty slots turns that off).
- Each phone's own log is saved next to the slots' logs (the last paragraph of this guide).
- The protocol is in [docs/mirror-wall-cast.md](../docs/mirror-wall-cast.md); the Windows tests
  (`CastProtocolTests`) hold its messages exactly as the first version sent them.

## OBS

Each slot can feed OBS two ways:

- **Its own window.** Click the arrow at a tile's top right. Add a **Window Capture** source in
  OBS and pick `[MirrorWall.exe]: MacMirror-<phone>`. Set its Capture Method to **Windows 10
  (1903 and up)**.
- **Spout**, which works with Mirror Wall minimized. Tick **Send to OBS (Spout)** in the tile's
  ⋯ menu. If the Spout2 plugin is missing, Mirror Wall offers to install the included copy when
  you turn on a feed. It needs OBS 33 or later. Close OBS, click **Install Plugin**, then reopen
  OBS, add a **Spout2 Capture** source and pick `MacMirror-<phone>`. While no phone is mirroring,
  the feed shows the slot's standby picture. To send every slot, including ones added later,
  tick **Send every slot to OBS (Spout)** in File › Settings › Saving & OBS › OBS feeds; a slot's ⋯
  menu can still turn its own feed off or on.

- **Any window.** File › Send a Window to OBS (Spout)… sends any window, such as Remote Desktop or a
  browser, to OBS as a Spout feed named `[Mirror Wall] <window name>`. Pick it in Mirror Wall's own
  window list (a picture of each open window) and add a **Spout2 Capture** source in OBS. Windows
  Sent to OBS (File menu, or File › Settings › Saving & OBS › Any window) lists each feed with its
  status; what happened is in `window-feeds.log`. Keep the window open, not minimized: Windows sends
  no pictures for a minimized one. These feeds end when Mirror Wall quits.

Slots' own windows that were open when Mirror Wall quit stay closed next time, unless **Reopen
slots' own windows** is ticked in File › Settings › General › When Mirror Wall starts.

Right-click an empty part of the wall to add a slot.

## The Stage

**Show Stage** (View menu, the wall's **Open Stage** button, or the notification area icon) opens one window,
titled `MacMirror-Stage`, with every phone that's on it, and any windows and cameras added with
**Add**, arranged by one of the layouts or freely. Move the mouse over it for the control bar:
scenes (setups to switch between; Done keeps one as it is, Edit changes it), a chip per picture
(long titles are cut short, with the full name on hover), Add, Layout, Edit, bezels, record and more.
Windows are chosen from Mirror Wall's own window list (`WindowPickerWindow`, `WindowCatalog`) and
cameras from Windows' camera list; both only run while the Stage is open. A window is remembered by
its program and title (`WindowMatcher` in `MirrorCore`, tested) and found again at the next launch,
and again if it's closed and reopened; a minimized window says so on its picture. A window's picture
shows no mouse pointer unless **Show Mouse Pointer** is ticked in its menu (it resets when Mirror Wall
restarts). The Stage's rules (layouts, scenes, free placement) are in
`MirrorCore` (`StageModel`), so they're tested without a screen; `StageController`,
`StageSources`, `StageWindow` and `StageControls` are the Windows parts, and `WindowFeeds` is
Send a Window to OBS.

**Scenes › Export Scenes…** and **Import Scenes…** move scenes to another PC or a Mac ([what's in the file](../docs/scene-presets.md)).

Name a Stage camera from its chip or **Add › Camera › Rename**. Its name appears in every scene and in the camera menus.

## How it's built

Releases come from `.github/workflows/release.yml` (Actions › **Release** › Run workflow, with
Publish ticked), which builds the Mac DMG, the Android APK and, through this workflow, the installer,
and attaches them to one release. With **Beta** ticked too, it publishes only the Mac and Windows
builds, as a test build for the Beta update channel. The installer is unsigned (unlike the Mac
app, nothing here depends on a signature), so SmartScreen may warn on a first download.

`.github/workflows/windows.yml` runs on every change under `windows/` or `patches/`:

1. **receiver**: builds uxplay in MSYS2 (UCRT64) with the patches in `patches/` and
   `windows/receiver/uxplay-windows.patch`, then packages it with the GStreamer plugins and the
   libraries it needs (`windows/receiver/build-uxplay.sh`), and starts two receivers to check they
   come up (`smoke-test.ps1`).
2. **app**: runs the stream logic's tests, builds `MirrorSpout.dll` (Spout2's SpoutDX, wrapped in
   `windows/MirrorSpout`), publishes the app with .NET's runtime included, puts the receiver in
   its `receiver` folder, and makes `MirrorWall-Setup.exe` with Inno Setup. Before making setup,
   it checks the Spout2 plugin installer's SHA-256 and puts the installer, licence and pinned
   source zip in `windows/dist/MirrorWall/obs-spout2-plugin/`. It runs the plugin installer
   from the installed app and checks for `win-spout.dll` alongside the firewall checks.

Local builds without that installer offer **Get the Plugin** when a Spout feed is turned on and
the plugin is missing. This opens the [plugin's download page](https://github.com/Off-World-Live/obs-spout2-plugin/releases/latest).

The app decodes and records with the FFmpeg libraries that come with the receiver. Decoding goes to
the PC's graphics card through FFmpeg's Direct3D 11 video decoding (`VideoDecoder.cs`): the card decodes,
the picture is copied back to memory and turned into BGRA as before, since the tile, the OBS feed and the
recording all take BGRA pixels. Where the card has no decoder for a stream, FFmpeg decodes it on the
processor, and a card that stops mid-stream is replaced by a processor decoder caught up on the frames
since the last keyframe (`HardwareDecodeWatch` and `FrameReplay` in `MirrorCore` decide when). If those
frames weren't all kept, the slot shows **Picture stuck** until the next keyframe. The slot's log says
which decoder is in use. Stats for Nerds has a **Decoder** row. Turn off **Decode video on the GPU** in
Settings › General › Video to decode on the processor alone. Builds are numbered 0.&lt;commit count&gt;,
like the Mac's; Help › About shows the commit and date.

Recording probes the H.264 encoder with a picture at the file's size before it opens the MP4. It
tries Media Foundation on the graphics card, Intel Quick Sync, NVIDIA NVENC and AMD AMF, then Media
Foundation on the processor and libx264. The slot's log names the encoder for each file and gives
the reasons if it had to use the processor. If an encoder stops working mid-file, the recorder
finishes the file and tries another encoder after two seconds. Recordings are fragmented MP4 with
keyframes about two seconds apart while pictures are arriving. Each slot's recorder holds up to 30
queued pictures and 160 MiB of pixel buffers, with room for at least three large pictures. If the
encoder falls behind, the slot's log counts the pictures left out. When you stop recording or quit,
the recorder gives queued pictures up to ten seconds to finish, then skips to the newest queued
picture and gives the file up to five more seconds to finish.

| Folder | What |
|--------|------|
| `MirrorCore` | Stream logic shared with the tests: RTP, reassembling frames, timing, receiver output, slot settings, Mirror Wall Cast messages |
| `MirrorCore.Tests` | Its tests (`dotnet test windows/MirrorCore.Tests`, runs on any OS) |
| `MirrorWall.WpfTests` | Settings change regression with real WPF (`dotnet test windows/MirrorWall.WpfTests`, runs on Windows) |
| `MirrorWall.DecoderTests` | The decoder and MP4 writer against real FFmpeg 9 libraries (`MIRRORWALL_FFMPEG_DIR=<FFmpeg library folder> dotnet test windows/MirrorWall.DecoderTests`). CI uses the receiver's FFmpeg. On a Mac with Homebrew FFmpeg 9, use `/opt/homebrew/opt/ffmpeg/lib`. On Windows, this suite also opens Presenter View and Beta Notes in WPF with temporary settings. |
| `MirrorWall` | The app (WPF). Builds on Linux or a Mac for checking, runs only on Windows |
| `MirrorSpout` | The Spout sender DLL |
| `receiver` | uxplay's Windows build and its Windows patch |
| `installer` | The Inno Setup script |

Settings are in `%APPDATA%\Mirror Wall\settings.json`. Logs (`slot-N.log`, `phone-<name>-<id>.log`
for Android phones' own logs, `window-feeds.log`, and `crash.log` if something went wrong) are in
`%LOCALAPPDATA%\Mirror Wall\Logs` (Help › Open Logs Folder), with a month of older slot logs in its
`History` folder. Help › **Collect Logs…** zips them all, and the last week of older ones, into one
file on the Desktop, ready to attach to a message.

## Not on Windows

These are about the Mac's own parts, so they have no Windows version: Direct Connection (for guest
Wi-Fi), "Picture stuck" detection, and HEVC recordings (Windows recordings are H.264, in 2-second
pieces). The OBS feed is Spout, not Syphon.
