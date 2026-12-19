#!/usr/bin/env python3
"""Exercise a local UxPlay build's legacy PIN pairing. Requires cryptography."""

import argparse
import base64
from contextlib import contextmanager
import hashlib
import os
from pathlib import Path
import plistlib
import pty
import secrets
import signal
import socket
import subprocess
import tempfile
import threading
import time

from cryptography.hazmat.primitives.asymmetric import ed25519, x25519
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

# SRP_NG_2048 from lib/srp.c, generator 2.
N = int(
    "AC6BDB41324A9A9BF166DE5E1389582FAF72B6651987EE07FC3192943DB56050A37329CBB4"
    "A099ED8193E0757767A13DD52312AB4B03310DCD7F48A9DA04FD50E8083969EDB767B0CF60"
    "95179A163AB3661A05FBD5FAAAE82918A9962F0B93B855F97993EC975EEAA80D740ADBF4FF"
    "747359D041D5C33EA71D281E446B14773BCA97B43A23FB801676BD207A436C6481F1D2B907"
    "8717461A5B9D32E688F87748544523B524B0D57D5EA77A2775D2ECFA032CFBDBF52FB37861"
    "60279004E57AE6AF874E7303CE53299CCC041C7BC308D82A5698F3A8D0C38271AE35F8E9DB"
    "FBB694B5C803D89F7AE435DE236D525F54759B65E372FCD68EF20FA7111F9E4AFF73", 16)
USER = "02:00:00:00:00:01"
PIN = "4821"
URL = "rtsp://127.0.0.1/1"
SETUP = dict(ekey=bytes(72), eiv=bytes(16), deviceID=USER, name="Test", model="iPhone17,1")
STREAMS = dict(streams=[dict(type=110, streamConnectionID=1234)])


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def srp(salt, server, pin):
    def raw(n):
        return n.to_bytes((n.bit_length() + 7) // 8, "big")

    def sha(*parts):
        return hashlib.sha1(b"".join(parts)).digest()

    def number(data):
        return int.from_bytes(data, "big")

    def padded_hash(a, b):
        return number(sha(a.to_bytes(256, "big"), b.to_bytes(256, "big")))

    a = secrets.randbits(256)
    A = pow(2, a, N)
    B = number(server)
    check(0 < B < N, "invalid server SRP public value")
    x = number(sha(salt, sha(f"{USER}:{pin}".encode())))
    # RFC 5054 pads only k and u here. Apple hashes the minimal secret twice.
    secret = raw(pow(B - padded_hash(N, 2) * pow(2, x, N), a + padded_hash(A, B) * x, N))
    key = sha(secret, bytes(4)) + sha(secret, b"\0\0\0\1")
    xor = bytes(i ^ j for i, j in zip(sha(raw(N)), sha(raw(2))))
    proof = sha(xor, sha(USER.encode()), salt, raw(A), raw(B), key)
    return raw(A), proof, sha(raw(A), proof, key), key


def aes_params(label, secret):
    def derive(kind):
        return hashlib.sha512(f"Pair-{label}-AES-{kind}".encode() + secret).digest()[:16]
    return derive("Key"), derive("IV")


class Client:
    def __init__(self, sock, reader):
        self.sock = sock
        self.reader = reader
        self.seq = 0

    def request(self, path, body=b"", method="POST", expect=200):
        self.seq += 1
        kind = "application/octet-stream"
        if isinstance(body, dict):
            body = plistlib.dumps(body, fmt=plistlib.FMT_BINARY)
            kind = "application/x-apple-binary-plist"
        header = (f"{method} {path} RTSP/1.0\r\nCSeq: {self.seq}\r\n"
                  f"Content-Type: {kind}\r\nContent-Length: {len(body)}\r\n\r\n")
        self.sock.sendall(header.encode() + body)
        status = self.reader.readline().split()
        check(len(status) >= 2 and status[0] == b"RTSP/1.0", f"{path} bad reply {status!r}")
        headers = {}
        while True:
            line = self.reader.readline()
            if line == b"\r\n":
                break
            name, value = line.split(b":", 1)
            headers[name.lower()] = value.strip()
        size = int(headers.get(b"content-length", 0))
        reply = self.reader.read(size)
        check(len(reply) == size, "truncated response")
        check(int(status[1]) == expect, f"{method} {path} expected {expect}, got {status[1].decode()}")
        return reply

    def enroll(self, identity, pin=PIN):
        self.request("/pair-pin-start")
        path = "/pair-setup-pin"
        challenge = plistlib.loads(self.request(path, dict(method="pin", user=USER)))
        public, proof, expected, secret = srp(challenge["salt"], challenge["pk"], pin)
        data = dict(pk=public, proof=proof)
        if pin != PIN:
            self.request(path, data, expect=470)
            return
        reply = plistlib.loads(self.request(path, data))
        check(reply["proof"] == expected, "bad server SRP proof")
        key, iv = aes_params("Setup", secret)

        def nonce(n):
            return iv[:-1] + bytes([(iv[-1] + n) % 256])

        aes = AESGCM(key)
        sealed = aes.encrypt(nonce(1), identity.public_key().public_bytes_raw(), None)
        reply = plistlib.loads(self.request(path, dict(epk=sealed[:-16], authTag=sealed[-16:])))
        return aes.decrypt(nonce(2), reply["epk"] + reply["authTag"], None)

    def verify(self, identity, server=None, bad_signature=False):
        ephemeral = x25519.X25519PrivateKey.generate()
        public = ephemeral.public_key().public_bytes_raw()
        data = b"\1\0\0\0" + public + identity.public_key().public_bytes_raw()
        path = "/pair-verify"
        if server is None:
            self.request(path, data, expect=470)
            # A rejected first step must leave no usable second step.
            self.request(path, bytes(68), expect=470)
            self.denied()
            return
        reply = self.request(path, data)
        check(len(reply) == 96, "missing pair-verify challenge")
        peer = reply[:32]
        secret = ephemeral.exchange(x25519.X25519PublicKey.from_public_bytes(peer))
        key, iv = aes_params("Verify", secret)
        stream = Cipher(algorithms.AES(key), modes.CTR(iv)).encryptor()
        signature = stream.update(reply[32:])
        ed25519.Ed25519PublicKey.from_public_bytes(server).verify(signature, peer + public)
        signed = bytes(64) if bad_signature else identity.sign(public + peer)
        self.request(path, bytes(4) + stream.update(signed), expect=470 if bad_signature else 200)

    def denied(self):
        self.request(URL, SETUP, "SETUP", 470)

    def admitted(self):
        # Exercise the control path only. No FairPlay content or video is sent.
        challenge = b"FPLY\3" + bytes(11)
        check(len(self.request("/fp-setup", challenge)) == 142, "missing fp-setup reply")
        setup = plistlib.loads(self.request(URL, SETUP, "SETUP"))
        check(setup["timingPort"] > 0, "missing timing port")
        streams = plistlib.loads(self.request(URL, STREAMS, "SETUP"))
        check(streams["streams"][0]["dataPort"] > 0, "missing video port")
        self.request(URL, method="RECORD")


@contextmanager
def receiver(binary, home):
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]  # UxPlay listens on the second TCP port.
    rc = home / "empty.rc"
    rc.touch()
    env = dict(os.environ, HOME=str(home), UXPLAYRC=str(rc), GST_REGISTRY=str(home / "gst.bin"))
    args = [binary, "-n", "Mirror Wall PIN test", "-nh", "-m", "02:00:00:00:00:02",
            "-p", f"{port-1},{port},{port-2}", "-as", "0", "-vs", "fakesink",
            "-pin", PIN, "-key", home / "server.pem", "-reg", home / "clients.reg"]
    master, slave = pty.openpty()
    log = bytearray()

    def drain():
        try:
            while chunk := os.read(master, 4096):
                log.extend(chunk)
        except OSError:  # PTY closed
            pass

    try:
        with os.fdopen(slave, "wb") as terminal:
            process = subprocess.Popen(args, env=env, cwd=home, stdin=subprocess.DEVNULL,
                                       stdout=terminal, stderr=terminal)
        try:
            threading.Thread(target=drain, daemon=True).start()

            @contextmanager
            def connect():
                deadline = time.monotonic() + 12
                while True:
                    check(process.poll() is None, "receiver exited: " + log[-600:].decode(errors="replace"))
                    try:
                        sock = socket.create_connection(("127.0.0.1", port), timeout=5)
                        break
                    except ConnectionRefusedError:
                        if time.monotonic() >= deadline:
                            raise
                        time.sleep(0.05)
                with sock, sock.makefile("rb") as reader:
                    yield Client(sock, reader)

            yield connect
        finally:
            process.kill()
            process.wait()
    finally:
        os.close(master)


def run(binary, home):
    failures = 0
    identity = ed25519.Ed25519PrivateKey.generate()
    other = ed25519.Ed25519PrivateKey.generate()
    register = home / "clients.reg"
    server = None

    @contextmanager
    def case(label):
        nonlocal failures
        try:
            with connect() as client:
                yield client
            print("PASS", label)
        except Exception as error:
            failures += 1
            print("FAIL", label, repr(error))

    with receiver(binary, home) as connect:
        with case("SETUP without pairing refused") as c:
            c.denied()
        with case("streams-only SETUP and control before verification refused") as c:
            c.request(URL, STREAMS, "SETUP", 470)
            c.request(URL, method="RECORD", expect=470)
            c.request(URL, method="SET_PARAMETER", expect=470)
        with case("plain pair-setup, pair-verify and SETUP refused") as c:
            c.request("/pair-setup", identity.public_key().public_bytes_raw(), expect=470)
            c.verify(identity)
        with case("unknown key, forced verify step two and SETUP refused") as c:
            c.verify(identity)
        with case("out-of-order and malformed pairing refused") as c:
            c.request("/pair-setup-pin", dict(epk=bytes(32), authTag=bytes(16)), expect=470)
            c.request("/pair-setup-pin", dict(pk=b"x", proof=b"x"), expect=470)
            c.request("/pair-verify", b"\1", expect=470)
            c.denied()
        with case("wrong PIN refused") as c:
            c.enroll(identity, "1234")
            c.verify(identity)
        with case("correct PIN, signed verification, both SETUPs and RECORD admitted") as c:
            server = c.enroll(identity)
            c.denied()
            c.verify(identity, server)
            c.admitted()
        with case("same key on a new connection admitted without PIN") as c:
            c.verify(identity, server)
            c.admitted()
        with case("remembered key with invalid signature refused") as c:
            c.verify(identity, server, bad_signature=True)
            c.denied()

    with receiver(binary, home) as connect:
        with case("restart, same server key and returning client admitted without PIN") as c:
            check(server is not None, "initial pairing failed")
            c.verify(identity, server)
            c.admitted()
        with case("different key after restart refused") as c:
            c.verify(other)

    register.write_bytes(b"")
    with receiver(binary, home) as connect:
        with case("cleared list refuses old key") as c:
            c.verify(identity)
        with case("PIN enrolls only the authenticated key before SETUP") as c:
            check(c.enroll(identity) == server, "server key changed")
            pk = base64.b64encode(identity.public_key().public_bytes_raw())
            check(register.read_bytes().startswith(pk + b","), "key not saved at PIN completion")
            c.verify(other)

    with receiver(binary, home) as connect:
        with case("re-enrolled key admitted on separate connection after restart") as c:
            c.verify(identity, server)
            c.admitted()
    return int(failures != 0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("uxplay", type=Path)
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    with tempfile.TemporaryDirectory(prefix="direct-pin-") as tmp:
        raise SystemExit(run(args.uxplay.resolve(), Path(tmp)))
