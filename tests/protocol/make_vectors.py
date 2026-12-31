"""Writes protocol-vectors.json: fixed inputs and the exact bytes Drop protocol v2 must produce for them.

A third implementation, written from the README and not from the apps' code, so Swift, C# and this must all agree.
    pip install cryptography
    python tests/protocol/make_vectors.py            write the file
    python tests/protocol/make_vectors.py --check    fail if the file is out of date

The private keys here are test keys, derived from labels. They're never used by the apps.
"""
import hashlib
import json
import os
import struct
import sys

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

PATH = os.path.join(os.path.dirname(os.path.abspath(__file__)), "protocol-vectors.json")
sha = lambda b: hashlib.sha256(b).digest()


def private(label):
    """A test key whose scalar is SHA-256 of the label (always below the P-256 order for these labels)."""
    return int.from_bytes(sha(label.encode()), "big")


def key(label):
    return ec.derive_private_key(private(label), ec.SECP256R1())


def public(k):
    return k.public_key().public_bytes(serialization.Encoding.X962, serialization.PublicFormat.UncompressedPoint)


def dh(a, b):
    return sha(a.exchange(ec.ECDH(), b.public_key()))


def handshake(name):
    """i = the side that dials, r = the side that answers. e = ephemeral, s = identity."""
    keys = {side: key(f"{name} {side}") for side in ("i.e", "i.s", "r.e", "r.s")}
    ie, is_, re, rs = keys["i.e"], keys["i.s"], keys["r.e"], keys["r.s"]
    ikm = dh(ie, re) + dh(is_, re) + dh(ie, rs)
    salt = sha(b"grimdrop2" + public(ie) + public(is_) + public(re) + public(rs))
    okm = HKDF(hashes.SHA256(), 68, salt, b"grimdrop2 keys").derive(ikm)
    code = "%06d" % (int.from_bytes(okm[64:], "big") % 1_000_000)
    return {
        "name": name,
        "private": {side: "%064x" % private(f"{name} {side}") for side in keys},
        "public": {side: public(k).hex() for side, k in keys.items()},
        "fingerprint": {"i": sha(public(is_)).hex()[:32], "r": sha(public(rs)).hex()[:32]},
        "i2r": okm[:32].hex(), "r2i": okm[32:64].hex(),
        "code": f"{code[:3]} {code[3:]}",
    }


def seal(k, counter, plaintext):
    body = AESGCM(k).encrypt(bytes(4) + struct.pack(">Q", counter), plaintext, None)
    return struct.pack(">I", len(body)) + body


def records():
    """What one direction sends, in order. `repeat` sends the same plaintext that many times; `record` is the last one."""
    k = sha(b"record key")
    steps = [
        ("accept", b"\x02{}", 1),
        ("file bytes", b"\x05" + bytes(range(256)), 1),
        ("audio packet", b"\x18" + struct.pack("<4h", 0, 1, -1, 32767), 1),
        ("Arabic and emoji", b"\x0c" + '{"id":"1","text":"سلام 👋"}'.encode(), 1),
        ("ping, past counter 255", b"\x0b{}", 300),
    ]
    out, counter = [], 0
    for name, plaintext, repeat in steps:
        counter += repeat
        out.append({"name": name, "plaintext": plaintext.hex(), "repeat": repeat,
                    "record": seal(k, counter - 1, plaintext).hex()})
    return {"key": k.hex(), "steps": out}


def messages():
    """Every field an app may read. Decoding and encoding again must keep all of them, with the same names."""
    m = lambda kind, **header: {"kind": kind, "header": header}
    return [
        m("hello", name="RS", v=2, e="BAEC", s="BAMC", caps=["clip", "power"]),
        m("offer", id="1", name="فيديو 1.mov", size=5_000_000_000),
        m("end", id="1", sha="ab" * 32),
        m("reject", id="1", reason="Not enough free space on RS."),
        m("done", id="2", stats={"cpu": 12.5, "ram": 9_000_000_000, "ramTotal": 17_179_869_184, "gpuName": "Test GPU",
                                 "gpu": 42.5, "gpuTemp": 56.5, "gpuPower": 120.25, "fan": 45.5,
                                 "vram": 3_000_000_000, "vramTotal": 12_884_901_888, "uptime": 22_320}),
        m("done", id="3", path="C:\\Users\\rs", text="Showing the first 2 of 3 items.",
          entries=[{"n": "Games", "d": True, "m": 1_760_000_000_000, "p": "D:\\Games"},
                   {"n": "a.zip", "d": False, "s": 5_000_000_000, "m": 1_760_000_000_000}]),
        m("clip", id="4", text="line 1\nline 2 \"quoted\" سلام 👋", ts=1_760_000_000_000),
        m("power", id="5", name="shutdown"),
        m("info", name="RS", macs=["AA:BB:CC:DD:EE:FF", "01:02:03:04:05:06"], bcast="192.168.1.255"),
        m("alert", name="GPU is hot", text="RS: GPU at 86°C."),
        m("status", phone={"model": "iPhone 15 Pro", "os": "iOS 26.2", "app": "1.0", "battery": 0.54, "charging": False,
                           "lowPower": True, "thermal": "nominal", "storageFree": 50_000_000_000,
                           "storageTotal": 256_000_000_000, "library": 7_000_000_000, "uptime": 1234.5, "call": "ringing"}),
        m("mic", id="6", name="start", rate=48_000),
        m("countdowns", id="7", name="pull", size=1),
        m("countdowns", id="8", name="push", text='{"v":1,"events":[],"deleted":{}}'),
        m("remote", id="9", name="on"),
    ]


def build():
    first = handshake("first")
    padded = next(h for h in (handshake(f"padded {n}") for n in range(1000)) if h["code"].startswith("0"))
    order = sorted(["iPhone", "RS", "rs", "a", "ab", "Z", "é", "سلام", "👋", "￿", "RS 2", ""], key=lambda s: s.encode())
    mac = bytes.fromhex("aabbccddeeff")
    return {
        "about": "Drop protocol v2 test vectors. Made by tests/protocol/make_vectors.py in alsh3la/GrimDrop; the copy in alsh3la/WZ must be identical.",
        "version": 2,
        "serviceType": "_grimdrop._tcp",
        "limits": {"chunk": 262_144, "maxHeader": 65_536, "maxRecord": 327_680},
        "kinds": {name: n for n, name in enumerate(
            "hello accept decline offer data end ready reject done failed ping clip power info stats shot alert boost "
            "list fetch status search mic audio countdowns remote".split(), 1)},
        "handshakes": [first, padded],
        "records": records(),
        "messages": messages(),
        "nameOrder": order,
        "wake": {"mac": "AA:BB:CC:DD:EE:FF", "packet": (b"\xff" * 6 + mac * 16).hex()},
    }


if __name__ == "__main__":
    text = json.dumps(build(), ensure_ascii=False, indent=1) + "\n"
    if "--check" in sys.argv:
        with open(PATH, encoding="utf-8", newline="") as f:
            if f.read() != text:
                sys.exit("protocol-vectors.json is out of date: run python tests/protocol/make_vectors.py")
        print("protocol-vectors.json is up to date")
    else:
        with open(PATH, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
