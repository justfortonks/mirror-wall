# Mirror Wall Cast

How Android phones share their screens to Mirror Wall. iPhones use AirPlay through each slot's
uxplay; Android phones use this small protocol instead, with the app in `android/`, and land in
the same tile, pop-out window, recording and OBS feed.

Mirror Wall Lite offers one shared slot named `Mirror Wall - <computer name>` for AirPlay or
Android. Its Cast listener uses a free TCP port. Android connections always pair with a fresh
six-digit code shown in the window and share H.264 at up to 30 fps. Lite keeps its identity in
memory for the current launch, stores no codes or paired phones, and discards phone logs.

## Finding a slot

While a slot runs, Mirror Wall advertises it with Bonjour/mDNS as `_mirrorwall._tcp`, under the
slot's name ("Mirror Wall 2 · MacBook Air"), on its cast port: 7350 for slot 1, 7450 for slot 2,
and so on (the slot's AirPlay base port + 50). Networks that block multicast can still connect
by address.

On Mac, the Bonjour TXT key `ips` lists usable IPv4 addresses separated by commas and is refreshed
when the Mac's addresses change. On a slot tap, Android tries those addresses before the ones it
gets from discovery and puts self-assigned 169.254 addresses last.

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
| `0x01` hello | phone → Mirror Wall | JSON: `protocol` (1; 2 from the Mirror Wall Cast in release v0.214; 3 from the one in v0.224), `name`, `model`, `deviceID`, and from version 2 `secure` (see Pairing and encryption) |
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
| `0x85` secure | Mirror Wall → phone | Version 2, instead of welcome. JSON: `key`, `ephemeral`, `signature` (base64), `paired` (bool), `computer` (its name) |
| `0x09` pair commit | phone → Mirror Wall | Version 2: round number (1 byte), then a 32-byte commitment |
| `0x86` pair commit | Mirror Wall → phone | Version 2: round number, then a 32-byte commitment |
| `0x0A` pair reveal | phone → Mirror Wall | Version 2: round number, then the 16-byte nonce behind the phone's commitment |
| `0x87` pair reveal | Mirror Wall → phone | Version 2: round number, then the 16-byte nonce behind Mirror Wall's commitment |
| `0x0B` proof | phone → Mirror Wall | Version 2: the phone's signature (DER) over the second transcript |
| `0x0C` sealed | phone → Mirror Wall | Version 2: any other message, sealed (see below) |
| `0x0D` log | phone → Mirror Wall | Version 3: UTF-8 text, the end of the phone's own log (see Logs) |
| `0x88` sealed | Mirror Wall → phone | Version 2: any other message, sealed |

The phone sends hello and waits for the answer before sending video. Since the December 3, 2026 Mirror Wall,
a connection that hasn't said hello within ten seconds is closed, and a slot holds at most eight
connections at once (more are closed unanswered). The phone answers only 8-byte pings. A slot
that's showing a phone (of either kind) answers busy. While an Android phone has a slot, the slot's uxplay is
stopped, so iPhones don't list it; when the phone leaves, the slot shows Disconnected and starts
a fresh uxplay, as after an iPhone. A slot showing a phone also withdraws its `_mirrorwall._tcp`
listing, so the app only lists free slots; the connected phone keeps its connection.

The computer accepts incoming message payloads up to 64 KiB while the phone is saying hello,
pairing, or proving its key. A larger payload closes the connection. When the slot takes the phone,
the computer raises the limit to 16 MiB before sending welcome.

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

## Pairing and encryption

Version 2 adds optional pairing. On secure connections the phone and the computer each check the
other's key. The hello, including the phone's name, model, device ID, public keys and known-computer
fingerprints, travels unencrypted, as do all handshake messages through the proof. Encryption starts
after the proof. A plain connection uses welcome and carries on unencrypted as in version 1.

Each computer has one long-term key for all its slots, and each phone one of its own (in the
Android Keystore). All keys are P-256. A public key travels as its 65-byte uncompressed point,
base64 in JSON. Signatures are ECDSA with SHA-256, DER-encoded.

**Hello.** A version 2 phone adds `secure` to its hello: `key` (its long-term public key),
`ephemeral` (a public key made for this connection), `known` (for each computer it's paired with,
the first 8 bytes of SHA-256 of that computer's key, base64), and optionally `require: true` to
ask for a secure connection. Mirror Wall Cast 0.208 sent `require` from an "Only share with paired
computers" switch. The December 21, 2026 app sends it again when connecting to a computer it has
previously connected to encrypted, and refuses an unencrypted welcome from it. The app remembers the
slot name picked on the phone, the slot name in welcome, and the address it connected to, and
requires encryption for either slot name or the same host on any port. A phone whose keystore can't
make a key leaves `secure` out.

**The computer's choice.** It secures the connection if the hello has `secure` and protocol 2 or
more, and at least one of these is true:

- The computer requires pairing (Settings › Phones › Android phones › Require pairing, off by default).
- The phone sent `require: true`.
- The computer has the phone's key or device ID saved from pairing.

The secure answer says `paired: true` only when the computer has the offered key and the phone's
`known` lists the computer. A phone that forgot the computer, or a phone with a saved device ID and
a new key, pairs again with a code. With no usable secure offer (protocol below 2 or no `secure`),
the computer refuses with busy if it requires pairing or if it has the phone's device ID saved.
Otherwise it sends a plain welcome.

**Secure.** Instead of welcome, the computer sends `0x85` secure with its long-term `key`, an
`ephemeral` key of its own, `paired`, its name, and `signature`: its long-term key's signature
over transcript 1 = SHA-256("Mirror Wall Cast secure 1" ‖ length of the hello payload as 4 bytes
big-endian ‖ the hello payload exactly as sent ‖ computer key ‖ computer ephemeral key). The phone
checks the signature, and with `paired` true checks that it's paired with that key. Transcript 2 =
SHA-256(transcript 1 ‖ length of the signature as 4 bytes ‖ the signature).

**Pairing** (when `paired` is false). The computer shows a six-digit code, 0 to 999999, in a
window with a QR code of `mirrorwall://pair?code=123456`; the phone asks the person to scan it, or
type the digits. The code protects the pairing attempt from someone in the middle while it happens.
Someone who records the exchange can work out the code afterwards. Each try gets a new code, so
the old code cannot be used to pair again. The code's 20 low bits are checked one at a time, lowest
first, in 20 rounds. In round *i*, with bit *r* of the code:

1. The phone sends `0x09` [*i*] ‖ HMAC-SHA256(key: a fresh 16-byte nonce, "Mirror Wall Cast pair
   phone" ‖ phone key ‖ computer key ‖ [*i*, *r*]).
2. The computer answers `0x86` [*i*] ‖ the same with its own nonce and "Mirror Wall Cast pair
   computer".
3. The phone sends `0x0A` [*i*] ‖ its nonce; the computer checks the phone's commitment.
4. The computer sends `0x87` [*i*] ‖ its nonce; the phone checks the computer's commitment.

A check that fails ends pairing with busy ("That code doesn't match…") or the phone hanging up.
The computer gives the phone 150 seconds from secure to finish. The computer remembers a newly
paired phone's long-term key when the phone proves it holds the key and takes the slot.

While a code is showing, a newcomer that the slot would otherwise let in can take over if Require
pairing is off, or if both sides already recognize the newcomer as paired. The computer turns away
the phone that was pairing and closes its window. A slot blocks new pairings requested from the phone's side for five minutes
after someone at the computer cancels a pairing window, or after a pairing requested from the phone's
side times out. These are pairings started by `require`, a saved phone key, or a saved device ID while
Require pairing is off. A wrong code, a hangup, and takeover leave that timer alone. The block
applies only to pairings that need a code while Require pairing is off.

**Proof and keys.** The phone sends `0x0B` proof: its long-term key's signature over transcript
2; the computer checks it with the phone's key. Both then take ECDH of the two ephemeral keys (the
shared point's x coordinate) and run HKDF-SHA256 over it, with transcript 2 as the salt and "Mirror
Wall Cast keys 1" as the info, for 64 bytes: the first 32 are the phone-to-computer key, the rest
the computer-to-phone key.

**Sealed.** From the proof on, every message both ways, welcome and busy included, is sent inside
a sealed message (`0x0C` from the phone, `0x88` from the computer) whose payload is the whole
inner message (type, length, payload) sealed with AES-256-GCM: that direction's key, a 12-byte
nonce of 4 zero bytes and a counter (8 bytes big-endian) that starts at 0 for each direction and
goes up by one each message, no associated data, the 16-byte tag after the ciphertext. Anything
that doesn't open, or isn't sealed, ends the connection. A computer that turns the phone away
before the proof (busy, or a failed proof) sends busy unsealed.

**Older peers.** A version 1 computer ignores `secure` and sends a plain welcome. A phone that
required encryption refuses that welcome, including Mirror Wall Cast 0.208 with its switch on.
A version 1 phone can connect in plain mode when the computer's pairing setting and saved device
IDs allow it.

The Mac (`CastSecurityTests`), Windows (`CastSecurityTests`) and Android (`CastSecurityTest`)
tests check every step above against the same fixed values.

## Logs

From version 3 the phone sends the end of its own log to the computer, so nobody has to photograph
the phone's screen or share the log from the phone. It sends a `0x0D` log message right after
Mirror Wall's welcome (so every reconnect sends one too), and once more just ahead of its goodbye
when sharing ends, so the log says why. The app's Send Log to Computer button, usable while
sharing, sends one on demand with as much of the log as Mirror Wall keeps (up to 250 KB). Nothing
else tells the phone a connection is about to end: if it drops (the slot restarted, Wi-Fi went), the
phone can't send then, and the log goes with the next connection, since the log lives on in the
phone. The payload is plain UTF-8 text: at most the last 400 lines and 128 KB of the log (up to
5000 lines and 250 KB from the button), cut at a line. The phone sends it only if the welcome said `protocol`
3 or more; an older Mirror Wall would skip it, and a phone that never sends one is no problem for
a newer Mirror Wall. On a secure connection it is sealed like every other message.

Mirror Wall takes a log only from the phone that has the slot, keeps the last 256 KB of it, and
saves it in the folder its own logs are in (Mac `~/Library/Logs/MirrorWall`, Windows
`%LOCALAPPDATA%\Mirror Wall\Logs`) as `phone-<name>-<id>.log`, replacing that phone's last one: the
name is the phone's, with anything but letters, digits, spaces, `-` and `_` turned into `_`
(40 characters at most), and the id is the last four letters or digits of its `deviceID`, so
phones with the same name don't write over each other. A short header says whose log it is and
when it came. At most 50 phone logs are kept; the least recently updated go first.

Mirror Wall's Collect Logs… (Mac: File menu; Windows: Help menu) zips these, the slots' logs and
the last week of older ones into one file on the Desktop.

## QR code

A slot's ⋯ menu › Connection › Android Address… (Mac and Windows) shows a QR code for the slot, with the typed
address under it. An empty slot on the wall shows the same code over its waiting picture (never in its own
window, on the Stage or in the OBS feed; Settings › Phones › Android phones › Show a QR code on empty slots
turns it off). The code is a link, `mirrorwall://connect?host=192.168.4.23&host=10.0.0.5&port=7450
&name=Mirror%20Wall%202`: every IPv4 address the computer has (`host`, repeated), the slot's cast port
(`port`) and its name (`name`), values percent-escaped as UTF-8. Mirror Wall Cast scans it in the app
(Google's code scanner) or opens it from the camera app, tries each host's port for 1.5 seconds and
connects to the first that answers, then carries on exactly as if the address had been typed. The link
only says where the slot is. It carries no key or password, and the usual pairing rules apply.
Readers ignore parameters they don't know.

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
  Wall knows is welcomed as the newest version Mirror Wall knows. Either side may decline a
  connection that must be encrypted when the other can't provide that.
- Version 3 adds the log message. A phone sends it only to a Mirror Wall that said version 3,
  and a Mirror Wall that never gets one carries on as before.
- Version 1 stays supported. Mirror Wall Cast 0.87 still connects in plain mode with Require
  pairing off when its device ID is absent from the computer's paired phones. A newer phone
  still connects to Mirror Wall 0.90 when it accepts a plain welcome.
- Version 2 adds pairing and encryption. Mirror Wall still honours a phone's `require: true`,
  including the request from 0.208 with its switch on. Either a saved key or a saved device ID
  also keeps a capable phone on the secure path. An old phone with a saved device ID needs an
  update or must be forgotten before it can connect in plain mode with Require pairing off.
- Pairing takeover and the five-minute block change when a computer sends the existing busy
  message. Older phones already show its reason. The computer's 64 KiB limit before welcome
  covers the existing hello and handshake messages. The 16 MiB limit still applies after
  the slot takes the phone, including to video and logs. These rules leave the wire format
  and protocol version unchanged.

The Mac tests (`CastProtocolTests`) and the Windows tests hold the version 1 messages exactly
as 0.90 sent them, so a change that breaks an older peer fails the build.
