#!/usr/bin/env python3
"""Exercise the signed Mac Lite app on loopback. Requires Python cryptography and FFmpeg."""
import argparse
import base64
from contextlib import contextmanager
import hashlib
import hmac
import json
import os
from pathlib import Path
import queue
import re
import shlex
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

SERVICE = "_mirrorwall._tcp"
PHONE = "Cast Test Phone"
CURVE = ec.SECP256R1()

# The production receiver supervisor starts and stops this localhost stand-in for uxplay.
RECEIVER = '''
import socket
import sys

port = int(sys.argv[sys.argv.index("-p") + 1])
with socket.socket() as listener:
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind(("127.0.0.1", port))
    listener.listen()
    while True:
        phone, _ = listener.accept()
        with phone:
            if phone.recv(1) == b"a":
                print("connection request from Test iPhone (iPhone17,3) with deviceID = fixture", flush=True)
                phone.recv(1)
                print("Open connections: 0", flush=True)
'''


class Lines:
    def __init__(self, pipe):
        self.lines = queue.Queue()

        def read():
            for line in pipe:
                self.lines.put(line.strip())
            self.lines.put(None)

        threading.Thread(target=read, daemon=True).start()

    def wait(self, predicate, description, timeout=8):
        deadline = time.monotonic() + timeout
        while True:
            try:
                line = self.lines.get(timeout=max(0, deadline - time.monotonic()))
            except queue.Empty:
                raise TimeoutError(f"Timed out waiting for {description}") from None
            if line is None:
                raise AssertionError(f"Process exited while waiting for {description}")
            if predicate(line):
                return line

    def event(self, name, **fields):
        def matches(line):
            if not line.startswith("{"):
                return False
            event = json.loads(line)
            return event["event"] == name and all(event[key] == value for key, value in fields.items())
        return json.loads(self.wait(matches, name))


@contextmanager
def process(args, graceful=False, **options):
    with subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, **options) as child:
        try:
            yield child
        finally:
            if graceful:
                child.stdin.close()
                try:
                    child.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    pass
            if child.poll() is None:
                child.terminate()
                try:
                    child.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()


def frame(kind, payload=b""):
    return struct.pack(">BI", kind, len(payload)) + payload


def read_exactly(sock, size):
    parts = bytearray()
    while len(parts) < size:
        part = sock.recv(size - len(parts))
        if not part:
            raise EOFError("Cast socket closed")
        parts.extend(part)
    return bytes(parts)


def open_phone(port):
    sock = socket.create_connection(("127.0.0.1", port), timeout=5)
    sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    return sock


def read_frame(sock):
    kind, size = struct.unpack(">BI", read_exactly(sock, 5))
    return kind, read_exactly(sock, size)


def expect_closed(sock):
    try:
        assert sock.recv(1) == b"", "Connection sent unexpected data"
    except ConnectionResetError:
        pass


def expect_busy(sock, reason):
    kind, payload = read_frame(sock)
    assert kind == 0x82 and json.loads(payload)["reason"] == reason, "Unexpected refusal"
    expect_closed(sock)


def point(key):
    return key.public_key().public_bytes(serialization.Encoding.X962, serialization.PublicFormat.UncompressedPoint)


def b64(data):
    return base64.b64encode(data).decode()


def hello(sock, secure=None):
    entry = {"protocol": 3 if secure else 1, "name": PHONE, "model": "Test client", "deviceID": "cast-fixture"}
    if secure:
        entry["secure"] = secure
    data = json.dumps(entry).encode()
    sock.sendall(frame(0x01, data))
    return data


class Phone:
    def __init__(self, sock, identity, known=()):
        self.sock = sock
        self.identity = identity
        self.key = point(identity)
        self.ephemeral = ec.generate_private_key(CURVE)
        entry = hello(sock, {"key": b64(self.key), "ephemeral": b64(point(self.ephemeral)), "known": list(known)})
        kind, payload = read_frame(sock)
        assert kind == 0x85, "Expected the secure offer"
        offer = json.loads(payload)
        assert offer["paired"] is False, "Lite remembered a phone"
        self.computer = base64.b64decode(offer["key"])
        ephemeral = base64.b64decode(offer["ephemeral"])
        signature = base64.b64decode(offer["signature"])
        transcript = hashlib.sha256(b"Mirror Wall Cast secure 1" + struct.pack(">I", len(entry)) +
                                    entry + self.computer + ephemeral).digest()
        ec.EllipticCurvePublicKey.from_encoded_point(CURVE, self.computer).verify(
            signature, transcript, ec.ECDSA(hashes.SHA256()))
        self.transcript = hashlib.sha256(transcript + struct.pack(">I", len(signature)) + signature).digest()
        self.computer_ephemeral = ec.EllipticCurvePublicKey.from_encoded_point(CURVE, ephemeral)

    def round(self, number, code, bad=False):
        bit = code >> number & 1
        nonce = os.urandom(16)
        prefix = self.key + self.computer + bytes([number])
        commit = hmac.digest(nonce, b"Mirror Wall Cast pair phone" + prefix + bytes([bit]), "sha256")
        self.sock.sendall(frame(0x09, bytes([number]) + commit))
        kind, commitment = read_frame(self.sock)
        assert kind == 0x86 and len(commitment) == 33 and commitment[0] == number
        self.sock.sendall(frame(0x0A, bytes([number]) + nonce))
        if bad:
            expect_busy(self.sock, "That code doesn't match the one on the computer. Connect again to get a new code.")
            return
        kind, reveal = read_frame(self.sock)
        assert kind == 0x87 and len(reveal) == 17 and reveal[0] == number
        expected = hmac.digest(reveal[1:], b"Mirror Wall Cast pair computer" + prefix + bytes([bit]), "sha256")
        assert hmac.compare_digest(commitment[1:], expected), "Computer commitment failed"

    def pair(self, code, name):
        for number in range(20):
            self.round(number, code)
        proof = self.identity.sign(self.transcript, ec.ECDSA(hashes.SHA256()))
        self.sock.sendall(frame(0x0B, proof))
        secret = self.ephemeral.exchange(ec.ECDH(), self.computer_ephemeral)
        keys = HKDF(algorithm=hashes.SHA256(), length=64, salt=self.transcript,
                    info=b"Mirror Wall Cast keys 1").derive(secret)
        self.sender, self.receiver = AESGCM(keys[:32]), AESGCM(keys[32:])
        self.sent = self.received = 0
        kind, payload = self.read()
        assert kind == 0x81
        assert json.loads(payload) == {"slot": name, "protocol": 3, "maxFrameRate": 30, "sharpPicture": False}

    def send(self, kind, payload=b""):
        box = self.sender.encrypt(self.sent.to_bytes(12, "big"), frame(kind, payload), None)
        self.sent += 1
        self.sock.sendall(frame(0x0C, box))

    def read(self):
        kind, box = read_frame(self.sock)
        assert kind == 0x88
        message = self.receiver.decrypt(self.received.to_bytes(12, "big"), box, None)
        self.received += 1
        kind, size = struct.unpack(">BI", message[:5])
        assert len(message) == size + 5
        return kind, message[5:]


def displayed_code(events):
    code = events.event("pairing", phone=PHONE)["code"]
    assert re.fullmatch(r"[0-9]{3} [0-9]{3}", code), "Pairing code format differed"
    return int(code.replace(" ", ""))


def browse(events, action, name):
    def expected(line):
        fields = line.split(maxsplit=6)
        return len(fields) == 7 and fields[1] == action and fields[6] == name
    return events.wait(expected, f"Bonjour {action}").split(maxsplit=6)


def receiver_started(events):
    port = events.event("receiverStarted")["port"]
    deadline = time.monotonic() + 5
    while True:
        try:
            with open_phone(port):
                return port
        except ConnectionRefusedError:
            assert time.monotonic() < deadline, "The replacement receiver did not bind"
            time.sleep(0.05)


def check_closed_port(port):
    try:
        with open_phone(port):
            raise AssertionError("A stopped listener still accepts connections")
    except ConnectionRefusedError:
        pass


def sample_picture():
    # 320x240 H.264 IDR, with the left half video black and the right half video white.
    return subprocess.check_output([
        "ffmpeg", "-v", "error", "-f", "lavfi", "-i",
        "color=black:size=320x240,drawbox=x=160:y=0:w=160:h=240:color=white:t=fill",
        "-frames:v", "1", "-c:v", "libx264", "-preset", "ultrafast", "-f", "h264", "-"
    ])


def run(app, test_timeout, headless):
    sample = sample_picture()
    with tempfile.TemporaryDirectory(prefix="mirrorwall-lite-cast-proof-") as folder:
        stand_in = Path(folder) / "loopback-receiver"
        stand_in.write_text("#!/bin/sh\nexec " + shlex.join([sys.executable, "-c", RECEIVER]) + ' "$@"\n')
        stand_in.chmod(0o700)
        env = {**os.environ, "MIRRORWALL_LITE_CAST_TEST": "1", "MIRRORWALL_LITE_CAST_TEST_RECEIVER": str(stand_in)}
        args = [app, "--test-lite-cast"] + (["--headless"] if headless else [])
        with process(["/usr/bin/dns-sd", "-B", SERVICE, "local."]) as browser, process(
            args, graceful=True, env=env
        ) as child:
            exercise(child, Lines(browser.stdout), sample, test_timeout)


def exercise(child, discovered, sample, test_timeout):
    events = Lines(child.stdout)
    airplay = receiver_started(events)
    listening = events.event("castReady")
    port, name = listening["port"], listening["name"]
    assert name.startswith("Mirror Wall - ")
    registration = browse(discovered, "Add", name)
    assert int(registration[3]) in {socket.if_nametoindex("lo0"), 0xFFFFFFFF}, "Cast service advertised on a LAN interface"
    with process(["/usr/bin/dns-sd", "-L", name, SERVICE, "local."]) as lookup:
        resolved = Lines(lookup.stdout)
        resolved.wait(lambda line: f":{port}" in line, "Bonjour port")
        resolved.wait(lambda line: "ips=127.0.0.1" in line, "Bonjour ips TXT")
    print("Bonjour published the AirPlay name, Cast port and loopback ips record.")

    with open_phone(port) as sock:
        hello(sock)
        expect_busy(sock, f"{name} only takes Android phones paired with it. Update Mirror Wall Cast on this phone, then connect again to pair it.")

    identity = ec.generate_private_key(CURVE)
    with open_phone(port) as sock:
        phone = Phone(sock, identity)
        code = displayed_code(events)
        with open_phone(port) as other:
            hello(other)
            expect_busy(other, f"{name} is pairing with another phone. Try again in a minute.")
        phone.round(0, code ^ 1, bad=True)
        events.event("pairingEnded")

    with open_phone(port) as sock:
        Phone(sock, identity)
        displayed_code(events)
        sock.sendall(frame(0x0A, bytes(17)))
        expect_closed(sock)
        events.event("pairingEnded")
    print("Legacy hello, incorrect code, out-of-order pairing, and a concurrent pairing were refused.")

    with open_phone(airplay) as iphone:
        iphone.sendall(b"a")
        events.event("phase", phase="connecting")
        browse(discovered, "Rmv", name)
        with open_phone(port) as other:
            hello(other)
            expect_busy(other, f"{name} is showing Test iPhone.")
    airplay = receiver_started(events)
    events.event("phase", phase="disconnected")
    browse(discovered, "Add", name)
    print("An AirPlay connection took the single slot and temporarily withdrew Cast discovery.")

    with open_phone(port) as sock:
        phone = Phone(sock, identity)
        phone.pair(displayed_code(events), name)
        events.event("receiverStopped")
        events.event("phase", phase="connecting")
        check_closed_port(airplay)
        browse(discovered, "Rmv", name)
        with open_phone(port) as other:
            hello(other)
            expect_busy(other, f"{name} is showing another phone.")

        phone.send(0x0D, b"lite-cast-test: phone log must be discarded")
        phone.send(0x08, b"\x01")
        for pts in (1_000_000, 1_033_333, 1_066_667):
            phone.send(0x02, struct.pack(">q", pts) + sample)
        try:
            picture = events.event("picture")
        except TimeoutError:
            picture = None
        if picture:
            assert (picture["width"], picture["height"], picture["timestamp"]) == (320, 240, 90_000)
            assert picture["left"] <= 24 and picture["right"] >= 225, "Expected black and white halves"
            events.event("phase", phase="live")
            print(f"The decoder returned 320×240 with luma {picture['left']}/{picture['right']} "
                  f"and RTP timestamp {picture['timestamp']}.")
        else:
            print("No decoded picture arrived. Checking the remaining connection lifecycle.")
        phone.send(0x03)
        events.event("phase", phase="paused")
        phone.send(0x04)
        events.event("phase", phase="live" if picture else "connecting")
        phone.send(0x06)
        expect_closed(sock)
    airplay = receiver_started(events)
    events.event("phase", phase="disconnected")
    browse(discovered, "Add", name)
    print("20 rounds and proof yielded a secure H.264 welcome. Pause, resume, bye, receiver restart "
          "and Bonjour restoration passed.")

    known = b64(hashlib.sha256(phone.computer).digest()[:8])
    with open_phone(port) as sock:
        phone = Phone(sock, identity, known=[known])
        phone.pair(displayed_code(events), name)
        events.event("receiverStopped")
        events.event("phase", phase="connecting")
        browse(discovered, "Rmv", name)
        phone.send(0x05)
        kind, ping = phone.read()
        assert kind == 0x84 and len(ping) == 8
        phone.send(0x07, ping)
        started = time.monotonic()
        sock.settimeout(13)
        expect_closed(sock)
        assert 9.8 <= time.monotonic() - started < 12
    airplay = receiver_started(events)
    events.event("phase", phase="disconnected")
    browse(discovered, "Add", name)
    print("The same phone paired again. An answered ping enabled the ten-second silence timeout.")

    if test_timeout:
        with open_phone(port) as sock:
            Phone(sock, identity)
            displayed_code(events)
            started = time.monotonic()
            sock.settimeout(155)
            expect_busy(sock, "Pairing took too long. Connect again to get a new code.")
            elapsed = time.monotonic() - started
            assert 148 < elapsed < 155
            events.event("pairingEnded")
        print(f"The pairing prompt expired after {elapsed:.1f} seconds.")

    with open_phone(port) as pending:
        # Leave a connected socket open while quitting.
        child.stdin.close()
        assert child.wait(timeout=6) == 0
        expect_closed(pending)
    browse(discovered, "Rmv", name)
    check_closed_port(airplay)
    check_closed_port(port)
    print("Quit removed the Bonjour listing and closed the phone socket and both listening ports.")
    assert picture is not None, "VideoToolbox did not return the known fixture picture"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app", type=Path, default=Path("build/lite/MirrorWall Lite.app"))
    parser.add_argument("--check-pairing-timeout", action="store_true")
    parser.add_argument("--headless", action="store_true", help="Run without AppKit in a non-GUI session")
    args = parser.parse_args()
    run(args.app.resolve() / "Contents/MacOS/MirrorWallLite", args.check_pairing_timeout, args.headless)
