"""Download approved, pinned object-decoder build inputs; never run installers/hooks."""
from pathlib import Path
import concurrent.futures, hashlib, io, json, shutil, struct, tarfile, tomllib, urllib.request

root = Path(__file__).resolve().parents[2]
work = root / 'WindowsBuild' / 'objects'
work.mkdir(parents=True, exist_ok=True)
revision = '1f626f03c565b2fe71dab4a683c6fea61165cd03'
packages = {
    'cargo': 'cab2606cb2d0aa31c55d50512fe07a9f15e893227566fbeb448306760cd0d2bf',
    'rustc': '4cb1f3b578adc6541cbe13a6f85f1fd8c0ce643d90b506a36dee24c680864c67',
    'rust-std': '7c659bdc88646e7e1befa370881bd311be87b26f006933a28b40dcab2f7cc832',
}

def download(url, path, digest):
    if not path.exists():
        with urllib.request.urlopen(url, timeout=90) as response, path.open('wb') as out:
            shutil.copyfileobj(response, out)
    actual = hashlib.sha256(path.read_bytes()).hexdigest()
    if actual != digest:
        raise ValueError(f'Checksum mismatch: {path.name}')
    return path

def extract(archive, destination, prefix=None):
    with tarfile.open(archive) as tar:
        total = 0
        for member in tar:
            parts = Path(member.name).parts
            if not parts or any(p in ('..',) or ':' in p for p in parts) or Path(member.name).is_absolute():
                raise ValueError('Unsafe archive path')
            if member.isdir():
                continue
            content = member
            if member.issym() and member.name.endswith('/LICENSE') and member.linkname == '../LICENSE':
                content = tar.getmember(parts[0]+'/LICENSE')
                if not content.isfile(): raise ValueError('Invalid license link')
            elif not member.isfile():
                raise ValueError('Unsafe archive member')
            if content.size > 512*1024*1024:
                raise ValueError('Unsafe archive member')
            total += member.size
            if total > 2*1024*1024*1024:
                raise ValueError('Archive exceeds extraction budget')
            relative = parts
            if prefix:
                if len(parts) < 3 or parts[1] != prefix or parts[2] not in ('bin', 'lib'):
                    continue
                relative = parts[2:]
            target = destination.joinpath(*relative)
            target.parent.mkdir(parents=True, exist_ok=True)
            with tar.extractfile(content) as source, target.open('wb') as out:
                shutil.copyfileobj(source, out)

manifest = download('https://static.rust-lang.org/dist/channel-rust-1.95.0.toml', work/'channel-rust-1.95.0.toml', '821ff14e4c4a1cbe1e8915f35aff0a3fbbdf8d293ad48ab8f31e3b0440c581f9')
upstream = download(f'https://github.com/truehdd/truehdd/archive/{revision}.tar.gz', work/'upstream-reviewed.tar.gz', 'ca0e034cb3b22263238f04acb2878b2fe9fd748663ce1809361cabda55d75b4b')
release = tomllib.loads(manifest.read_text())

def component(name):
    spec = release['pkg'][name]['target']['x86_64-pc-windows-msvc']
    if spec['xz_hash'] != packages[name]:
        raise ValueError('Unexpected official component hash')
    archive = download(spec['xz_url'], work/f'{name}.tar.xz', packages[name])
    extract(archive, work/'toolchain', name if name != 'rust-std' else 'rust-std-x86_64-pc-windows-msvc')
    print(f'Verified official {name} 1.95.0', flush=True)

with concurrent.futures.ThreadPoolExecutor(max_workers=3) as pool:
    list(pool.map(component, packages))
extract(upstream, work)
source = work/f'truehdd-{revision}'
lock = tomllib.loads((source/'Cargo.lock').read_text())
by_name = {p['name']:p for p in lock['package']}
selected = set()
def visit(name):
    if name in selected: return
    selected.add(name)
    package = by_name[name]
    for dep in package.get('dependencies', []): visit(dep.split()[0])
for name in ('anyhow','oamd','bitstream-io','thiserror','log'): visit(name)

def crate(name):
    item = by_name[name]
    if not item.get('source','').startswith('registry+'):
        raise ValueError('Unexpected non-registry dependency')
    filename = f"{name}-{item['version']}"
    archive = download(f"https://static.crates.io/crates/{name}/{filename}.crate", work/f'{filename}.crate', item['checksum'])
    extract(archive, work/'vendor')
    directory = work/'vendor'/filename
    files = {p.relative_to(directory).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in directory.rglob('*') if p.is_file() and p.name != '.cargo-checksum.json'}
    (directory/'.cargo-checksum.json').write_text(json.dumps({'files':files,'package':item['checksum']}))
    return {'name':name,'version':item['version'],'sha256':item['checksum']}
with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
    registry = list(pool.map(crate, sorted(selected)))
print(f'Verified {len(registry)} registry archives against the reviewed upstream lock', flush=True)
(work/'registry-lock.json').write_text(json.dumps(registry, indent=2))

decoder = work/'decoder'
if not decoder.exists(): shutil.copytree(source/'truehd', decoder)
text = (decoder/'Cargo.toml').read_text()
text = '\n'.join(line for line in text.splitlines() if not line.startswith(('evo-protection =', 'hmac =', 'sha2 =')))+'\n'
(decoder/'Cargo.toml').write_text(text)
probe = work/'probe'
(probe/'src').mkdir(parents=True, exist_ok=True)
shutil.copyfile(root/'Streaming'/'TrueHDObjects.rs',probe/'src'/'lib.rs')
(probe/'Cargo.toml').write_text('''[package]
name = "cineadapt-objects"
version = "0.1.0"
edition = "2024"
[lib]
crate-type = ["cdylib"]
[dependencies]
truehd = { path = "../decoder" }
''')
home=work/'cargo-home'
home.mkdir(exist_ok=True)
vendor=(work/'vendor').as_posix()
(home/'config.toml').write_text(f'''[source.crates-io]
replace-with = "reviewed-local"
[source.reviewed-local]
directory = "{vendor}"
[net]
offline = true
''')
for directory in ('target','tmp'):
    (work/directory).mkdir(exist_ok=True)
print('Prepared source and offline vendor cache. No downloaded build hooks have run.', flush=True)
