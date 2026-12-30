# Scene preset files

**Scenes › Export Scenes…** writes every Stage scene to one `.mirrorwallscenes` file, and
**Scenes › Import Scenes…** adds the scenes in one to another Mirror Wall, on a Mac or a PC. The Mac
app's `ScenePreset.swift` and the Windows app's `ScenePreset.cs` read and write the same format, and
both are tested against `Tests/Fixtures/demo.mirrorwallscenes`.

The file is UTF-8 JSON:

```json
{
  "format": "mirror-wall-scenes",
  "version": 1,
  "phones": [{ "id": "phone-1", "name": "Presenter" }],
  "windows": [{ "id": "window-1", "app": "Safari", "program": "com.apple.Safari" }],
  "cameras": [{ "id": "camera-1", "name": "Logitech Brio" }],
  "images": [{ "id": "image-1", "data": "<base64 PNG or JPEG>" }],
  "scenes": [
    {
      "name": "Demo",
      "locked": true,
      "layout": "free",
      "background": { "color": "#0B1F3A", "image": "image-1" },
      "items": [
        { "source": "phone-1", "frame": { "x": 0.1, "y": 0.1, "width": 0.3, "height": 0.8 } },
        { "source": "window-1", "name": "Slides", "turns": 1, "hidden": true }
      ]
    }
  ]
}
```

- `layout` is `sideBySide`, `stacked`, `grid` or `free`. `items` are in drawing order.
- `frame` is in fractions of the Stage, y pointing down. `turns` are quarter turns clockwise.
- `locked`, `background`, `frame`, `turns`, `hidden`, `name` and `program` are left out when there's
  nothing to say. Unknown fields are ignored. A `version` above 1 is refused.
- A scene that uses the Stage's shared background is written with that background as its own.
- A built-in background is stored as `background.image` with `builtin:` followed by 1 to 64 lowercase
  ASCII letters, digits or hyphens. The `images` list is reserved for embedded pictures. If the app
  doesn't know the built-in name, it shows the background colour or black.

## What is left out

Only the fields above are written. In particular:

- A phone is its slot's name if someone gave it one, else the name it had in the file it was imported
  from, else "Phone 1", "Phone 2"… Never the name, model
  or ID of a phone that connected, or the computer's name.
- A window is its app. Window titles are left out, since they can hold file paths, document names and
  mail subjects. A name someone typed with **Rename…** is kept.
- A camera is its name, without an owner ("Alex's iPhone Camera" is "iPhone Camera"). Never its device ID.
- Background pictures are made again from their pixels, at most 3840 on the longer side, so location
  and other hidden details in the original aren't carried along. Their file names aren't written.
- Nothing from the rest of the settings: PINs, pairing keys, allowed phones, recordings, folders.

## Importing

Scenes are added after the ones there, under a free name, and the Stage keeps showing what it was
showing. Before that, each phone, window and camera in the file is matched to one on this computer:

- Phones: the slot with the same name, else the next free slot, else a new slot, else skipped. A new
  slot takes the phone's name. One slot can stand for only one phone.
- Windows: the app's window if it has exactly one open, else chosen later on the Stage. A whole
  screen is never chosen for you.
- Cameras: match the item's name to a saved camera name first, then match the camera's own name,
  preferring an unused match. A matched item uses the device's saved name if it has one, and an item
  left for later keeps its name from the file.

A window or camera left for later has a key starting "unassigned-". Choosing it on the Stage in one
scene fills it in every scene that came with it, locked ones too.
