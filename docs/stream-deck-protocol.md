# Stream Deck control protocol (version 1)

How Mirror Wall's Stream Deck plugin (`stream-deck/`) switches Stage scenes, controls standby, records
and takes screenshots in the Mac and Windows apps. Both apps behave the same.

## Finding the app

Settings › Wall & Stage › Stream Deck is off by default, and then nothing listens. While it's on, the
app listens on a TCP port of `127.0.0.1` that the system picks (so it can't clash with another
program), and writes where to find it to a file only the user can read:

- Mac: `~/Library/Application Support/Mirror Wall/stream-deck.json` (mode 0600)
- Windows: `%APPDATA%\Mirror Wall\stream-deck.json`

```json
{"protocol":1,"port":51234,"token":"<64 lowercase hex digits>"}
```

The token is 32 random bytes, new each time the service starts. The file is written (whole, by
renaming a finished file into place) once the port is listening, and deleted when the setting is
turned off or the app quits, unless it holds another copy's token by then. After a crash a stale
file can remain; its port no longer answers, or refuses the token.

## Messages

UTF-8 JSON objects, one per line, each ending in `\n`. A client's line is at most 4096 bytes. Unknown
fields and, after hello, unknown message types are ignored. IDs are lowercase UUIDs with hyphens; the
app accepts either case.

The client's first line must arrive within 5 seconds, or the app closes the connection:

```json
{"type":"hello","protocol":1,"token":"…"}
```

The app answers with the complete state and sends it again whenever it changes. This includes scene
changes, opening or closing the Stage, standby changes, and slot updates. It's never sent
twice in a row unchanged.

```json
{"type":"state","protocol":1,"scenes":[{"id":"…","name":"Demo"}],"current":"…","stageOpen":true,"standby":false,
 "slots":[{"id":1,"name":"Mirror Wall 1","showing":true,"recording":false,"problem":false}]}
```

(On one line; it's broken here to fit.)

`scenes` is in the order of the Stage's buttons. `current` is the scene the Stage is set to, or null.
The Stage shows that scene when `stageOpen` is true and standby is off.

`standby` is a boolean that reports whether standby is on, even while the Stage is closed. Apps that
support standby always send the field. An app from before standby was added omits `standby`. A client
must send the `standby` command only when the field is present.

`slots` is in the order of the wall. `id` is the slot's number, which stays the same when it's renamed. `showing` is
whether it has a current picture, live or paused. `recording` is whether recording is on for it, which can
be before a phone connects: it then records the phone that does. `problem` is whether its recording can't
be saved right now. An app from before recording was added sends no `slots`, and ignores the two
messages below; a client must not send them to it.

To switch scene (`request` is an integer the client picks, from 0 to 2147483647, returned in the answer):

```json
{"type":"switch","request":7,"scene":"…"}
{"type":"result","request":7,"ok":true}
{"type":"result","request":7,"ok":false,"error":"unknown-scene"}
```

Switching does what the scene's own button does, including putting a locked scene that's already
showing back as it was kept. If the Stage is closed it opens. If it's open, its window isn't raised or
given the keyboard focus, so the program being presented in stays in front. A scene switch during
standby changes which scene appears after standby ends. The standby screen stays in place.

To set standby:

```json
{"type":"standby","request":10,"on":true}
{"type":"result","request":10,"ok":true}
```

`on` is required and must be a boolean. It sets the requested standby state, so repeating the same
command leaves standby in that state. Turning standby on opens the Stage if it's closed. Turning it
off leaves a closed Stage closed.

To turn recording on or off, or take a screenshot, of one slot or, with `"slot":null`, of all of them:

```json
{"type":"record","request":8,"slot":null,"on":true}
{"type":"screenshot","request":9,"slot":1}
{"type":"result","request":9,"ok":false,"error":"no-picture"}
```

These do what the app's own Record All, Stop All Recordings, Screenshot All, and a slot's own buttons do, with the
same files and folders, no questions and no change of focus. `on` says what recording should become, so
sending the same thing twice changes nothing. Recording all of them is on for every slot there is, those without a
phone included; it counts as on while any slot is recording.

A screenshot is answered once its files are saved: `ok` if every slot that was showing was saved.
Errors: `unknown-slot`, `no-picture` (a screenshot with nothing showing), and `failed` (one or more
couldn't be saved, or the app is quitting).

Refusals, after which the app closes the connection:

```json
{"type":"error","error":"unsupported-protocol","protocol":1}
{"type":"error","error":"unauthorized"}
{"type":"error","error":"bad-message"}
```

`bad-message` covers invalid JSON objects, lines that are too long, a first line that isn't a hello,
and switch, standby, record or screenshot commands with a missing or unusable field. `slot` must be a
whole number or null. The protocol number is checked before the token.

## Why web pages can't use it

A page can only open HTTP connections (WebSocket included), whose first line isn't JSON, so the app hangs up
before reading anything else, and answers nothing a page could read. A page can't read the token
either. There are at most 8 connections at once.
