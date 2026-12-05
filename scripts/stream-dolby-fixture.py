"""Wrap the generated HDR10 test pattern with a synthetic Dolby metadata track."""
from pathlib import Path
from runpy import run_path
from sys import argv

helpers = run_path(str(Path(__file__).with_name("stream-hdr10plus-fixture.py")))
elements, element, rewrite = (helpers[name] for name in ("elements", "element", "rewrite"))


def track_data(profile, compatibility, enhancement):
    flags = (profile << 9) | (2 << 3) | 4 | (2 if enhancement else 0) | 1
    config = bytes([1, 0]) + flags.to_bytes(2, "big") + bytes([compatibility << 4]) + bytes(19)
    kind = b"dvvC" if profile == 8 else b"dvcC"
    return element(0x41E4, element(0x41A4, b"Dolby Vision configuration") +
                   element(0x41E7, kind) + element(0x41ED, config))


def tracks(body, profile, compatibility, enhancement):
    parts = []
    for ident, _, value in elements(body):
        if ident == 0xAE and any(k == 0xD7 and v == b"\x01" for k, _, v in elements(value)):
            value += track_data(profile, compatibility, enhancement)
        if ident != 0xBF:
            parts.append(element(ident, value))
    return element(0x1654AE6B, b"".join(parts))


def cluster(body, rpu, wrap_enhancement):
    parts, changed = [], 0
    for ident, _, value in elements(body):
        if ident == 0xA3 and len(value) >= 8 and value[0] == 0x81:
            if value[3] & 0x06:
                raise ValueError("Expected an unlaced video fixture")
            if wrap_enhancement:
                # Wrap a HEVC access unit delimiter to exercise EL removal without inventing FEL picture data.
                enhancement = bytes([0x7e, 1, 0x46, 1, 0x50])
                value += len(enhancement).to_bytes(4, "big") + enhancement
            value += len(rpu).to_bytes(4, "big") + rpu
            changed += 1
        if ident != 0xBF:
            parts.append(element(ident, value))
    return element(0x1F43B675, b"".join(parts)), changed


if __name__ == "__main__":
    source, rpu_file, destination = map(Path, argv[1:4])
    profile, compatibility, enhancement = {
        "8.1": (8, 1, False), "8.1-invalid": (8, 1, False), "5": (5, 0, False),
        "7-base": (7, 6, True), "7-invalid": (7, 0, True),
    }[argv[4]]
    if source.stat().st_size > 2 * 1024 * 1024 or not 3 <= rpu_file.stat().st_size <= 4096:
        raise SystemExit("Expected the short generated HDR10 fixture and bounded RPU")
    rpu = rpu_file.read_bytes()
    if argv[4] == "8.1-invalid":
        rpu = rpu[:-2] + bytes([rpu[-2] ^ 0x10]) + rpu[-1:]
    destination.write_bytes(rewrite(source.read_bytes(),
        lambda body: tracks(body, profile, compatibility, enhancement),
        lambda body: cluster(body, rpu, profile == 7)))
