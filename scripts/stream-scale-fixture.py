"""Write a generated MKV with real media clusters past byte 100,000,000,000."""
from pathlib import Path
from sys import argv

source, destination = map(Path, argv[1:])
if source.stat().st_size > 32 * 1024 * 1024:
    raise SystemExit("Expected the small generated scale fixture")
data = source.read_bytes()

def vint(pos, identifier=False):
    byte = data[pos]
    if not byte:
        raise ValueError("Invalid EBML integer")
    width = 9 - byte.bit_length()
    value = int.from_bytes(data[pos:pos + width], "big")
    return (value if identifier else value & ((1 << (width * 7)) - 1), pos + width)

def elements(start, end):
    while start < end:
        code, pos = vint(start, True)
        size, body = vint(pos)
        stop = body + size
        if stop > end:
            raise ValueError("Element exceeds its parent")
        yield code, start, body, stop
        start = stop

def element(code, payload):
    ident = code.to_bytes((code.bit_length() + 7) // 8, "big")
    width = max(1, (len(payload).bit_length() + 7) // 7)
    return ident + (len(payload) | (1 << (width * 7))).to_bytes(width, "big") + payload

header, segment = list(elements(0, len(data)))
assert header[0] == 0x1A45DFA3 and segment[0] == 0x18538067
top = list(elements(segment[2], segment[3]))
info = next(data[node[1]:node[3]] for node in top if node[0] == 0x1549A966)
tracks = next(data[node[1]:node[3]] for node in top if node[0] == 0x1654AE6B)
original_cues = next(node for node in top if node[0] == 0x1C53BB6B)
clusters = [node for node in top if node[0] == 0x1F43B675]
assert clusters
relative_offsets = {}
payload_size = 0
for _, start, _, stop in clusters:
    relative_offsets[start - segment[2]] = payload_size
    payload_size += stop - start

def cues(cluster_base):
    def track_position(node):
        parts = []
        for ident, start, body, stop in elements(node[2], node[3]):
            if ident == 0xF1:
                old_offset = int.from_bytes(data[body:stop], "big")
                parts.append(element(ident, (cluster_base + relative_offsets[old_offset]).to_bytes(8, "big")))
            elif ident != 0xBF:
                parts.append(data[start:stop])
        return element(0xB7, b"".join(parts))
    points = []
    for node in elements(original_cues[2], original_cues[3]):
        if node[0] == 0xBB:
            pieces = []
            for child in elements(node[2], node[3]):
                if child[0] == 0xB7:
                    pieces.append(track_position(child))
                elif child[0] != 0xBF:
                    pieces.append(data[child[1]:child[3]])
            points.append(element(0xBB, b"".join(pieces)))
    return element(0x1C53BB6B, b"".join(points))

def seek_head(positions):
    fields = []
    for ident, pos in zip((0x1549A966, 0x1654AE6B, 0x1C53BB6B), positions):
        fields.append(element(0x4DBB, element(0x53AB, ident.to_bytes(4, "big")) +
                              element(0x53AC, pos.to_bytes(8, "big"))))
    return element(0x114D9B74, b"".join(fields))

start = header[3] + 12  # four-byte Segment ID and eight-byte VINT
cluster_start = 100_000_000_000 - start
seek_size = len(seek_head([0, 0, 0]))
index = seek_head([seek_size, seek_size + len(info), seek_size + len(info) + len(tracks)])
with destination.open("wb") as output:
    # NTFS does not make seek-created holes sparse automatically. Fail before
    # writing a large offset if the filesystem cannot mark this generated file.
    import os
    if os.name == "nt":
        import ctypes
        import msvcrt
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        control = kernel.DeviceIoControl
        control.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_void_p,
                            ctypes.c_ulong, ctypes.c_void_p, ctypes.c_ulong,
                            ctypes.POINTER(ctypes.c_ulong), ctypes.c_void_p]
        control.restype = ctypes.c_int
        returned = ctypes.c_ulong()
        if not control(msvcrt.get_osfhandle(output.fileno()), 0x900C4, None, 0,
                       None, 0, ctypes.byref(returned), None):
            raise OSError(ctypes.get_last_error(), "Cannot mark generated fixture sparse")
    output.write(data[:header[3]])
    output.write(bytes.fromhex("18538067"))
    output.write(((cluster_start + payload_size) | (1 << 56)).to_bytes(8, "big"))
    output.write(index + info + tracks + cues(cluster_start))
    while output.tell() < 100_000_000_000:
        span = min(512 * 1024 * 1024, 100_000_000_000 - output.tell())
        if span <= 9:
            raise ValueError("Insufficient room for final Void")
        output.write(bytes([0xEC]) + ((span - 9) | (1 << 56)).to_bytes(8, "big"))
        output.seek(span - 9, 1)
    for _, start, _, stop in clusters:
        output.write(data[start:stop])
