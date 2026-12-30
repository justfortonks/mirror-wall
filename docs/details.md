# Mirror Wall in detail

The longer notes on how each Mac feature behaves, and on the Android app. The
[README](../README.md) has the short version, for the Mac and Windows; [building-mac.md](building-mac.md)
covers building, and the [Windows guide](../windows/README.md) covers what is particular to that app
(its menus and wording match the Mac's, apart from Syphon/Spout and the Mac-only items noted below).

## Using it (Mac)

- Double-click a tile (or use its ⋯ menu) to show only that phone; do it again to go back.
- **The wall:** a strip along the top counts the phones by state (live, connecting, screen off,
  disconnected, with a problem, waiting, recording) and has Record All, Screenshot All and Open
  Stage. Phones that are mirroring are sized so every tile fits the window; slots with no phone wait in
  a narrow Free slots column beside them, with their Android QR code, and move onto the wall when a phone
  connects. Settings › Wall & Stage › Wall › Keep empty slots in the wall keeps every slot in place.
  The wall is always dark, like the Stage.
- Right-click an empty part of the wall to add a slot (or use Add Slot in the toolbar).
- **Own window (for OBS):** the arrow button in the top right corner of a tile's picture (it points back in while the window is open),
  or the ⋯ menu's **Open in Own Window**, puts that phone in a window of
  its own that shows only the picture, sized to the phone's shape. The tile keeps showing it too.
  Their size is set in View › Own Window Size (or the window's own right-click menu), so an
  OBS layout never shifts: Small, Medium or Large, or Custom, where each window keeps a size of
  its own. The presets show phones at their real relative sizes: an iPhone 17 Pro Max's window is
  600, 800 or 1000 points along its longer side, and a smaller phone's is smaller in proportion to
  its screen (an iPhone SE's about two-thirds as tall). A model the app doesn't know gets the full
  size. With Custom, untick
  Lock Custom Size, drag the windows to the sizes you want (each slot's is remembered), then tick
  it again. A window always takes its phone's shape, so it turns wide if the phone rotates.
  The window is titled `MacMirror-<phone name>` (the slot's name until a phone has connected),
  and keeps that title after the phone disconnects, so an OBS Window Capture source finds it
  again. If two phones have the same name, the slot number is added (`MacMirror-iPhone-2`); giving
  each phone its own name avoids that (an iPhone's is under its Settings › General › About › Name). The window's buttons appear
  when the pointer is over it. Open windows stay closed when the app next starts, unless
  Settings › General › When Mirror Wall starts › Reopen slots' own windows is on; then they come back where they were. OBS captures the window even behind other windows. It can't capture a minimized
  window, so these windows have no minimize button; leave them behind other windows instead.
- **Send to OBS (Syphon):** a tile's ⋯ menu can also send that slot's picture straight to OBS,
  remembered per slot. Settings › Saving & OBS › Send every slot to OBS turns it on for every slot, including
  ones added later; a slot's menu can still turn its own off. In OBS add a **Syphon Client** source and pick `[Mirror Wall] MacMirror-<phone
  name>` (the same name as the slot's own window). It gets every frame directly at the stream's
  full size, with no window needing to be open, even with Mirror Wall minimized. While the phone
  is away it shows the slot's standby picture, sized like the phone's picture. The tile shows a small broadcast icon while it's on. Window capture works as before; use
  whichever suits a scene. Needs the app built with Syphon (`scripts/build-syphon.sh`, which needs
  Xcode's Metal Toolchain: `xcodebuild -downloadComponent MetalToolchain`); without it the menu
  item doesn't appear.
- **Send a window to OBS (Mac):** File › Send a Window to OBS (Syphon)… (also in the menu bar
  icon's menu and the wall's right-click menu) opens Mirror Wall's own window list (see below), or
  macOS's own window picker; the window you
  choose goes to OBS as a Syphon feed named `[Mirror Wall] <app> – <window title>`, the same way a
  slot's feed does, with no phone frame. macOS's picker is the permission, so nothing needs
  turning on in System Settings for it; Mirror Wall's list needs Screen Recording access (below). Windows Sent to OBS (File menu, or Settings › Saving & OBS › Any window) lists each
  feed with a preview, its status (Live and frames a second, "the window isn't changing", or no
  picture for some seconds), the window's size and whether macOS has it on screen, a Name in OBS
  field (renaming loses an OBS source set to the old name), Show mouse pointer, and Stop
  Sending. A feed follows its window as it's resized. When the window is closed the feed shows
  Stopped; Pick the Window Again… restarts it under the same name. Feeds aren't remembered
  across launches. macOS doesn't draw a minimized, hidden or other-desktop window, so a
  minimized window's feed stops getting pictures (the status and "not on screen" say so): keep
  it open, behind other windows or on another screen. What each feed's pictures did is logged
  in `~/Library/Logs/MirrorWall/window-feeds.log`.
- **Window list and remembered Stage windows (Mac):** Add › Mac Window… on the Stage, and Send a
  Window to OBS, open Mirror Wall's own list of open windows (`MacWindowPicker.swift`), each with a
  picture, its app and its title, and a search box. The Stage remembers each window by its app (bundle
  ID) and title, and looks for it again each time it opens and every couple of seconds after (and
  again if the window is closed and reopened). The match (`WindowMatcher` in `MirrorCore`, tested) is
  the same title, then the same title but for a count or unsaved mark, then one title inside the
  other, then shared words; an app's only open window is taken even if its title changed, unless two
  remembered windows want it. Listing windows, their titles and pictures needs Screen Recording access:
  the list shows a button for it when it's missing, and macOS's own picker (button at the bottom)
  still works without it, though a window chosen there can only be found again once access is given.
  Releases are signed with Mirror Wall's Developer ID certificate, so macOS keeps that access across updates (a build signed ad hoc, such as `scripts/build-app.sh` without the certificate, is a new app to macOS each time and asks again). A window macOS isn't
  drawing (minimized, hidden or on another desktop) shows "Minimized or hidden. Restore it to update."
  on its picture and a warning on its chip. A window's picture has no mouse pointer unless Show Mouse
  Pointer is ticked in its menu on the Stage (it resets when Mirror Wall restarts). The Windows app is
  the same: `WindowPickerWindow.cs`.
- **Scene files:** Scenes › Export Scenes… and Import Scenes… move a set of scenes between computers, Mac or Windows. What the file holds and leaves out is in [scene-presets.md](scene-presets.md).
- **Stage camera names:** use a camera chip's Rename… or Add › Camera › Rename to give a camera a name across scenes. On Mac, a unique USB serial number lets the name follow the camera between ports.
- **Slot names:** new slots are named "Mirror Wall 1 · MacBook Air": the Mac's name without its
  owner, shortened to 14 characters at a word, so two Macs' slots can be told apart on the phone
  while staying distinct from the Mac's own AirPlay receiver (which uses the Mac's full name).
  Slots still on a name an earlier version gave them take the new one. Rename (⋯ menu) sets any name up to 30 characters, and
  restarts that slot; Use the Mac's Name goes back to the default.
- **Standby picture:** what a slot shows while no phone is mirroring: the waiting message
  (default), blank black, or an image of your choice, scaled to fit with black bars if its shape
  differs (a copy is kept in `~/Library/Application Support/Mirror Wall/Standby`). Settings sets it
  for all slots; a slot's ⋯ › Standby Picture can give that slot its own. It shows in the slot's
  own window and in its tile, whose footer still gives the status.
- **Record button:** the circle button in a tile's footer starts and stops that slot's
  recording, the same as ⋯ › Start Recording.
- **Screenshots:** the camera button in a tile's footer (or ⋯ › Take Screenshot, or File ›
  Screenshot All) saves the picture at the stream's full size as a PNG in
  `~/Documents/MirrorWall/Screenshots`.
- **Settings** (the Settings button in the toolbar, or Mirror Wall › Settings…), in four tabs, each
  section with a one-line note and the rest behind "More about this…":
  - *General:* When Mirror Wall starts (Open to the Stage instead of the wall; Reopen slots' own
    windows), While it's running (keep the Mac and its screen awake; show Mirror Wall in the menu
    bar), Alerts (the Dock icon bounces when a mirroring phone drops, until Mirror Wall is clicked)
    and Updates (Stable or Beta).
  - *Wall & Stage:* Wall (Keep empty slots in the wall), Stage (which phones the Stage shows without
    a scene), Standby picture and Bezels.
  - *Phones:* Who can mirror: off by default, so any phone on the network can mirror. Turned on, only
    the ticked phones can (uxplay's `-restrict` and `-allow`). Phones are listed once they've
    mirrored to this Mac. Changing it restarts the slots. Android phones: Show a QR code on empty
    slots, and Require pairing with the list of paired phones. Direct connection (iPhone): the PIN.
    Phone names: the online lookup.
  - *Saving & OBS:* Save to: the folders for recordings and screenshots (Documents › MirrorWall ›
    Recordings and Screenshots by default; a chosen folder that can't be reached, such as an unplugged
    drive, falls back to the default, and Settings says so), OBS feeds (Send every slot to OBS) and
    Any window (Send a Window to OBS).
- **Direct Connection (Mac only):** a slot's ⋯ menu › Connection › Direct Connection offers that slot
  to iPhones over the direct iPhone-to-Mac link AirDrop uses (uxplay's `-p2p`, which it only allows
  with `-pin`), for Wi-Fi that stops devices seeing each other (guest Wi-Fi). The phone and the Mac
  keep their own internet connection. It needs Wi-Fi and Bluetooth on and AirPlay Receiver turned on in
  System Settings; while that is off, Settings › Phones says so, and the slot offers the direct link
  once it's on. Each iPhone asks once per slot for the PIN (0001–9999 in Settings › Phones › Direct
  connection). The slot remembers the iPhone after Mirror Wall is reopened. Changing the PIN restarts
  the slots using it and clears every slot's list of remembered iPhones. Removing a slot clears its
  list too. A waiting slot shows the PIN on the wall. Own windows, the Stage, recordings, OBS and
  the slot's log hide it.
- The ⋯ menu's Troubleshooting submenu has Show Log, Restart Receiver, Open Logs Folder and Collect
  Logs…; Remove Slot is below it. Each slot's log is also written to
  `~/Library/Logs/MirrorWall/slot-N.log` (File › Open Logs Folder, or Open Logs Folder under the
  wall's Saved Files button), with 30 days of older logs, one file per start or day, in its `History`
  folder.
- **Collect Logs…** (File menu, the menu bar icon, the Saved Files button and a slot's Troubleshooting
  menu) zips the slots' logs, the Android phones' logs (below) and the last week of older ones into
  one file on the Desktop (or Documents, or the logs folder, if the Desktop can't be written to) and
  shows it in Finder, ready to attach to a message.
- The tile footer shows the phone's name and its state: Waiting, Connecting, Live, Screen off or
  Disconnected. "Picture stuck" (red, with how long it has been stuck) means the phone is still sending video but the Mac
  can't decode it; Mirror Wall restarts its decoder, and if that doesn't help, turning Screen
  Mirroring off and on on the phone does. Next to Live is how long the phone has been connected; next to Screen off is
  how long the screen has been off.
- **Screen off:** when an iPhone's screen turns off, its tile keeps the last picture and says
  Screen off. A locked phone whose screen lights up (button, notification) shows its lock
  screen live. iOS itself ends Screen Mirroring after about a minute with the screen off; the tile then says
  Disconnected, and the phone has to pick the slot again in Screen Mirroring (only the phone can
  start AirPlay). A phone on a charger may just go quiet instead of ending the session;
  the tile says Disconnected after 10 seconds without a check-in or video. A new connection that
  has sent neither gets 30 seconds. Disconnecting clears the video right away. The slot restarts
  its receiver about a second later if no phone has reconnected, since uxplay sometimes fails to
  restart its video output on its own. To keep a phone on the wall, set Auto-Lock to Never and keep it charging.
- **Stats for Nerds** (View menu, or ⌥⌘I) puts each stream's numbers over its
  tile in the main window; the slots' own windows stay clean for OBS. It shows the phone model and
  codec, picture size, frames and bitrate per second, latency, network round trip, frame jitter,
  keyframes, losses, and the phone's check-ins. **Lag vs best** compares each frame's arrival
  with the phone's timestamp for it, relative to the best this connection has seen: it reads
  about +0 ms and rises if the stream falls behind. The absolute phone-to-Mac delay can't be read
  from the timestamps, which run ahead of the Mac's clock by a fixed amount that differs per
  phone (60–100 ms in testing). **Decoder** says where the video is decoded (the Mac's graphics
  hardware, or on Windows the PC's graphics card, or its processor when the card can't).
  **Decode** is the Mac's time from a frame arriving to it going on
  screen. iOS only sends frames when the screen
  changes, so a still screen shows few frames per second. Losses are packets dropped between
  uxplay and the app; the phone's own connection to the Mac is TCP and doesn't lose any.
- **Phone names:** Stats for Nerds and Settings › Phones show a phone's marketing name ("iPhone 17e")
  rather than the model code the phone sends AirPlay ("iPhone18,5"). The app has a built-in table
  of names, screen sizes and frame styles (`Sources/MirrorCore/PhoneModels.swift`,
  `windows/MirrorCore/PhoneModels.cs`). For a model the table lacks, the first connection asks
  AppleDB's page for that one device (`https://api.appledb.dev/device/<code>.json`), checks it is
  that device's page and a phone-like name, and saves it in `phone-models.json` (Mac: Application
  Support/Mirror Wall; Windows: %APPDATA%\Mirror Wall), so there's no wait next time and no network
  is needed. Only the model code leaves the computer, and only for codes that look like Apple's
  (`iPhone18,5`, `iPad14,3`). A model AppleDB doesn't know yet is asked again after a day; a failed
  lookup (offline) is asked again at the next connection, and a phone without a name just shows its
  code. It's off until turned on: the first time a copy with this feature opens (a fresh install
  or an update), a one-time question asks, with a short note on what it does, and Settings › Phones ›
  Phone names changes the answer later. The lookup gives only a name: a newer
  phone is drawn with the Dynamic Island frame and a full-size window until it's added to the
  table, which only matters for phones that look different from their predecessors.
- **Recording:** a tile's ⋯ menu has Start Recording (File › Record All, ⇧⌘R, does every
  slot). Recording starts at once with the picture on screen and writes to `~/Documents/MirrorWall/Recordings`.
  It records the pictures decoded for the tile and compresses them again with the Mac's video
  encoder (HEVC, or H.264 if HEVC is unavailable or fails to start), because the phone's own video
  can only be copied from a keyframe, and an iPhone sends one only when mirroring starts, the screen
  wakes or it rotates. The video is a square with black bars, big enough for the phone either way
  up, so rotating doesn't start a new file. Frames are timed from the stream's timestamps where
  it has them rather than their bursty arrival. The tile shows ● REC and the time (on the wall only,
  never in recordings, own windows, the Stage or OBS), and "⚠ REC … · not saving" in orange while a
  problem keeps the file from being written. A recording
  continues across disconnects. Each connection gets a new file. When a returning phone's name
  and device ID are known as the file opens, it continues the series ("… part 2"). A different
  phone starts its own series, even if both phones use the same display name. The receivers run
  without audio, so recordings contain video only. Quitting gives pending recording files up to
  16 seconds to finish, including files from recordings that were already stopped.
- **Frame rate:** View › Frame Rate Limit asks phones for at most 30 (uxplay's default) or 60
  frames a second. A phone may still send fewer. Changing it restarts the receivers, so phones
  have to reconnect. 60 roughly doubles the data while the screen is busy.
- **Smoother Motion** (View menu, remembered, off by default): Wi-Fi delivers frames in bursts
  (two within 2 ms, then a 47 ms gap), which shows as slight judder in fast scrolling. With this
  on, each picture waits a moment and is shown at the pace the phone captured it: about a tenth
  of a second beyond the quickest recent trip from the phone. A frame that arrives later than that
  is shown at once. The extra delay is the cost, so leave it off where the lowest lag matters.
  Recordings and screenshots are unaffected.
- **Sharper Picture (H.265)** (View menu, remembered, off by default): offers phones H.265 at up to
  3840×2160 instead of H.264 at 1920×1080. In portrait that doubles the picture each way: an
  iPhone 17 Pro Max sends 994×2160 instead of 498×1080, an iPhone SE 1214×2160 instead of
  608×1080. It's about four times the pixels, so expect more Wi-Fi traffic. A phone that can't
  do H.265 still sends H.264; the app reads which from the stream. Changing it restarts the
  receivers, so phones have to reconnect. Recordings are saved the same way, at the larger size.
  If a receiver quits by itself after running for more than five seconds, the slot tries a fresh
  one. It makes up to five of these automatic restarts in two minutes, then shows the failure and
  points to **Restart** and the log. A manual or settings-driven restart clears this count.
  (uxplay on macOS used to skip rebuilding its video pipeline from a receiver's second disconnect
  on, which in this mode crashed it, so the app now runs it with `-nc no` to rebuild every time.)
- DRM-protected video (Netflix, Apple TV app, etc.) shows black. That's AirPlay, not a bug.

## Android phones

Android phones (Android 10 or newer) share their screens with the **Mirror Wall Cast** app in
`android/`, which speaks a small protocol of its own ([docs/mirror-wall-cast.md](mirror-wall-cast.md))
rather than AirPlay. Open the app, tap a slot, and allow Android's "Start recording or casting?"
prompt (Android asks every time). The phone gets a tile like an iPhone; iPhones and Android
phones can share at once in different slots. A slot busy with one phone turns the other away.

- Builds come from Actions › Android as `MirrorWallCast`. With the `ANDROID_KEYSTORE_*` secrets set,
  as they are for releases (since 0.201), the APK is signed with Mirror Wall's own key, so each build
  installs over the last, and an AAB comes too, for managed Google Play (a private app: update it by
  uploading the new AAB to the same app). A build made without the secrets, a fork's for example, is
  signed with the repository's public test key (`android/test-signing.keystore`) and has no AAB. Builds
  before 0.201 used the test key, and Android won't update across keys, so a phone that has one
  uninstalls it once.
- The phone and the Mac must be on the same network with multicast allowed for the slot list;
  otherwise scan the slot's QR code in the app (⋯ menu › Connection › Android Address…, or the code
  on an empty slot on the wall) or type the Mac's address (port 7350 for slot 1, 7450 for slot 2, ...).
  The app remembers the last address typed, and can reach a computer over a Wi-Fi network
  with no internet (a computer's hotspot, say) while mobile data carries everything else.
- Pairing is optional and set on the computer (Settings › Phones › Android phones › Require pairing).
  With it on, a phone pairs once, by scanning the QR code Mirror Wall shows or typing its six-digit
  code, and from then on connects on its own; each side checks the other every time and the picture is
  encrypted. A phone that has paired is encrypted whether or not pairing is required. The allow-list
  doesn't apply to Android phones while pairing is required: being paired is what lets them in. The
  protocol is in [docs/mirror-wall-cast.md](mirror-wall-cast.md#pairing-and-encryption).
- Apps that protect their screens (banking, DRM video) show black, and Android 15 hides
  notification contents while sharing. That's Android, by design.
- Staying alive: sharing runs in a foreground service that keeps the processor and Wi-Fi awake
  and carries on when the app is swiped away. Before the first share the app asks to run without
  battery limits (Android's "Let app always run in background?"); Intune can allow that for every
  phone instead (on Zebra phones, through Zebra's OEMConfig app). If Android ends the app anyway,
  sharing has to be started again, as Android only allows screen capture after the prompt.
- Screen off: from Android 15 QPR1 on, Android ends screen sharing when the phone locks, and an app
  can't prevent it. A phone that locks the moment its screen turns off (the side button on many
  Samsung phones) stops sharing then; one that doesn't lock keeps sharing. The app's Keep the screen on
  while sharing switch (on by default) avoids the screen turning off by itself, and a later auto-lock
  delay on the phone helps. After a stop, sharing has to be started again on the phone, because
  Android asks for consent every time.
- Log: Troubleshooting › Show Log / Share Log in the app. It records connections, what the slot
  asked for, encoder changes, the screen turning off and on, and why sharing stopped (up to
  about 1 MB, kept on the phone). Send Log to Computer (also under Troubleshooting, while sharing)
  and the app itself, each time it connects and just before sharing ends, put the end of that log in
  Mirror Wall's logs folder as `phone-<name>-<id>.log` (Mac `~/Library/Logs/MirrorWall`, Windows
  `%LOCALAPPDATA%\Mirror Wall\Logs`), where Collect Logs… picks it up with the slots' logs. Each phone
  keeps one file, replaced by its next log; up to 50 are kept. That needs this version on both sides.
- Any version of the app works with any Mirror Wall that has Android support, older or newer;
  the rules that keep it that way are in [docs/mirror-wall-cast.md](mirror-wall-cast.md#compatibility).
- Mirror Wall for Windows takes Android phones too, the same way (see [windows/README.md](../windows/README.md)).

## Not done yet

- USB-connected iPhones (not started; it would use CoreMediaIO, the way QuickTime does it).
- Audio (deliberately off: `-as 0`).
