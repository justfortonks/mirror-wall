# Mirror Wall Cast

How Android phones share their screens to Mirror Wall. iPhones use AirPlay through each slot's
uxplay; Android phones use this small protocol instead, with the app in `android/`, and land in
the same tile, pop-out window, recording and OBS feed.

## Finding a slot

While a slot runs, Mirror Wall advertises it with Bonjour/mDNS as `_mirrorwall._tcp`, under the
slot's name ("Mirror Wall 2 · MacBook Air"), on its cast port: 7350 for slot 1, 7450 for slot 2,
and so on (the slot's AirPlay base port + 50). Networks that block multicast can still connect
by address.

## Messages

One TCP connection per phone. Every message is:

| Bytes | Meaning |
|---|---|
| 1 | Type |
| 4 | Payload length, big-endian |
| n | Payload |

Unknown types are skipped, so either side can add messages later.

| Type | Direction | Payload |
|---|---|---|
| `0x01` hello | phone → Mirror Wall | JSON: `protocol` (1), `name`, `model`, `deviceID` |
| `0x81` welcome | Mirror Wall → phone | JSON: `protocol` (from 0.93; absent means 1), `slot` (its name), `maxFrameRate` (30 or 60, View › Frame Rate Limit), `sharpPicture` (View › Sharper Picture: send H.265 up to 2160 pixels tall if the phone can) |
| `0x82` busy | Mirror Wall → phone | JSON: `reason`, shown on the phone; Mirror Wall then hangs up |
| `0x02` video | phone → Mirror Wall | 8-byte big-endian capture time in microseconds (phone's steady clock), then one H.264 or H.265 access unit in Annex B. Keyframes carry the parameter sets (H.265: VPS, SPS, PPS) in front, which is how Mirror Wall tells the codec. |
| `0x03` paused | phone → Mirror Wall | none; the phone's screen turned off |
| `0x04` resumed | phone → Mirror Wall | none |
| `0x05` heartbeat | phone → Mirror Wall | none; every 2 seconds |
| `0x06` bye | phone → Mirror Wall | none; the phone stopped sharing |
| `0x84` ping | Mirror Wall → phone | 8 bytes, sent back unchanged in a pong; Mirror Wall sends one per heartbeat |
| `0x07` pong | phone → Mirror Wall | the ping's 8 bytes; gives Stats for Nerds its round trip |
| `0x08` orientation | phone → Mirror Wall | 1 byte: quarter turns left from upright, as Android's display rotation (0 upright, 1 sideways with the phone's top on the left, 2 upside down, 3 top on the right). Sent when sharing starts and whenever it changes, from app 0.125; turns the slot's phone frame. Older Mirror Walls skip it; without it a sideways frame has its top on the left. |

The phone sends hello and waits for the answer before sending video. A slot that's showing a
phone (of either kind) answers busy. While an Android phone has a slot, the slot's uxplay is
stopped, so iPhones don't list it; when the phone leaves, the slot shows Disconnected and starts
a fresh uxplay, as after an iPhone. A slot showing a phone also withdraws its `_mirrorwall._tcp`
listing, so the app only lists free slots; the connected phone keeps its connection.

When the connection drops without a bye or busy (the slot restarted, for example to apply Sharper
Picture), the phone keeps its screen capture and reconnects to the same slot for up to a minute.

Since the December 2, 2026 app, once a ping has arrived on a connection, ten seconds with nothing from Mirror
Wall counts as a dropped connection too (a computer that went to sleep or left the network says
nothing), and the phone reconnects the same way. A Mirror Wall that never pings (0.90) is never
timed out. When pictures queue up faster than the network takes them, the phone drops the queued
pictures, lowers its bit rate (to a quarter of the usual at the lowest) and works back up once
the network has kept up for ten seconds.

Capture times become the 90 kHz RTP timestamps the rest of Mirror Wall uses, so Smoother Motion
and recording pace Android pictures the same way as iPhone ones.

## QR code

A slot's ⋯ menu › Android Address… (Mac and Windows) shows a QR code for the slot, with the typed
address under it. The code is a link, `mirrorwall://connect?host=192.168.4.23&host=10.0.0.5&port=7450
&name=Mirror%20Wall%202`: every IPv4 address the computer has (`host`, repeated), the slot's cast port
(`port`) and its name (`name`), values percent-escaped as UTF-8. Mirror Wall Cast scans it in the app
(Google's code scanner) or opens it from the camera app, tries each host's port for 1.5 seconds and
connects to the first that answers, then carries on exactly as if the address had been typed. The link
only says where the slot is: it carries no key or password and adds no security, and the connection
is as open as before. Readers ignore parameters they don't know.

## Compatibility

Every Mirror Wall Cast app has to work with every Mirror Wall (Mac or Windows) that speaks the
protocol, older or newer, and the other way round, because phones and computers get updated at
different times. So:

- The message layout (type, length, payload) never changes, and a message type never changes
  meaning or payload layout. Retired types are never reused.
- Both sides skip message types they don't know, and ignore JSON fields they don't know.
- New JSON fields are optional, and a missing one means what older versions did.
- `protocol` in hello and welcome is the newest version each side speaks; each side uses the
  lower of the two. A behaviour that needs both sides to agree (a new kind of video, for
  example) waits until both have said a version that has it. Version 1 is everything above.
- Nobody turns the other side away for its version. A phone with a newer version than Mirror
  Wall knows is welcomed as the newest version Mirror Wall knows.
- Version 1 stays supported for good: an app from now on must still work with Mirror Wall 0.90,
  and a Mirror Wall from now on with the Mirror Wall Cast 0.87 app.

The Mac tests (`CastProtocolTests`) and the Windows tests hold the version 1 messages exactly
as 0.90 sent them, so a change that breaks an older peer fails the build.
