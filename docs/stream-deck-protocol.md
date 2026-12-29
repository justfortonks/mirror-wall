# Stream Deck control protocol (version 1)

How Mirror Wall's Stream Deck plugin (`stream-deck/`) switches Stage scenes in the Mac and Windows
apps. Both apps behave the same.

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

The app answers with the state, and sends it again whenever anything in it changes (a scene switched,
renamed, added, deleted or moved, or the Stage opened or closed). It's always complete, and never sent
twice in a row unchanged.

```json
{"type":"state","protocol":1,"scenes":[{"id":"…","name":"Demo"}],"current":"…","stageOpen":true}
```

`scenes` is in the order of the Stage's buttons. `current` is the scene the Stage is set to, or null; it's on
screen only if `stageOpen` is true.

To switch scene (`request` is an integer the client picks, from 0 to 2147483647, returned in the answer):

```json
{"type":"switch","request":7,"scene":"…"}
{"type":"result","request":7,"ok":true}
{"type":"result","request":7,"ok":false,"error":"unknown-scene"}
```

Switching does what the scene's own button does, including putting a locked scene that's already
showing back as it was kept. If the Stage is closed it opens. If it's open, its window isn't raised or
given the keyboard focus, so the program being presented in stays in front.

Refusals, after which the app closes the connection:

```json
{"type":"error","error":"unsupported-protocol","protocol":1}
{"type":"error","error":"unauthorized"}
{"type":"error","error":"bad-message"}
```

`bad-message` covers a line that isn't a JSON object, is too long, or a first line that isn't a hello, or a switch with a missing or unusable field. The
protocol number is checked before the token.

## Why web pages can't use it

A page can only open HTTP connections (WebSocket included), whose first line isn't JSON, so the app hangs up
before reading anything else, and answers nothing a page could read. A page can't read the token
either. There are at most 8 connections at once.
