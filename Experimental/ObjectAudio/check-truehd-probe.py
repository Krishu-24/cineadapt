import argparse
import hashlib
from pathlib import Path
import resource
import subprocess
import tempfile
import tarfile

project = Path(__file__).resolve().parents[2]
arguments = argparse.ArgumentParser()
arguments.add_argument("build", type=Path)
arguments.add_argument("--spatial-renderer", type=Path)
options = arguments.parse_args()
root = options.build.resolve(strict=True)
if root.parent != project / "CineAdaptBuild" or not root.name.startswith("truehd-check."):
    raise SystemExit("Use a generated TrueHD probe directory in CineAdaptBuild")
archive_path = root / "upstream.tar.gz"
with archive_path.open("rb") as archive_file:
    if hashlib.file_digest(archive_file, "sha256").hexdigest() != "ca0e034cb3b22263238f04acb2878b2fe9fd748663ce1809361cabda55d75b4b":
        raise SystemExit("The TrueHD source archive did not match the reviewed revision")
probe = root/"target/release/cineadapt-object-probe"
profile = root/"probe.sb"
profile.write_text(f'''(version 1)
(deny default)
(allow sysctl-read)
(allow system-info)
(allow file-read-metadata)
(allow signal (target self))
(allow file-read* (literal "/") (subpath "/System/Library") (subpath "/System/Volumes/Preboot/Cryptexes/OS")
                  (subpath "/usr/lib") (literal "{probe}") (literal "/dev/null"))
(allow file-map-executable (subpath "/System/Library") (subpath "/System/Volumes/Preboot/Cryptexes/OS")
                           (subpath "/usr/lib") (literal "{probe}"))
(allow process-exec (literal "{probe}"))
''')
def limits(output_limit=65_536):
    resource.setrlimit(resource.RLIMIT_CPU, (4, 5))
    resource.setrlimit(resource.RLIMIT_FSIZE, (output_limit, output_limit))
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))

tests = []
reference = root.parent/"truehd-atmos-reference.thd"
with reference.open('rb') as f:
    data = f.read(2_097_153)
if hashlib.sha256(data).hexdigest() != '020c9b9e67f80de105663af191740f8b60f550107c9f765b632f4cd5efb1c6ab':
    raise ValueError("Fixture mismatch")
tests.append(("FFmpeg TrueHD Atmos reference", data, True))
with tarfile.open(archive_path) as archive:
    for fixture in ('fba_atmos_dimtrim.mlp', 'fba_atmos_cbi.mlp', 'fba_atmos_obj.mlp', 'fba_192k_8ch.mlp'):
        suffix = '/truehd/tests/assets/'+fixture
        entry = next(e for e in archive.getmembers() if e.name.endswith(suffix))
        if not entry.isfile() or entry.size > 2_097_152:
            raise ValueError("Unexpected fixture")
        tests.append((fixture, archive.extractfile(entry).read(), 'atmos' in fixture))
tests.extend((('Truncated header', data[:3], False), ('Empty input', b'', False), ('Excess input', bytes(2_097_153), False)))
passed = True
for title, data, valid in tests:
    with (root/"probe.log").open('w+b') as log:
        result = subprocess.run(('/usr/bin/sandbox-exec','-f',str(profile),str(probe)),
                                input=data, stdout=log, stderr=log, timeout=6,
                                env={'PATH':'/usr/bin'}, cwd=root, preexec_fn=limits)
        log.seek(0)
        out = log.read(4096).decode('utf-8','replace').strip()
    clean = result.returncode == (0 if valid else 1) and (valid or "Error" in out)
    if title == "fba_atmos_cbi.mlp":
        clean &= "5440 frames" in out and "16 lanes" in out and "PCM digest 879b1139faf14378" in out
    elif valid:
        expected = {"FFmpeg TrueHD Atmos reference": 36, "fba_atmos_dimtrim.mlp": 132, "fba_atmos_obj.mlp": 64}
        clean &= f"{expected[title]} object position records" in out
    print(title, "OK" if clean else "FAILED", result.returncode, out)
    passed &= clean
if passed and options.spatial_renderer is not None:
    renderer = options.spatial_renderer.resolve(strict=True)
    with tempfile.TemporaryFile(dir=root) as source:
        subprocess.run(('/usr/bin/sandbox-exec', '-f', str(profile), str(probe), '--spatial-fixture'),
                       input=tests[0][1], stdout=source, timeout=6, check=True, cwd=root,
                       env={'PATH': '/usr/bin'}, preexec_fn=lambda: limits(1_048_576))
        source.seek(0)
        subprocess.run((str(renderer), '--decoded-fixture'), stdin=source, timeout=15,
                       check=True, env={'PATH': '/usr/bin'}, preexec_fn=limits)
raise SystemExit(0 if passed else 1)
