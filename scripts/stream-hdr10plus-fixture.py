"""Add known HDR10+ metadata to the small generated HDR10 regression fixture."""
from pathlib import Path
from sys import argv


def vint(data, position, identifier=False):
    initial = data[position]
    if not initial:
        raise ValueError("Invalid EBML integer")
    length = 9 - initial.bit_length()
    end = position + length
    if end > len(data):
        raise ValueError("Truncated EBML integer")
    value = int.from_bytes(data[position:end], "big")
    return (value if identifier else value & ((1 << (7 * length)) - 1)), end


def elements(data):
    offset = 0
    while offset < len(data):
        identifier, start = vint(data, offset, True)
        size, start = vint(data, start)
        end = start + size
        if end > len(data):
            raise ValueError("Element exceeds its parent")
        yield identifier, offset, data[start:end]
        offset = end


def element(identifier, body):
    ident = identifier.to_bytes((identifier.bit_length() + 7) // 8, "big")
    width = max(1, (len(body).bit_length() + 7) // 7)
    return ident + (len(body) | (1 << (width * 7))).to_bytes(width, "big") + body


def payload():
    # Version 1, one window. Target is 400 cd/m². Three MaxSCL values are 0.10000.
    fields = [(1, 8), (1, 2), (400, 27), (0, 1), (10000, 17), (10000, 17), (10000, 17),
              (3700, 17), (1, 4), (99, 7), (9800, 17), (20, 10), (0, 1),
              (1, 1), (1000, 12), (1300, 12), (2, 4), (450, 10), (740, 10), (0, 1)]
    integer = width = 0
    for value, bits in fields:
        integer = (integer << bits) | value
        width += bits
    padding = (-width) % 8
    return b"\xb5\x00\x3c\x00\x01\x04" + (integer << padding).to_bytes((width + padding) // 8, "big")


def prefix_sei():
    # Put a normal MaxCLL/MaxFALL SEI in the very same NAL to exercise selective filtering.
    static = bytes([144, 4, 3, 232, 1, 144])
    dynamic = payload()
    rbsp = static + bytes([4, len(dynamic)]) + dynamic + b"\x80"
    out = bytearray([0x4e, 1])
    zeroes = 0
    for value in rbsp:
        if zeroes == 2 and value <= 3:
            out.append(3)
            zeroes = 0
        out.append(value)
        zeroes = 0 if value else zeroes + 1
    return len(out).to_bytes(4, "big") + out


def mapping():
    return element(0x55EE, b"\x04") + element(0x41E4,
        element(0x41F0, b"\x04") + element(0x41E7, b"\x04"))


def tracks(body):
    parts = []
    for ident, _, value in elements(body):
        if ident == 0xAE and any(k == 0xD7 and v == b"\x01" for k, _, v in elements(value)):
            value += mapping()
        if ident != 0xBF:
            parts.append(element(ident, value))
    return element(0x1654AE6B, b"".join(parts))


def cluster(body, in_container):
    inserted = 0
    parts = []
    for ident, _, value in elements(body):
        # FFmpeg writes the generated fixture's first video track as track 1 without lacing.
        if ident == 0xA3 and len(value) >= 8 and value[0] == 0x81 and value[3] & 0x80:
            if value[3] & 0x06:
                raise ValueError("Expected an unlaced video fixture")
            if in_container:
                more = element(0xA6, element(0xEE, b"\x04") + element(0xA5, payload()))
                value = element(0xA1, value[:3] + bytes([value[3] & 0x7f]) + value[4:])
                value += element(0x75A1, more)
                ident = 0xA0
            else:
                value = value[:4] + prefix_sei() + value[4:]
            inserted += 1
        if ident != 0xBF:
            parts.append(element(ident, value))
    return element(0x1F43B675, b"".join(parts)), inserted


def cue_table(body, offsets):
    points = []
    for ident, _, value in elements(body):
        if ident != 0xBB:
            continue
        fields = []
        for key, _, content in elements(value):
            if key == 0xBF:
                continue
            if key == 0xB7:
                positions = []
                for field, _, number in elements(content):
                    if field in {0xBF, 0xF0}:
                        continue
                    if field == 0xF1:
                        number = offsets[int.from_bytes(number, "big")].to_bytes(8, "big")
                    positions.append(element(field, number))
                content = b"".join(positions)
            fields.append(element(key, content))
        points.append(element(ident, b"".join(fields)))
    return element(0x1C53BB6B, b"".join(points))


def rewrite(source, tracks_transform, cluster_transform):
    header, segment = list(elements(source))
    if header[0] != 0x1A45DFA3 or segment[0] != 0x18538067:
        raise ValueError("Expected generated Matroska fixture")
    segment_nodes = list(elements(segment[2]))
    parts, offsets = [], {}
    position = found = 0
    for kind, original_pos, body in segment_nodes:
        if kind == 0x1654AE6B and tracks_transform:
            encoded = tracks_transform(body)
        elif kind in {0x1549A966, 0x1654AE6B}:
            encoded = element(kind, b"".join(element(ident, value)
                for ident, _, value in elements(body) if ident != 0xBF))
        elif kind == 0x1F43B675:
            offsets[original_pos] = position
            encoded, count = cluster_transform(body)
            found += count
        else:
            continue
        parts.append(encoded)
        position += len(encoded)
    if not found:
        raise ValueError("Found no HEVC blocks to modify in generated fixture")
    cues = next(body for kind, _, body in segment_nodes if kind == 0x1C53BB6B)
    return element(header[0], header[2]) + element(segment[0], b"".join(parts) + cue_table(cues, offsets))


if __name__ == "__main__":
    source, destination = map(Path, argv[1:3])
    mode = argv[3]
    if mode not in {"in-band", "container"}:
        raise SystemExit("Expected in-band or container")
    if source.stat().st_size > 2 * 1024 * 1024:
        raise SystemExit("Expected the short generated HDR10 fixture")
    in_container = mode == "container"
    destination.write_bytes(rewrite(source.read_bytes(), tracks if in_container else None,
                                    lambda body: cluster(body, in_container)))
