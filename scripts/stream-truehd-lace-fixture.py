"""Add one timestamp-free TrueHD lace and place the audio tracks above stream index 31."""
from pathlib import Path
from runpy import run_path
from sys import argv

source, destination = map(Path, argv[1:])
if source.stat().st_size > 10 * 1024 * 1024:
    raise SystemExit("Expected the short generated TrueHD fixture")
helpers = run_path(str(Path(__file__).with_name("stream-hdr10plus-fixture.py")))
elements, element, rewrite = (helpers[name] for name in ("elements", "element", "rewrite"))
laced = False


def tracks(body):
    parts = []
    for ident, _, value in elements(body):
        if ident == 0xBF:
            continue
        if ident == 0xAE:
            fields = list(elements(value))
            number = next(content for kind, _, content in fields if kind == 0xD7)
            if number == b"\x02":
                if not any(kind == 0x86 and content == b"A_TRUEHD" for kind, _, content in fields):
                    raise ValueError("Expected TrueHD as track 2")
                for index in range(4, 36):
                    encoded = bytes([index])
                    parts.append(element(0xAE, element(0xD7, encoded) + element(0x73C5, encoded)
                                         + element(0x83, b"\x11") + element(0x86, b"S_TEXT/UTF8")))
                value = b"".join(element(kind, content) for kind, _, content in fields
                                 if kind not in {0xBF, 0x23E383})
        parts.append(element(ident, value))
    return element(0x1654AE6B, b"".join(parts))


def track_two(ident, value):
    return ident == 0xA3 and len(value) > 4 and value[0] == 0x82 and not value[3] & 0x06


def cluster(body):
    global laced
    parts = []
    nodes = list(elements(body))
    index = 0
    inserted = 0
    while index < len(nodes):
        ident, _, value = nodes[index]
        if not laced and index + 1 < len(nodes) and track_two(ident, value):
            next_ident, _, following = nodes[index + 1]
            if track_two(next_ident, following):
                time = int.from_bytes(value[1:3], "big", signed=True)
                next_time = int.from_bytes(following[1:3], "big", signed=True)
                if 0 <= next_time - time <= 1:
                    first = value[4:]
                    quotient, remainder = divmod(len(first), 255)
                    size = bytes([1]) + b"\xff" * quotient + bytes([remainder])
                    value = value[:3] + bytes([value[3] | 0x02]) + size + first + following[4:]
                    index += 1
                    inserted = 1
                    laced = True
        if ident != 0xBF:
            parts.append(element(ident, value))
        index += 1
    return element(0x1F43B675, b"".join(parts)), inserted


output = rewrite(source.read_bytes(), tracks, cluster)
if not laced:
    raise SystemExit("The generated fixture has no adjacent TrueHD access units to lace")
destination.write_bytes(output)
