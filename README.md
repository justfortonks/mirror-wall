# Mirror Wall

View up to eight iPhone and Android phone screens together on a Mac or Windows PC. Keep them in a tiled wall, focus on one phone, or open individual screens in separate windows.

iPhones connect through built-in AirPlay Screen Mirroring. Android phones use the Mirror Wall Cast companion app. Mirror Wall supports screenshots and video recording; it does not control phones or capture audio.

## Download

| Platform | Download | Requirements |
|---|---|---|
| macOS | [MirrorWall.dmg](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWall.dmg) | Apple Silicon, macOS 26 or later |
| Windows | [MirrorWall-Setup.exe](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWall-Setup.exe) | Windows 10 version 1809 or later, or Windows 11; x64 build |
| Android (Mirror Wall Cast) | [MirrorWallCast.apk](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWallCast.apk) | Android 10 or later |

These requirements apply to the packaged releases.

**Mac:** Open the DMG and drag Mirror Wall to Applications. The app is signed with Mirror Wall's Developer ID certificate and notarized by Apple, so it opens normally. (A build made without those secrets, such as a fork's, is signed with a self-made certificate or ad hoc and needs System Settings → Privacy & Security → **Open Anyway**.) Allow local-network access when prompted.

**Windows:** Run the installer. It is unsigned, so SmartScreen may show a warning. Installation requires administrator access to add firewall rules. It works on Private and Public networks. See the [Windows guide](windows/README.md) for details.

**Updating:** Mirror Wall › Check for Update… on a Mac, or Help › Check for Update… on Windows (also in the menu bar or notification area icon's menu), downloads the newest release, installs it and reopens Mirror Wall. It only checks when you ask. Settings › General › Updates can switch it to Beta, which lists every test build on offer (published as pre-releases) and the newest release, to install whichever you choose. A beta shows its test checklist on first open if the list is new. Actions › Beta builds withdraws a test build from that list or offers it again. A Mac doesn't need Open Anyway again for an update installed this way; Windows asks once to let the installer make changes.

## Connect your phones

Keep the computer and phones on the same local network, with device-to-device communication allowed.

### iPhone

1. Open Mirror Wall.
2. On the iPhone, open **Control Center → Screen Mirroring**.
3. Choose an available Mirror Wall slot.
4. Repeat with a different slot for each phone.

Nothing needs to be installed on the iPhone.

**Guest Wi-Fi (Mac only):** If the iPhone and the Mac can’t see each other on the network, turn on **Direct Connection** in the slot’s **⋯** menu → **Connection**. The iPhone then reaches that slot over the direct link AirDrop uses, and each iPhone asks once for the PIN shown on the slot (change it under **Settings › Phones › Direct connection**). It needs Wi-Fi and Bluetooth on, and AirPlay Receiver turned on in System Settings.

### Android

Requires Android 10 or later.

1. Install [MirrorWallCast.apk](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWallCast.apk) from the latest release (allow installing from your browser or file manager when asked), or deploy it with your device management.
2. Open the app and choose an available slot.
3. Approve Android’s screen-sharing prompt.

If no slots appear (guest Wi-Fi, or a network that blocks device discovery), connect by address: in Mirror Wall, open the slot’s **⋯** menu → **Connection** → **Android Address…**, then tap **Scan QR code** in the Android app, or type the address shown under the code. Empty slots on the wall show the same QR code themselves; **Settings › Phones › Android phones › Show a QR code on empty slots** turns that off. Slot 1 uses port `7350`, slot 2 uses `7450`, and each following slot adds `100`.

**Pairing (optional):** Turn on **Settings › Phones › Android phones › Require pairing** and each Android phone pairs once: Mirror Wall shows a QR code (with a six-digit code to type instead) for the phone to scan in Mirror Wall Cast. After that the phone connects on its own, each side checks the other on every connection, and the picture is encrypted. Pairing is off by default and is set on the computer only.

Releases of Mirror Wall Cast are signed with Mirror Wall’s own key, so each new version installs over the last one; the Android workflow also builds an `.aab` for deploying through managed Google Play. Builds before 0.201 were signed with a public test key, and Android won’t update across keys, so uninstall one of those once before installing a newer build. Test builds between releases are under the **MirrorWallCast** artifact of an [Android workflow run](https://github.com/justfortonks/mirror-wall/actions/workflows/android.yml) (needs a GitHub sign-in; artifacts expire after 90 days).

If sharing stops unexpectedly, **Send Log to Computer** in the app (under **Troubleshooting**) saves the phone’s log next to the computer’s own logs; see **Troubleshooting** below.

iPhones and Android phones can share the wall at the same time, with one phone per slot.

## Using Mirror Wall

- **The wall:** Phones that are mirroring are sized so they all fit the window. Slots with no phone wait in a narrow **Free slots** column beside them, with their Android QR code, and move onto the wall when a phone connects (**Settings › Wall & Stage › Wall › Keep empty slots in the wall** keeps them in place). The strip along the top counts phones by state (green live, yellow connecting or screen off, orange disconnected, red a problem, a gray ring waiting) and has **Record All**, **Screenshot All** and **Open Stage**. A recording phone gets a red outline and a REC timer on the wall only.
- **Add a slot:** Click **Add Slot** or right-click an empty area of the wall. The app starts with two slots and supports up to eight.
- **Focus on one phone:** Double-click its picture; double-click again to return to the wall.
- **Open a separate window:** Click the arrow on a tile or choose **Open in Own Window** from its **⋯** menu. Adjust sizing under **View → Own Window Size**. The arrow shows when the mouse is over the picture.
- **Stage window (Mac and Windows):** Click **Open Stage** on the wall, or choose **View → Show Stage** (or **Show Stage** from the menu bar / notification area icon), for one window with the phones you put on it at their true relative size, ready to share in Teams, Zoom or OBS (it's listed as **MacMirror-Stage** on both). Pick **Side by Side**, **Stacked** or **Grid** under **View → Stage Layout** or by right-clicking the Stage. To leave a phone off the Stage, untick **Show on Stage** in its **⋯** menu, or use **Phones on Stage** in the View menu or the Stage's right-click menu. **Settings › Wall & Stage › Stage** chooses which phones the Stage shows (none until you add them, every phone that connects, or the ones you chose last time), and **Settings › General › When Mirror Wall starts › Open to the Stage instead of the wall** opens it at launch.
- **Stage layouts, windows and a camera (Mac and Windows):** Move the mouse over the Stage and its controls fade in down the left side, stacked in sections (Scenes, On the Stage, Arrange, Phones); use **Add** to put a window (**Mac Window…** on the Mac, **Window…** on Windows, picked from Mirror Wall's own list of open windows, with a picture of each) or a **Camera** next to the phones. **Side by Side** then lines them up; for exact placement choose **Layout → Free**, drag a picture to move it and a corner to resize it, then **Scenes → Make a Scene of This Setup…** to keep it. **Edit** and **Done** are the one control for arranging: press **Edit** to change a scene, and **Done** keeps its arrangement until you press **Edit** again. With several scenes, a button per scene in the controls switches between them. The gear menu sets a **Background** (a color, a built-in picture, or your own picture, for all scenes or just one) and opens the **Presenter View**. Click a chip in the controls to show or hide that picture (long window titles are cut short; hover for the full name), use **Rename…** in its menu to give a window or camera a short name, and **Rotate Right** for a camera on its side. This is enough to stand in for OBS when you only arrange pictures and show them on a second screen or in a Teams or Zoom share.
- **Standby (Mac and Windows):** **Standby** at the top of the Stage's controls, in the View menu (⇧⌘1 or Ctrl+Shift+1) or on a Stream Deck key covers the whole Stage with a standby screen, and **End Standby** brings back exactly what was there. Choosing a scene during standby picks what comes back without ending it. Under **Standby Screen** in the gear menu, **Plain Black** and **Built-In** show “We'll be right back.” **Picture…** shows your own picture by itself. Standby stays on if Mirror Wall restarts. It covers the Stage only: slots' own windows, OBS feeds and recordings carry on.
- **Presenter View (Mac and Windows):** Tick **Presenter View** in the gear or View menu to move the Stage's controls into a window of their own, kept out of screen sharing where the system allows it. It shows the scene that's on now and the next one (click it to switch), and for every scene whether its phones, windows and cameras are ready; hover over a warning to see what's missing. Close it to put the controls back on the Stage.
- **Windows on the Stage:** Mirror Wall remembers each window by its app and title and finds it again at the next launch (a browser window whose tab changed is still found if it's that browser's only window; when it can't find one, its place offers **Choose Window…**). A window's picture shows no mouse pointer unless you tick **Show Mouse Pointer** in its menu on the Stage (it resets when Mirror Wall restarts). A minimized window's picture stops, because the system draws nothing for it, so it says to restore it. Cameras and window captures only run while the Stage is open. On the Mac, listing windows needs Screen Recording access, which macOS asks for once. Mac releases are signed with Mirror Wall's Developer ID certificate, so macOS keeps that access across updates (the first update to a build signed this way asks once more). Without it, **Use macOS's Picker…** still works but can't bring a window back.
- **Settings:** **Mirror Wall › Settings…** on a Mac, **File › Settings…** on Windows, or the **Settings** button on the wall. Four tabs: **General** (how Mirror Wall starts and runs, alerts, updates), **Wall & Stage** (empty slots, phones on the Stage, standby picture, bezels), **Phones** (who can mirror, Android QR codes and pairing, Direct Connection on the Mac, phone names) and **Saving & OBS** (save folders, OBS feeds, any window).
- **Take a screenshot or record:** Use the camera and record buttons, **Record All** and **Screenshot All**, or the tile’s menu. Files go to `Documents/MirrorWall/Screenshots` and `Documents/MirrorWall/Recordings` by default; change these in **Settings › Saving & OBS › Save to**. The wall's **Saved Files** button opens these folders and the logs.
- **Customize a slot:** Rename it or choose a standby picture from the **⋯** menu; its **Troubleshooting** submenu shows the log and restarts the receiver.
- **Bezels:** Draw a phone-shaped bezel around every phone from **Settings › Wall & Stage › Bezels**, or around one slot from its **⋯** menu → **Bezel** → **On the Wall and Own Window**. **Bezel** → **In the OBS Feed** sends OBS the framed phone, with see-through corners, whether or not the wall shows it. Recordings and screenshots stay unframed. A Zebra HC50, white Honeywell CT37 or Spectralink Versity 95/96 or 97 gets a photo of its own front; other Android phones a plain frame.
- **Menu bar or tray icon:** Lists every slot and its status. While it's shown, closing the wall leaves Mirror Wall running; quit from the icon's menu. Turn it off in Settings.
- **Staying awake:** The computer and its screen stay awake while a phone is mirroring or a slot is recording. Turn this off in Settings.
- **Adjust the picture:** The View menu includes frame-rate limits, **Smoother Motion**, **Sharper Picture (H.265)**, and **Stats for Nerds**.

Recordings contain video only. A reconnection starts a new recording file; rotating the phone doesn't.

For how each feature behaves in detail, see [Mirror Wall in detail](docs/details.md).

## Control Mirror Wall from a Stream Deck

In **Settings › Wall & Stage › Stream Deck**, turn on **Enable Stream Deck Support**. Mirror Wall
offers to install its included plugin for Stream Deck 7.1 or later. The
[separate plugin download](https://github.com/justfortonks/mirror-wall/releases/latest/download/MirrorWall.streamDeckPlugin)
is also available. Add **Mirror Wall › Scene** to a key and pick one of your Stage scenes.
The key opens the Stage if needed and lights up while that scene is showing.

Add a **Record** or **Screenshot** key and choose one phone or **All phones**. Record lights
up while any selected phone is recording and can wait for a phone to connect. Screenshot
shows a check mark when the files are saved.

Add a **Standby** key to cover the Stage with the standby screen and bring it back. It lights up
during standby.

To build the plugin from source, use Node.js 24 and run `npm ci && npm run pack` in
`stream-deck/`. The installer is at `stream-deck/dist/MirrorWall.streamDeckPlugin`.

## Optional OBS output

Each slot can publish video directly through **Syphon on macOS** or **Spout on Windows**, without opening a separate window.

Enable **Send to OBS** in the tile’s menu. In OBS, add a **Syphon Client** source on Mac or a **Spout2 Capture** source on Windows. On Windows, Mirror Wall offers to install the included Spout2 plugin when you turn on a feed and the plugin is missing. The included plugin needs OBS 33 or later. Close OBS before installing it.

**File → Send a Window to OBS (Syphon)…** on the Mac, or **File → Send a Window to OBS (Spout)…** on Windows, sends any window, such as Screen Sharing, Remote Desktop or a browser, the same way: pick it in Mirror Wall’s own window list (on the Mac, macOS’s own picker is also offered) and it appears in OBS as **[Mirror Wall] <window name>**. **Windows Sent to OBS** lists each feed with its status, a rename field and a Stop button. Keep the window open (it can be behind other windows); a minimized window stops drawing. These feeds end when Mirror Wall quits.

## Troubleshooting

- **Logs:** Each slot writes its own log. **Open Logs Folder** (File menu on a Mac, Help menu on Windows, and the wall's **Saved Files** button) opens the folder: `~/Library/Logs/MirrorWall` on a Mac, `%LOCALAPPDATA%\Mirror Wall\Logs` on Windows. A slot's **⋯** menu → **Troubleshooting** → **Show Log** shows its log, and **Restart Receiver** starts a fresh one.
- **Android phone logs:** Mirror Wall Cast sends its recent log to the computer each time it connects and just before sharing ends, and **Send Log to Computer** in the app does it on demand. They are saved beside the slot logs as `phone-<name>-<id>.log`.
- **Collect Logs…:** (File menu on a Mac, Help menu on Windows, and each slot's **Troubleshooting** menu) zips every log, the phones' included, and the last week of older ones into one file on the Desktop, ready to attach to a message.

## Limitations

- No remote control, audio, or USB mirroring.
- **Mac only:** Direct Connection, “picture stuck” detection, and HEVC recordings (Windows recordings are H.264). **Syphon** is the Mac's OBS feed and **Spout** is Windows'.
- Protected content may appear black or be unavailable.
- iOS ends Screen Mirroring about a minute after the iPhone's screen turns off, and only the phone can start it again. To keep an iPhone on the wall, set **Settings → Display & Brightness → Auto-Lock** to **Never** and keep it charging. Otherwise, reconnect from Screen Mirroring.
- On Android 15 QPR1 and later, Android ends screen sharing when the phone locks, and an app can't prevent that. A phone that locks the moment its screen turns off stops sharing then, and sharing has to be started again on the phone. Mirror Wall Cast keeps the screen on while sharing by default, and a longer auto-lock delay on the phone helps.
- Performance depends on the network, computer, phone, and number of active streams. Selecting 60 fps requests a maximum, not a guaranteed frame rate.
- Smoother Motion adds some delay; higher picture quality can increase bandwidth and processing requirements.

## Development

The macOS app uses SwiftUI/AppKit, the Windows app uses C#/WPF, and Mirror Wall Cast uses Kotlin. iPhone mirroring uses [UxPlay](https://github.com/FDH2/UxPlay) with GStreamer; Android uses the [Mirror Wall Cast protocol](docs/mirror-wall-cast.md).

Build and test configuration:

- [Building the Mac app](docs/building-mac.md): how it works, the UxPlay patches, and the build scripts
- [macOS release workflow](.github/workflows/release.yml) and [build scripts](scripts/)
- [Windows development guide](windows/README.md)
- [Android build workflow](.github/workflows/android.yml)

Add an entry to [CHANGELOG.md](CHANGELOG.md) for any change people will notice; the About box and each release's notes come from it.

To publish a release, open **Actions → Release → Run workflow** with **Publish** ticked. It builds the Mac DMG, the Windows installer and the Android APK on GitHub's machines and publishes them as release `v0.<build number>`, with the exact UxPlay source attached. Tick **Beta** as well to publish a test build of the branch you picked (Mac and Windows only) as a pre-release for the Beta update channel, named `v0.<build number>-beta.<run number>`. Before publishing with **Beta** ticked, replace the bullets in [BETA_NOTES.md](BETA_NOTES.md) with what testers should try in this build. The Mac build is signed with a Developer ID certificate and notarized by Apple when the repository has the `MAC_DEVELOPER_ID_*` and `MAC_NOTARY_*` secrets ([how it's made](docs/building-mac.md#developer-id-and-notarization)); with only the `MAC_SIGNING_P12_*` secrets it is signed with a self-made certificate, so macOS still keeps its permissions across updates ([how it's made](docs/building-mac.md#signing)); the Windows installer is unsigned.

## License

Mirror Wall is licensed under [GNU GPL v3](LICENSE). See [Third-party notices](THIRD_PARTY_NOTICES.md) for bundled components and source information.

Mirror Wall is not affiliated with Apple. AirPlay and iPhone are Apple trademarks.
