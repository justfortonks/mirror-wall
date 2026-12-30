# What's changed in Mirror Wall

Newest first. Each release's notes, and Mirror Wall › About Mirror Wall, show the newest entry
that build includes. When a change people will notice is merged, add a line here in the same
pull request: under a new `## <date>: <short title>` heading at the top, or under the top one
if it hasn't been released yet.

## December 29, 2026: what to test in betas (Mac and Windows)

- A beta shows its new test checklist the first time it opens. You can leave it open while you try things.

## December 29, 2026: standby screen and Presenter View (Mac and Windows)

- **Standby** covers the whole Stage with a standby screen, from the Stage's controls, the View menu or a
  Stream Deck key. **End Standby** brings back exactly what was there. Switching scenes during standby
  picks what comes back. Under **Standby Screen** in the gear menu, **Plain Black** and **Built-In**
  show “We'll be right back.” **Picture…** shows your own picture by itself.
- Choose from five built-in pictures for the Stage background, for all scenes or just one, and for standby.
- The Stage's controls window is now the **Presenter View**. It shows the scene that's on, the next one, and
  whether each scene's phones, windows and cameras are ready.
- Add a **Standby** key to your Stream Deck. Mirror Wall offers the plugin update at launch.

## December 29, 2026: take your scenes to another computer (Mac and Windows)

- **Scenes › Export Scenes…** saves every Stage scene to one file: phones by role, places for windows
  and cameras, sizes, layouts and backgrounds. **Scenes › Import Scenes…** adds them to another Mirror
  Wall, on a Mac or a PC, and asks which slot, window and camera to use for each.
- The file leaves out window titles, phone and device IDs, PINs, recordings and folder paths.
- Importing adds scenes without changing what the Stage is showing. A window or camera you leave for
  later is filled in for every imported scene once you choose it.

## December 29, 2026: name your cameras (Mac and Windows)

- Name a camera from its Stage chip or Add › Camera › Rename. Its name appears in camera menus and across all scenes, including locked scenes.
- Clear the name or choose **Use the Camera's Own Name** to reset it everywhere.
- A USB camera with a unique serial number keeps its name when you move it to another port. A camera without a serial number keeps its name by USB port.

## December 29, 2026: control Mirror Wall from a Stream Deck (Mac and Windows)

- Turn on **Enable Stream Deck Support** in Settings › Wall & Stage › Stream Deck and Mirror Wall
  offers to install its included plugin. The separate plugin download is still available.
- With Stream Deck support on, Mirror Wall offers plugin updates at launch when the plugin's contents have changed.
- Add a **Scene** key to open or switch to a Mirror Wall Stage scene. The key lights up while the
  scene is showing, and its title follows the scene's name.
- Add **Record** and **Screenshot** keys for one phone or all phones. Record lights up while
  recording, and Screenshot shows a check mark when the files are saved.

## December 29, 2026: OBS's Spout2 plugin included (Windows)

- Mirror Wall includes the free Spout2 plugin installer and offers it when you turn on a Spout feed
  if the plugin is missing. It no longer asks when you first open the app.
- Mirror Wall now recognizes Spout2 plugin versions 1.14 and later. The included plugin needs OBS
  33 or later.

## December 29, 2026: slots follow a change of network (Mac and Windows)

- On Windows, free slots notice a new IP address and refresh together, so iPhones and Android
  phones can connect without resetting the slots. A phone that's still connected can carry on,
  and its slot refreshes once it disconnects.
- On Windows, a slot whose receiver failed to start because there was no network starts again
  when the network comes back.
- QR codes and addresses shown on screen update within a couple of seconds on Mac and Windows.

## December 29, 2026: no more errors when Windows settings change (Windows)

- Changing display scaling, or other Windows settings, while Mirror Wall is open should no longer bring up
  error boxes.

## December 24, 2026: Windows fixes for frozen pictures, the Stage and OBS feeds

- If the graphics card stops decoding a phone's video and the picture can't carry on, the slot now says
  **Picture stuck**, as on the Mac, until the phone sends a full picture again. It used to look live.
- The app no longer crashes if the processor's video decoder can't start either.
- The Stage's controls warn when a window on the Stage is minimized.
- An OBS feed that can't start is no longer shown as on, and Mirror Wall says why.
- A full disk no longer brings up an error box for each line of a slot's log.
- Mirror Wall deletes update installers it has finished with, and uses less memory over a long session.

## December 21, 2026: fixes for Stage scenes, reconnects and freezes (Mac and Windows)

- A saved Stage scene no longer shows a window you picked for a different scene. Picking the same window in
  two scenes still shares it.
- On the Mac, choosing a scene keeps its phones in the order it was saved with.
- A locked scene can't be rearranged from the View menu or the Stage's right-click menu any more.
- Two slots can no longer end up with the same name in OBS.
- A phone that drops and reconnects quickly gets a clean start: its recording goes into a new file, the old
  stream's numbers are cleared, the tile doesn't stick on Connecting, and an Android pairing code closes
  with the connection it belongs to.
- A connection that sends nothing for 30 seconds is treated as disconnected. A receiver that keeps crashing
  is restarted at most five times in two minutes, then the slot says it failed.
- Quitting waits for recordings to be written, so their ends aren't cut off.
- The app no longer freezes while it stops or restarts receivers.

## December 21, 2026: fixes for full disks, busy ports and recording

- If another program is using a slot's Android port, the slot now says Android phones can't connect,
  where it used to show a QR code that didn't work (Mac and Windows).
- A full disk no longer crashes the Mac app.
- When the Mac has to restart its video decoder, it no longer shows, records or sends to OBS the
  last few seconds a second time.
- On the Mac, a recording that fails to start with H.265, or can't resize the picture, now tries again
  instead of saving nothing.
- On the Mac, a window capture stopped just as it starts no longer keeps running.

## December 21, 2026: Paired Android phones stay encrypted (Mac, Windows and Android)

- Paired Android phones stay encrypted, even with **Require pairing** off. Update both Mirror Wall
  on the computer and Mirror Wall Cast on the phone. **Who can mirror** now explains that a device
  can fake a ticked phone's ID and that **Require pairing** stops that for Android phones.
- A pairing window can give way to another phone. Canceling a pairing window or letting a
  phone-requested pairing time out pauses new phone-requested pairings on that slot for five minutes.
  Removing a slot closes its pairing window. Mirror Wall keeps messages small until the slot takes
  the phone.
- Android shows a still screen again after a reconnect, and pictures no longer pile up while
  reconnecting. Slot discovery works on Android 12 and older, tries every address of a computer,
  and removes slots that have gone away.
- **Sharper Picture** falls back to H.264. **Keep the screen on** applies at once, and rotating
  during Android's permission prompt no longer drops the share.

## December 21, 2026: Windows recordings use the graphics card

- Windows checks which H.264 encoders can record at the phone's size, tries the graphics card
  first, and uses the processor when needed. Each slot's log names the encoder and counts
  pictures left out if recording falls behind.
- Recordings get keyframes about every two seconds while pictures are arriving. Disconnecting
  finishes the file even with pictures backed up, and starting a recording during a reconnect
  waits for the new phone's picture.
- A full or disconnected recording drive now reports a save error without crashing Mirror Wall.

## December 21, 2026: a switch for GPU decoding

- There's now a switch, **Decode video on the GPU**, in Settings › General › Video on Mac and
  Windows. It's on by default. A change applies to phones that connect from then on.

## December 19, 2026: Windows decodes video on the graphics card

- Windows now decodes each phone's video on the PC's graphics card (Direct3D 11 video decoding) when it
  can, as the Mac always has, instead of on the processor. That is much lighter on the processor with
  several phones on the wall. A PC whose card can't decode a stream, or has no card to use, decodes it on
  the processor as before; and if a card stops working in the middle of a stream, Mirror Wall moves that
  phone to the processor by itself without losing the picture. Each slot's log says which one it is using
  and why, with the name of the graphics adapter.
- Stats for Nerds has a new **Decoder** row on both: "GPU (D3D11)" or "CPU" on Windows, "GPU (VideoToolbox)"
  on the Mac. **Decode** is the time from a frame arriving to its picture being ready, so it's the number
  to compare.
- There is no switch for it in the app, to keep the Mac and Windows the same. To decode on the processor
  alone, set `"HardwareDecoding": false` in `%APPDATA%\Mirror Wall\settings.json`.

## December 18, 2026: Android phones find a Mac that has a second network address (Mac and Android)

- The phone now tries the Mac's addresses in turn. Bonjour's first answer could be a self-assigned
  169.254 address that goes nowhere. Update both the Android app and the Mac app.

## December 15, 2026: Direct Connection's PIN is required (Mac)

- A slot with **Direct Connection** on now only accepts an iPhone that has entered the slot's PIN.
  Before, a device could skip the PIN.
- An iPhone enters the PIN once per slot and isn't asked again, even after you quit and reopen
  Mirror Wall. After updating, or after you change the PIN, it enters it one more time.

## December 13, 2026: Separate movies, a steadier Android Stop button, and Stage windows (Mac, Windows and Android)

- When another Android phone takes over a recording slot, it gets a separate movie under its own name, even if it connects immediately.
- Android: while sharing, Mirror Wall Cast keeps **Stop sharing** available and disables controls for connecting to a different slot. You can still scan a pairing code when prompted.
- Stage: when a scene remembers two or more windows from one app, an unrelated leftover window of that app is no longer put in the place of a window that's closed. Its place offers **Choose Window…** until the window comes back.

## December 10, 2026: The Stage's controls stack down the left side, and Mac builds Apple has checked (Mac and Windows)

- Moving the mouse over the Stage now brings up its controls as a card down the **left side**, stacked top
  to bottom in the same sections as the controls' own window (Scenes, On the Stage, Arrange, Phones), and
  they fade out again when the mouse leaves. Every button is labelled, including More. In a short Stage
  window the card scrolls. The one bar along the top is gone. **Controls in Their Own Window** (More menu,
  right-click) still moves them out of the Stage altogether.
- Mac releases are now signed with Mirror Wall's Developer ID certificate and checked (notarized) by
  Apple, so they open without Open Anyway. The first update to this signature asks for Screen Recording
  once more; if Mirror Wall is listed there switched on but still asks, quit it and run
  `tccutil reset ScreenCapture com.justfortonks.mirrorwall` in Terminal, then allow it again.
- Test versions that had a Stage as Camera (for Teams and Zoom) are gone: the camera didn't hold up on a
  poor connection any better than sharing the Stage's window. The Windows installer clears out its files.
  On a Mac that approved the camera, its entry may linger under System Settings › General › Login Items &
  Extensions › Camera Extensions until Mirror Wall is deleted.

## December 3, 2026: Choose windows from Mirror Wall's own list, and the Stage remembers them (Mac and Windows)

- Add › Window… on the Stage, and Send a Window to OBS, now open Mirror Wall's own list of open
  windows instead of the system picker: a card for each window with its picture, its title and its
  app or program, a search box, and a Refresh button. (On Windows it also lists your screens.)
- The Stage remembers each window by its app and title, and finds it again after a restart, and
  again if you close the window and open it later. A browser window whose tab changed is still found
  when it's that browser's only window. If a window can't be found, its place says it's looking and
  offers Choose Window… (a window the Stage was already showing before this update has to be chosen
  once more).
- A minimized window's picture can't move, so it now says "Restore it to update" on the picture
  (macOS: "Minimized or hidden. Restore it to update."), with a warning on its chip in the control
  bar, and Windows Sent to OBS says so too.
- On the Mac, listing windows needs Screen Recording access. The list asks for it, and macOS's own
  window picker is still there as a button, but a window chosen in it can only be found again once
  access is given. Allow Access also opens System Settings, since macOS asks its own question
  only once.
- Windows Sent to OBS still end when Mirror Wall quits.
- The Stage has one way to arrange a scene instead of two: **Edit** and **Done**, the same on Mac and
  Windows. Done keeps the scene as it is (it shows a small padlock on its button), and Edit lets you
  change it again. The separate padlock button and the Lock/Unlock menu item are gone, and so is the
  hint along the bottom while editing. On Windows the Scenes button had no picture and was
  invisible; it now has one, as on the Mac.
- A window or camera's chip in the control bar is cut short ("Google Chrome – Credit Card, M…") so a
  long page title can't stretch the bar, and hovering shows the full name. **Rename…** in the chip's
  arrow menu (or the picture's right-click menu) gives it a short name of your own, which is kept with
  it (Use the Window's Own Name goes back). On Windows, buttons that are switched off (Add and Layout
  while a scene is kept) are now dimmed and still explain themselves on hover, instead of looking like
  grey boxes.
- On the Mac the Stage's hover text (the full name on a chip, and what each button does) is now
  Mirror Wall's own label, shown under the control a moment after the pointer rests on it, instead of
  the system tooltip, which often didn't appear. It wraps long titles and shows all of them; on Windows
  the tooltip wraps the same way.
- A window's picture no longer shows the mouse pointer by default (it ended up in the picture
  whenever it passed the window's place, even when the window was minimized or hidden): tick Show
  Mouse Pointer in the window's menu on the Stage, or in its row under Send a Window to OBS, to
  bring it back for that window. It resets when Mirror Wall restarts.
- Mac releases are now signed with a certificate of Mirror Wall's own, the same for every build, so
  macOS keeps the Screen Recording (and Camera) permission across updates instead of asking again
  and listing an old, useless entry. It isn't Apple's certificate, so the first launch still needs
  Open Anyway. The first update to a build signed this way asks for Screen Recording once more; if
  Mirror Wall is listed there switched on but still asks, quit it and run
  `tccutil reset ScreenCapture com.justfortonks.mirrorwall` in Terminal, then allow it again.

## December 3, 2026: A refreshed wall: everything fits, a status strip, and a Free slots column (Mac and Windows)

- The wall fits its window on the Mac too: phones are sized so every tile, footer included, is
  in view, as on Windows. Before, a wide window made tall tiles and the wall scrolled.
- A strip along the top counts the phones by state (live, connecting, screen off, disconnected,
  with a problem, waiting, recording) and has Record All, Screenshot All and Open Stage, so
  they're one click away. The toolbar buttons now say what they do: Add Slot, Saved Files,
  Settings.
- Slots with no phone move to a narrow Free slots column beside the wall, with their Android QR
  code and a How to connect link, so the phones that are mirroring get the room. A slot moves
  onto the wall as a phone connects. With no phone mirroring, every slot stays on the wall.
  Settings › Wall & Stage › "Keep empty slots in the wall" keeps every slot in place instead.
- The wall is always dark, like the Stage. A recording phone gets a red outline and a REC timer
  on its picture (on the wall only; never in recordings, own windows, the Stage or OBS).
- Status dots mean one thing each: green live, yellow connecting (pulsing) or screen off, orange
  disconnected, red a problem (including a stuck picture), a gray ring waiting for a phone. The
  menu bar and tray icon lists match.
- Tile footers: bigger buttons, the live timer in steady figures, and whether the phone came over
  Wi-Fi, Direct Connection (Mac) or Mirror Wall Cast (Android). An empty tile says "Waiting for a
  phone" with a How to connect link instead of a paragraph. The pop-out arrow shows when the
  mouse is over the picture.
- The ⋯ menu is shorter: Bezel, Standby Picture and Connection (Direct Connection, Android
  Address…) submenus; the folder items moved to the toolbar's Saved Files. Names are the same
  everywhere: Record All, Screenshot All, Open … Folder, Own Window Size, Bezel.
- Settings are grouped by what they do, in four tabs: General (how Mirror Wall starts and runs,
  alerts, updates), Wall & Stage (empty slots, phones on the Stage, standby picture, bezels),
  Phones (who can mirror, Android QR codes and pairing, Direct Connection, phone names) and
  Saving & OBS (save folders, OBS feeds, any window). "Open to the Stage" and "Reopen slots' own
  windows" are together under General › When Mirror Wall starts. Each section has a one-line
  note, with the rest behind "More about this…"; the window can be resized. On Windows each
  section is a card, as in Windows 11.
- A Direct Connection slot shows its PIN on the wall while it waits for an iPhone, so it's in
  front of you when the iPhone asks for it (Mac; only on the wall, never in own windows, the
  Stage, recordings or OBS). Turning Direct Connection off in a slot's ⋯ menu › Connection
  now takes the first time.
- The ⋯ menus open and close right away again (Mac): the connecting dot's pulse kept the
  window redrawing after the phone had connected.
- The strip's counts and Screenshot All now follow each phone as it connects (Mac). Long slot
  names in the Free slots column wrap to a second line.

## December 3, 2026: Windows gets the Stage's layouts, scenes, windows and cameras, and can send any window to OBS (Windows)

- The Stage on Windows now does what the Mac's does. Besides phones it can show a window and a
  camera, arranged side by side, in a column, as a grid, and so on, or freely: Layout › Free (or
  Edit) lets you drag each picture where you want it and drag its corner to resize it; edges and
  middles snap to each other and to the Stage. On the Stage, move the mouse to bring up the control
  bar and use Add: Window… (pick it in Windows' own window picker), Camera (any camera the PC
  has), or Phone Slot. Each picture's chip arrow (or right-click it while editing) moves it,
  turns it a quarter turn, swaps the window or camera, or removes it. Click a chip to show or hide
  that picture.
- Scenes: several setups ready to switch between, with a button each in the control bar. A new
  scene starts ready to arrange and keeps every change until you click the lock; a locked scene
  keeps its arrangement. The Stage reopens as you left it. A window can't be remembered from one
  launch to the next (Windows only hands one over for the moment), so after a restart its place
  shows a "Choose Window…" button. Also in View › Stage Scenes and the Stage's right-click menu.
- Backgrounds (a color or a picture, for every scene or just the one showing), the control bar
  in its own window (kept out of screen shares and recordings on Windows 10 2004 and newer),
  double-click the top of the Stage to fill the screen, and the Stage's size and place are
  remembered. View › Add to Stage puts a window, a camera or a phone on the Stage from the wall.
- Cameras and window captures only run while the Stage is open, so a camera's light goes off when
  you close it. Windows' own switch for camera access (Settings › Privacy & security › Camera)
  applies. A minimized window doesn't update, so keep it open (behind other windows is fine).
- File › Send a Window to OBS (Spout)… (also in the notification area icon's menu, by
  right-clicking the wall, and in Settings › OBS) sends any window, such as Remote Desktop or a
  browser, to OBS as a Spout feed. Pick the window in Windows' own window picker, then in OBS add
  a Spout2 Capture source and choose "[Mirror Wall] <window name>". Windows Sent to OBS lists
  each feed with a preview, a live status, a rename field, a mouse pointer switch and a Stop
  button, and what happened is logged in window-feeds.log (Collect Logs… includes it).
- Not on Windows, because they're about the Mac's own parts: Direct Connection, and
  "picture stuck" detection. Windows recordings stay H.264 rather than HEVC.

## December 3, 2026: Android phones send their log to the computer

- Mirror Wall Cast now sends its recent log to Mirror Wall each time it connects, and again just
  before sharing ends, so the log says why. Mirror Wall saves it next to the slots' logs as
  phone-<name>-<id>.log (Mac: ~/Library/Logs/MirrorWall; Windows: %LOCALAPPDATA%\Mirror
  Wall\Logs), replacing that phone's last one. There's no need to photograph the phone's screen
  or share the log from the phone any more. It needs this version on both the phone and the
  computer; the phone's own Share Log still works. If a connection drops without warning (the
  slot restarted, Wi-Fi went), the log goes with the next connection, which still has it. While
  sharing, the app's new Send Log to Computer button sends it on demand, with more of it.
- Mac and Windows: new Collect Logs… (Mac: File menu; Windows: Help menu; also the menu bar or
  tray icon, the wall's folder button and a slot's Troubleshooting menu) puts all the logs, the
  phones' included, and the last week of older ones into one zip on the Desktop and shows it, ready
  to attach to a message.

## December 3, 2026: Fixes from the second outside review

- A slot can no longer get stuck on "Connecting" because a phone's name, quoted in Mirror Wall's
  own log, looked like the receiver reporting a phone. (Mac and Windows)
- When a recording runs into a problem, its tile now says "⚠ REC … · not saving" in orange until
  it's writing again, instead of only in a tooltip. (Mac and Windows)
- Mac: turning a Stage camera on can no longer crash Mirror Wall.
- The Direct Connection PIN no longer shows in the slot's log. (Mac)
- Android connections: a connection that doesn't say hello within ten seconds is closed, a slot
  takes at most eight connections at once, the list of known phones keeps the 100 most recent
  (phones on the allow-list always stay), and Mirror Wall Cast ignores oversized pings.
- Windows: ending a recording file no longer freezes the window while the encoder catches up.
- Mac: Ctrl-C or a kill now finishes recordings before quitting, and opening a second copy of
  Mirror Wall brings the first one forward instead of stopping its receivers.
- Wording: the Windows rename window and the allow-list note now mention Android phones.
- Mac: the dark backing behind an empty tile's Android QR code no longer runs up the whole tile.

## December 2, 2026: Optional pairing for Android phones

- Android phones can now be paired with a Mac or PC, so each checks the other is the one it
  paired with and the picture is encrypted on the way. It's optional and off by default: without
  it, everything works as before.
- Mac and Windows: Settings › Phones › Android pairing has "Require pairing for Android phones"
  and the list of paired phones, each with Forget. With it on, an Android phone pairs once: Mirror
  Wall shows a window with a QR code, which the phone scans in Mirror Wall Cast, and a six-digit
  code under it to type instead. After that the phone connects on its own. With it on, the
  allow-list doesn't apply to Android phones; being paired is what lets them in.
- Pairing is set on the computer only. Mirror Wall Cast asks for the code when a computer
  requires it, remembers the computers it paired with, and checks them every time. A paired phone
  and computer always connect encrypted. Pairing needs this version on both the phone and the
  computer; an older one on either side is turned away with a message saying what to update.
- Mirror Wall Cast: buttons no longer touch on phones like Samsung's, and the address box's hint
  no longer runs under the Share button.

## December 2, 2026: Mirror Wall shows the address Android phones type in

- A slot's ⋯ menu now has Android Address…, which shows a QR code to scan with Mirror Wall Cast
  (new Scan QR code button) and, under it, the address to type under "Or connect by address"
  (this computer's address and the slot's port, for example 192.168.4.23:7450) with a Copy
  button. Handy when the phone can't find a slot by itself, such as on guest Wi-Fi. The code only
  says where the slot is; it adds no security. (Mac and Windows, and Android 0.20x or later)
- An empty slot on the wall now shows that QR code over its waiting picture, with the address
  under it, so an Android phone can scan it straight away. It never appears in a slot's own
  window, on the Stage or in the OBS feed. Settings › Wall › Android turns it off. (Mac and
  Windows)
- Mirror Wall Cast's address box no longer shows an example address that looked real; it says
  where to find the address instead.

## December 2, 2026: Fixes from an outside review

- An Android phone with its screen off now stays "Screen off" instead of flipping back to Live
  after 75 seconds (that rule is for dimmed iPhones only).
- A Direct Connection PIN starting with 0 (0001 to 0999) is kept after relaunch on the Mac
  instead of being replaced by a random one.
- Two phones with the same name recorded or screenshotted at once (Record All, Screenshot All)
  get separate files ("… 2") instead of one failing (Mac) or both writing the same file (Windows).
- Windows recordings are written in 2-second pieces, so a crash or power cut leaves a playable
  file, and a recording that can't start waits 2 seconds before trying again.
- A slot whose receiver failed to start no longer accepts an Android phone it can't show.
- Mac: a restarting slot can no longer be flipped to Live by a picture from the old
  connection, and a rare race when a picture arrives as a slot changes is fixed.
- Texts on tiles, pop-outs, the Stage and the update message now cover Android phones too, and
  the empty Stage says how phones get onto it.
- "Open to the Stage" on the Mac no longer quits at launch when the menu bar icon is off, and the
  Stage's Show Wall now works even before the Window menu has been opened.
- Mirror Wall Cast (Android) no longer leaves a thread behind each time it reconnects.

## December 2, 2026: Android app notices a lost computer and copes with weak Wi-Fi

- Mirror Wall Cast (Android) now notices within about ten seconds when the computer has gone
  quiet (asleep, off the network) and reconnects, instead of saying "Sharing" for minutes.
- On weak Wi-Fi the app lowers the picture's bit rate while the network can't keep up and
  raises it again afterwards, instead of repeatedly dropping pictures.
- The app can reach a computer over a Wi-Fi network that has no internet (a computer's
  hotspot, say) while mobile data carries everything else, and remembers the last address
  typed under "Or connect by address".

## December 1, 2026: iPhone 17e, and newer iPhones name themselves

- An iPhone 17e now shows as "iPhone 17e" (in Stats for Nerds and the Phones list in Settings)
  instead of its model code, and gets a notched phone frame and a true-to-life window size.
- A phone newer than the copy of Mirror Wall you're running no longer needs an update to get its
  name: the first time it connects, Mirror Wall asks AppleDB (api.appledb.dev) for the name,
  sending only the model code, and remembers it. The same goes for iPads. If the lookup fails
  it tries again the next time the phone connects.
- This lookup is off until you turn it on: the first time this version opens, after an update or
  a fresh install, Mirror Wall asks whether to turn it on, with a short note on what it does.
  Settings › General › Phone names changes the answer any time (a newer phone shows its model
  code while it's off, as before).

## December 1, 2026: Check for Update checks the download

- Check for Update now makes sure the download is exactly the file that was published: it
  compares the download's SHA-256 checksum with the one GitHub recorded for it, and installs
  nothing if they differ (or if GitHub gives none). On Windows the installer is downloaded
  into a new folder each time and kept locked from changes until it starts. (Mac and Windows)

## November 30, 2026: Notice a stuck picture, and a month of logs

- When a phone keeps mirroring but its video can't be decoded on the Mac, so the picture sticks
  on its last frame, the slot now says "Picture stuck" in orange instead of Live. Mirror Wall
  starts its video decoder again and tries to pick the picture back up by itself; if it can't,
  turning Screen Mirroring off and on on the phone brings it back. (Mac)
- Slot logs are now kept for 30 days: each time a slot starts, and each new day, the log so far
  moves to the History folder next to it. Older logs, or more than 1 GB of them, are deleted.
- New "Open Logs Folder" item in the wall's folder button and right-click menus, the menu bar
  (notification area) icon, each slot's Troubleshooting menu, and File (Mac) or Help (Windows).

## November 18, 2026: Build your own Stage layout, with Mac windows and a camera (Mac)

- The Stage can now show a Mac window, a camera and your phones side by side, so it can stand
  in for OBS when all you do there is arrange pictures and show them (on a second screen, or in
  a Teams or Zoom window share). On the Stage, move the mouse to bring up the control bar and
  use Add: Mac Window… (pick it in macOS's own window picker), Camera (any camera the Mac sees),
  or Phone Slot. Side by Side puts them in a row, and Layout › Free (or Edit) lets you drag each
  picture where you want it and drag its corner to make it bigger or smaller; edges and middles
  snap to each other and to the Stage. Each picture's chip arrow in the control bar (or
  right-click it while editing) moves it, swaps the window or camera, or removes it.
- Scenes: several setups ready to switch between. Scenes › Make a Scene of This Setup… (then
  New Scene… for more) adds a button per scene to the control bar; click one to switch. A new
  scene starts ready to arrange and keeps every change until you click the lock next to the
  scene buttons; a locked scene keeps its arrangement, so hiding a picture there lasts only
  until you click the scene again. The Stage reopens as you left it. A window can't be remembered from one launch to the next (macOS only hands one over for the
  moment), so after a restart its place shows a "Choose Window…" button.
- Click a phone, window or camera chip in the control bar to show or hide it on the Stage; its
  arrow has its options. A window or camera can be turned a quarter turn (Rotate Right/Left),
  for a camera mounted on its side.
- While editing, every picture has corner handles that are easy to grab, and a picture against
  the Stage's edge can still be made bigger.
- Phone chips and the caption bar show each slot's name rather than the phone's.
- Backgrounds: the gear menu's Background (or right-click the Stage) sets a color or a picture
  behind the pictures, for every scene or just the one showing.
- Controls in Their Own Window (in the gear menu) moves the control bar into a small floating
  window, laid out in sections (Scenes, On the Stage, Arrange, Phones), so you can switch
  scenes without the people watching the Stage seeing the controls. Close that window to put
  the control bar back.
- Double-click the top of the Stage to make it fill the screen, and again to go back.
- Phones keep their place on the Stage when Mirror Wall is closed and opened again (with a
  scene or a free arrangement), and a phone taken off and put back returns to the same place.
- Edit no longer shows outlines for phones that aren't mirroring, so it only shows what's on the Stage.
- Fixed: Mirror Wall quit the moment you allowed camera access the first time.
- Cameras and window captures only run while the Stage is open, so a camera's light goes off
  when you close it. macOS asks for camera access the first time.

## November 18, 2026: Send any Mac window to OBS (Mac)

- File › Send a Window to OBS (Syphon)… (also in the menu bar icon's menu, and by right-clicking
  the wall) sends any Mac window, such as Screen Sharing or a browser, to OBS as a Syphon feed.
  Pick the window in macOS's own window picker (no Screen Recording permission to set up), then
  in OBS add a Syphon Client source and choose "[Mirror Wall] <window name>". Windows Sent to
  OBS lists each feed with a preview, a live/not-moving status, a rename field and a Stop button.
  Keep the window open, which can be behind other windows: macOS doesn't draw a minimized window.

## November 13, 2026: Direct connection for iPhones without a shared network (Mac)

- A slot's ⋯ menu › Direct Connection lets an iPhone mirror to that slot when the phone and
  the Mac can't see each other on the network, such as on guest Wi-Fi. Both keep their own
  internet connection. Each iPhone asks once for a PIN, which you can change in
  Settings › Phones. Needs AirPlay Receiver turned on in System Settings.

## November 3, 2026: Fewer frozen pictures, more detailed slot logs

- Slot logs now have the time on every line, and once a second they note how much video
  arrived from the phone, how much was decoded and how much reached the screen, to track down
  pictures that freeze while a phone mirrors. The log from before the last restart is kept as
  slot-N.previous.log.
- A phone that marks its video as stopping once but keeps sending pictures no longer leaves
  its tile frozen: after a second of pictures still arriving, Mirror Wall shows them again.

## October 31, 2026: No more frozen picture while an iPhone mirrors

- Fixed an iPhone's picture freezing for minutes while the phone kept mirroring and its tile
  said Screen off. The phone was marking every frame it sent as "stopping"; Mirror Wall now
  notices that the frames keep coming and keeps showing them.

## October 30, 2026: Bezels only around phones, one file per recording

- A slot's phone bezel now only shows while a phone is mirroring to it. While it's waiting or
  disconnected, the standby picture shows without a frame, on the wall, in its own window, on
  the Stage and in the OBS feed, and the right frame comes back when a phone connects.
- Turning the phone no longer splits a recording into several files. Recordings are square,
  with black bars beside an upright phone or above and below a sideways one.
- Recordings are much smaller: about a third of the size on the Mac, which now records HEVC
  (H.265), and a bit over half on Windows, which keeps H.264 so every PC can play them.
- Mac recordings stay playable if they're cut short, and if the Mac's video encoder fails or
  stalls, recording carries on in a new file instead of quietly stopping.
- New folder button on the wall, plus "Open Screenshots Folder" and "Open Recordings Folder" in
  the wall's and each slot's right-click menus and the menu bar (notification area) icon.
- Two computers running Mirror Wall on the same network no longer knock each other's slots out
  of iPhones' Screen Mirroring list. Each computer's slots now have their own AirPlay identity
  (before, every computer's slot 1 claimed the same one). Phones see each slot as new once.
- The Stage no longer shows pills for slots without a phone along its bottom edge: they sat
  under the phone on the Stage and looked like its status.

## October 29, 2026: Pop-outs come to the front

- Choosing a phone from the menu bar icon (the notification area icon on Windows) now brings
  its own window in front of other apps, instead of leaving it behind them.

## October 23, 2026: A friendlier Stage

- The Stage has a control bar that fades in when you move the mouse over it, with a chip
  for each phone (its menu has that phone's options), Add Slot, Layout, Bezels, Record All and
  more. Before any phone connects, it shows a "Ready for phones" screen with how to connect to
  each slot. Right-click the Stage to show or hide the caption bar.
- The wall has a Stage button next to Add Slot, and right-clicking the wall offers Show Stage.
- The Stage now starts with no phones on it. Settings › Wall › Stage › Phones on the Stage can
  instead put every phone on it as it connects, or bring back the phones you chose last time.
  The same section can open Mirror Wall straight to the Stage.
- "Show Mirror Wall Window" is now "Show Wall", and View › Show Stage is ⌘1 on the Mac and
  Ctrl+1 on Windows. On Windows with "Open to the Stage" on, clicking the notification area icon
  brings back the Stage.

## October 19, 2026: Dimmed iPhones no longer stuck on "Screen off"

- An iPhone left on with its brightness at zero pauses its stream the way a locked iPhone does,
  so its tile said "Screen off" for as long as it stayed dimmed. Now a paused iPhone that's still
  connected 75 seconds later shows as Live again, since iOS ends mirroring about a minute after a
  screen really goes off. Mac and Windows.

## October 16, 2026: OBS feed follows slot renames, and a list of test builds

- Renaming a slot now renames its OBS feed (Syphon on the Mac, Spout on Windows) and its own
  window to "MacMirror-<new name>". Before, once a phone had connected, both kept the phone's
  name. Slots still using their standard "Mirror Wall 1" name go by the phone's name as before.
  OBS sources pointed at the old name need the new one picked once.
- With Settings › General › Updates set to Beta, Check for Update now lists every test build on
  offer, most recently built first, with what each one is for, and the newest release. Pick any
  one to install it. Before, it offered only the one with the highest build number, which could be
  an older test build from another branch.
- Test builds can be withdrawn from that list, or offered again, with Actions › Beta builds on
  GitHub. Copies already installed keep working.

## October 15, 2026: Android phone frames

- Phone bezels now show the real phone for a Zebra HC50, a white Honeywell CT37, a Spectralink
  Versity 95/96 (9540, 9553, 9640, 9653) or a Versity 97 (9740, 9753): a photo of its front,
  on the wall, in pop-outs, on the Stage and in the OBS feed, on Mac and Windows. They also take
  their true screen size on the Stage and in pop-outs. Other Android phones keep the plain frame.
- Android app: turning the phone back to portrait by pressing Home (the home screen is always
  upright) no longer leaves Mirror Wall showing a sideways picture with the screen squeezed in
  the middle.
- Phone frames now turn the way an Android phone is held: upside down, or sideways either way
  (needs the Android app from this release; iPhones and older apps keep the frame's top on the
  left when sideways).

## October 15, 2026: Windows fixes

- Windows: opening Mirror Wall while it's already running (say, hidden behind its tray icon)
  now brings back the wall instead of starting a second copy whose tiles all said "Couldn't
  listen on UDP port".
- Windows: the Android app no longer lists a phantom "Slot Name(1)", and a slot drops off its
  list every time an Android phone takes it, including after reconnecting.

## October 14, 2026: Beta updates

- Settings › General › Updates chooses what Check for Update offers: releases only (Stable, the
  default), or releases and test builds (Beta), whichever is newest. Test builds are published
  as GitHub pre-releases numbered like "0.112 beta 7", shown in About, so two test builds are
  never mistaken for each other. To go back, choose Stable, then Check for Update › Go Back.
- Check for Update no longer offers to reinstall the version you already have.

## October 14, 2026: Stage window

- A new Stage window shows every phone that's mirroring in one clean window, at their true
  relative sizes (an iPhone SE beside a Pro Max looks smaller, as it does in your hand), for
  sharing a single window in Teams, Zoom or OBS. Open it from View › Show Stage or the menu bar
  / tray icon. Choose Side by Side, Stacked or Grid from View › Stage Layout or by right-clicking
  the stage. Phones with a bezel turned on show it on the stage too. OBS finds the window as
  "MacMirror-Stage".
- Choose which phones appear on the stage: untick Show on Stage in a slot's ⋯ menu, or use
  Phones on Stage in the View menu or the stage's right-click menu. Every slot is on stage
  unless you take it off.

## October 14, 2026: Check for Update

- Mirror Wall › Check for Update… (Help › Check for Update… on Windows, and in the menu bar or
  notification area icon's menu) looks for a newer release, shows what's new in it, and on
  request downloads it, installs it in place of the running copy and reopens Mirror Wall. It
  never checks by itself. A Mac doesn't ask for Open Anyway again for an update installed this
  way; Windows asks once to let the installer make changes.

## October 14, 2026: Android app on the releases page

- Each release now includes Mirror Wall Cast for Android (MirrorWallCast.apk) alongside the Mac
  and Windows downloads, and the README links to it, so it no longer needs a GitHub sign-in.

## October 14, 2026: Stays awake, menu bar / tray icon, phone bezels

- Mirror Wall keeps the computer and its screen awake while a phone is mirroring or a slot is
  recording, and lets it sleep again once none is. Settings › General turns this off.
- Mirror Wall has an icon in the menu bar (the notification area on Windows) listing every slot
  and how it's doing. With it there, closing the wall's window leaves Mirror Wall running, so
  phones keep mirroring to their own windows and OBS. Quit from the icon's menu. Settings turns
  the icon off, and closing the wall then quits as before.
- Phone bezels: a phone-shaped frame around a slot's picture, on the wall and in its own window,
  styled after the phone (home button, notch or Dynamic Island; a plain phone for Android).
  Settings › Wall turns them on for every slot; a slot's ⋯ menu › Phone Bezel turns its
  own on or off, and can also put the frame around the slot's OBS feed, with see-through corners
  (on a Mac, tick "Allow Transparency" in the Syphon Client source). The wall and the OBS feed
  are set separately. Recordings and screenshots stay unframed. Off by default.
- A slot's ⋯ menu is regrouped: its window, then screenshot and recording, then OBS, bezel and
  standby picture, then rename, Troubleshooting (log, restart) and remove. The recordings and
  screenshots folders and Stats for Nerds are in the File and View menus. While a slot waits for
  a phone, Start Recording reads Record When a Phone Connects, which is what it does.
- Settings is split into tabs: General (staying awake, the menu bar or tray icon, save folders,
  alerts), Wall (standby picture, bezels), OBS, and Phones (who can mirror).

## October 13, 2026: Settings for OBS and own windows

- Settings › Send every slot to OBS turns the OBS feed on for every slot, including slots added
  later. A slot's ⋯ menu can still turn its own feed off.
- Slots' own windows no longer reopen when Mirror Wall starts. Settings › Reopen slots' own
  windows brings that back.
- Right-click an empty part of the wall to add a slot.
- Busy slots drop off the Mirror Wall Cast app's list until they're free.
- Mirror Wall Cast keeps the phone's processor and Wi-Fi awake while sharing, keeps sharing when
  the app is swiped away, asks to run without battery limits, and keeps a log (Show Log and
  Share Log in the app).
- Every version of Mirror Wall Cast works with every version of Mirror Wall that supports
  Android phones, older or newer.
- Mirror Wall for Windows takes Android phones too, and has the same new settings, the
  right-click to add a slot, and busy slots hidden from the Mirror Wall Cast list.

## October 12, 2026: Android phones

- Android phones can share their screens to Mirror Wall on a Mac with the new Mirror Wall Cast
  app: open it, tap a slot, allow sharing. An Android phone gets a tile like an iPhone, with its
  own window for OBS, recording, screenshots and Stats for Nerds, and iPhones and Android phones
  can share at the same time in different slots.
- Android phones reconnect by themselves when Mirror Wall restarts their slot (for example after
  turning Sharper Picture on), and send H.265 at full screen resolution when Sharper Picture is
  on, if the phone can.
- Mirror Wall Cast keeps the phone's screen on while sharing (a switch in the app turns this off).

## October 12, 2026: Mirror Wall for Windows

- Mirror Wall now runs on Windows 10 and 11 too: the same tile wall, each slot's own window for
  OBS, and an OBS feed per slot through Spout (the Windows version of Syphon). Download
  MirrorWall-Setup.exe from the Releases page.
- The first time it opens, the Windows version checks that OBS has the Spout2 plugin and offers
  its download page if not, and asks again only when a feed is turned on without it.

## October 12, 2026: Download it, and see what changed

- Mirror Wall can be downloaded as a ready-made DMG from the Releases page, so nobody needs to
  build it.
- Mirror Wall is now free software under the GNU GPL v3. Licence notices for UxPlay, GStreamer
  and Syphon come with the app and the DMG.
- About Mirror Wall shows what changed in this build, links to the exact code it was built from,
  and links to this change log.

## October 11, 2026: Send to OBS (Syphon)

- A tile's ⋯ menu can send that phone straight to OBS through Syphon, remembered per slot. In OBS
  add a Syphon Client source and pick "[Mirror Wall] MacMirror-<phone name>". It works with
  Mirror Wall minimized and no window open.
- While the phone is away, the feed shows the slot's standby picture, and a phone that drops no
  longer leaves its last frames on it.
- Builds are numbered (0.65, 0.66…), and About Mirror Wall shows the commit and build date.

## October 11, 2026: Reliable reconnects

- Every time a phone disconnects, its slot rebuilds the receiver's video pipeline, so the next
  connection always gets a picture. This fixes a slot that stayed frozen after a reconnect, and
  the occasional crash with Sharper Picture.

## October 11, 2026: Sharper Picture

- View › Sharper Picture (off by default) has phones send H.265, which is noticeably sharper,
  especially in portrait.
- A receiver that crashes is replaced quietly, without macOS's "quit unexpectedly" dialog.

## October 11, 2026: Smoother Motion

- View › Smoother Motion (off by default) shows frames at the pace the phone captured them,
  evening out Wi-Fi judder for a slight delay. Recordings are evenly timed too.

## October 11, 2026: Settings, standby pictures and tile buttons

- A Settings window: an optional allow-list of phones, custom slot names, and where screenshots
  and recordings are saved.
- Slots are named "Mirror Wall N · <Mac name>", and tiles show friendly iPhone model names.
- Tile buttons for a screenshot, recording and the pop-out window.
- A standby picture for when no phone is connected, for all slots or one.
- Pop-out sizes Small, Medium and Large, sized to each phone's real screen, or a custom size.
- The Dock icon bounces when a phone disconnects.

## October 11, 2026: Recording

- Record any slot to a movie file. Rotating the phone starts a new file.

## October 11, 2026: Frame rate limit and Stats for Nerds

- View › Frame Rate Limit: 30 (the default) or 60 frames per second.
- View › Stats for Nerds shows each tile's frame rate, resolution, decode time and lag.

## October 11, 2026: Install on another Mac

- MirrorWall.dmg holds the complete app, receiver included, so another Mac needs nothing else
  installed.

## October 11, 2026: App icon

- Mirror Wall has its own icon.

## October 11, 2026: Better for OBS

- Pop-out windows can't be minimized (OBS can't capture a minimized window), and the app keeps
  running at full speed in the background.

## October 11, 2026: Fresh receiver after each phone

- Each slot restarts its receiver after a disconnect, so the next phone connects cleanly.

## October 11, 2026: Faster disconnect detection

- Phone events show up at once, and a phone that stops sending for 10 seconds is marked
  Disconnected.

## October 11, 2026: Pop-out windows for OBS

- Each phone can have a window of its own, titled "MacMirror-<phone name>", for OBS window
  capture.

## October 11, 2026: Phone names and timers

- Tiles show the phone's name, how long it has been live or had its screen off, and a
  Disconnected state.

## October 11, 2026: First version

- A Mac window with a tile per iPhone, mirrored over Wi-Fi with the iPhone's own Screen
  Mirroring. Up to eight phones at once.
