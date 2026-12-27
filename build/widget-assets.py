"""The gallery games' assets (pictures, models, fonts): on ocivm0, not in git.

  python build/widget-assets.py pull [slug...]   download the packs into each game's assets/ folder
  python build/widget-assets.py pack [slug...]   zip assets/ again and write its address into meta.json
  python build/widget-assets.py push [slug...]   put the packs on the server (needs ssh access to ocivm0)

After changing a game's assets: bump the version in its meta.json, then pack, push and commit meta.json.
A published pack never changes: other assets make another name. Without a slug, a command does every game.
Only Python's standard library is used.
"""
import argparse, hashlib, json, re, shutil, subprocess, sys, tempfile, time, urllib.request, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GALLERY = ROOT / "src/Crew.App/WidgetGallery"
PACKS = ROOT / "bin/widget-assets"  # git-ignored
BASE = "https://ocivm0.tail663633.ts.net:10000/crew/"
HOST, FOLDER = "ocivm0", "/srv/crew-assets"
SLUG = re.compile(r"[a-z0-9][a-z0-9-]*")
BLOCK = re.compile(r'"assets"\s*:\s*\{[^{}]*\}')


def fail(text):
    sys.exit("widget-assets: " + text)


def sha256(path):
    with open(path, "rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def declared(gallery, slug):
    """The assets block of a game's meta.json, checked; None when it has none."""
    a = json.loads((gallery / slug / "meta.json").read_text("utf-8")).get("assets")
    if a is None:
        return None
    if not (re.fullmatch(r"[0-9a-f]{64}", str(a.get("sha256"))) and type(a.get("size")) is int and a["size"] > 0
            and a.get("url") == f"{BASE}{slug}-{a['sha256'][:16]}.zip"):
        fail(f"{slug}/meta.json: the assets block is not in the agreed form. Run pack again.")
    return a


def games(gallery, slugs):
    for s in slugs:
        if not SLUG.fullmatch(s) or not (gallery / s / "meta.json").is_file():
            fail(f"no gallery widget named {s}")
    return slugs or [m.parent.name for m in sorted(gallery.glob("*/meta.json"))
                     if (m.parent / "assets").is_dir() or declared(gallery, m.parent.name)]


def build(folder, target):
    """Zips a widget's assets/ folder. Equal files give an equal zip: sorted, one date, and stored as they are
    (webp, fonts and models barely compress, and a compressor's output differs between zlib versions)."""
    files = sorted((p.relative_to(folder).as_posix(), p) for p in (folder / "assets").rglob("*") if p.is_file())
    if not files:
        fail(f"{folder / 'assets'} is missing or empty. Run: python build/widget-assets.py pull {folder.name}")
    target.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(target, "w", zipfile.ZIP_STORED) as z:
        for name, path in files:
            entry = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            entry.create_system, entry.external_attr = 3, 0o100644 << 16
            z.writestr(entry, path.read_bytes())
    return sha256(target)


def declare(meta, block):
    """Writes the assets block into meta.json as text, so its escapes, layout and line endings stay as they are."""
    old = meta.read_bytes().decode("utf-8")
    nl = "\r\n" if "\r\n" in old else "\n"
    text = '"assets": {' + nl + f'    "url": "{block["url"]}",' + nl + f'    "sha256": "{block["sha256"]}",' + nl \
        + f'    "size": {block["size"]}' + nl + "  }"
    if BLOCK.search(old):
        new = BLOCK.sub(lambda _: text, old, count=1)
    else:
        end = old.rindex("}")
        new = old[:end].rstrip() + "," + nl + "  " + text + nl + old[end:]
    want = {**json.loads(old), "assets": block}
    if json.loads(new) != want:
        fail(f"{meta}: could not add the assets block")
    if new != old:
        meta.write_bytes(new.encode("utf-8"))
    return new != old


def pack(a):
    for slug in games(a.gallery, a.slugs):
        a.packs.mkdir(parents=True, exist_ok=True)
        part = a.packs / f"{slug}.part"
        digest = build(a.gallery / slug, part)
        name = f"{slug}-{digest[:16]}.zip"
        part.replace(a.packs / name)
        block = {"url": BASE + name, "sha256": digest, "size": (a.packs / name).stat().st_size}
        changed = declare(a.gallery / slug / "meta.json", block)
        print(f"{slug}: {name}, {block['size']:,} bytes" + (", meta.json updated (bump its version)" if changed else ", unchanged"))


def ssh(command):
    r = subprocess.run(["ssh", "-o", "BatchMode=yes", HOST, command], capture_output=True, text=True)
    if r.returncode:
        fail(f"{HOST}: {r.stderr.strip() or r.stdout.strip() or 'the command failed'}")
    return r.stdout.strip()


def push(a):
    for slug in games(a.gallery, a.slugs):
        block = declared(a.gallery, slug) or fail(f"{slug} has no assets block. Run pack first.")
        name = block["url"].removeprefix(BASE)
        file, there = a.packs / name, f"{FOLDER}/{name}"
        if ssh(f"test -e {there} && echo yes || echo no") == "yes":
            print(f"{slug}: {name} is already on the server")
        else:
            if not file.is_file() or sha256(file) != block["sha256"]:
                fail(f"{file} is missing or not what meta.json says. Run pack first.")
            # Uploaded beside the public folder and checked there. ln never replaces a file, so a published name can't change.
            part = f"/tmp/{name}.part"
            subprocess.run(["scp", "-q", "-o", "BatchMode=yes", str(file), f"{HOST}:{part}"], check=True)
            ssh(f"set -e; echo '{block['sha256']}  {part}' | sha256sum -c --quiet -; chmod 644 {part}; "
                f"ln {part} {there}; rm {part}")
        if ssh(f"sha256sum {there}").split()[0] != block["sha256"]:
            fail(f"{there} is not what meta.json says")
        with tempfile.TemporaryDirectory() as tmp:
            took = download(block, Path(tmp) / name)
        print(f"{slug}: {block['url']} answers with the right file ({block['size']:,} bytes, {took:.1f} s)")


def download(block, target):
    """Downloads a pack and checks its size and sha256; gives the seconds it took."""
    start, digest, size = time.monotonic(), hashlib.sha256(), 0
    request = urllib.request.Request(block["url"], headers={"User-Agent": "crew-widget-assets"})
    with urllib.request.urlopen(request, timeout=60) as r, open(target, "wb") as f:
        while chunk := r.read(1 << 20):
            size += len(chunk)
            if size > block["size"]:
                break
            digest.update(chunk)
            f.write(chunk)
    if size != block["size"] or digest.hexdigest() != block["sha256"]:
        fail(f"{block['url']}: the download is not the file meta.json names")
    return time.monotonic() - start


def unpack(file, folder):
    """Unzips a pack into folder. Every entry must be a plain file under assets/: nothing may land anywhere else."""
    with zipfile.ZipFile(file) as z:
        for e in z.infolist():
            parts = e.filename.split("/")
            if len(parts) < 2 or parts[0] != "assets" or any(p in ("", ".", "..") for p in parts) \
                    or re.search(r'[\\:*?"<>|\x00-\x1f]', e.orig_filename) or (e.external_attr >> 16) & 0o170000 not in (0, 0o100000):
                fail(f"{file.name}: unsafe entry {e.filename!r}")
        z.extractall(folder)


def pull(a):
    for slug in games(a.gallery, a.slugs):
        block = declared(a.gallery, slug)
        if not block:
            print(f"{slug}: no assets block, nothing to download")
            continue
        dest = (a.to or a.gallery) / slug / "assets"
        a.packs.mkdir(parents=True, exist_ok=True)
        # Prepared under bin/, so a stopped pull leaves nothing in the gallery.
        with tempfile.TemporaryDirectory(dir=a.packs) as tmp:
            tmp = Path(tmp)
            if dest.is_dir() and any(dest.iterdir()):
                if build(dest.parent, tmp / "now.zip") == block["sha256"]:
                    print(f"{slug}: already there")
                    continue
                if not a.force:
                    fail(f"{dest} has other files than the pack. Keep them with pack, or replace them with pull --force.")
            took = download(block, tmp / "pack.zip")
            unpack(tmp / "pack.zip", tmp)
            if dest.is_dir():
                shutil.rmtree(dest)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.move(tmp / "assets", dest)
        print(f"{slug}: {block['size']:,} bytes in {took:.1f} s")


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--gallery", type=Path, default=GALLERY, help="another gallery folder (tests)")
    p.add_argument("--packs", type=Path, default=PACKS, help="where the zips are made")
    sub = p.add_subparsers(dest="command", required=True)
    for name, run in (("pack", pack), ("push", push), ("pull", pull)):
        s = sub.add_parser(name)
        s.add_argument("slugs", nargs="*", metavar="slug")
        s.set_defaults(run=run)
        if name == "pull":
            s.add_argument("--to", type=Path, help="unpack into <folder>/<slug>/assets instead of the gallery")
            s.add_argument("--force", action="store_true", help="replace assets that differ from the pack")
    a = p.parse_args()
    a.run(a)


if __name__ == "__main__":
    main()
