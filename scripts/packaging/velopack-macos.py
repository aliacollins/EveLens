"""Build a Velopack macOS update package from a signed bundle on Windows.

The pinned packer supplies UpdateMac. Inject before signing and pack after
notarization. The update feed and package are uploaded together.
"""
import re
import hashlib
import json
import os
import shutil
import sys
import zipfile

PACK_ID = "EveLens"


def nuspec_text(version: str, channel: str) -> str:
    # Field-for-field what PackageBuilder.GenerateNuspecContent emits for an
    # osx-arm64 pack of a pre-made .app bundle (title/description/authors
    # default to the pack id; mainExe is rewritten bundle-relative; channel
    # is lowercased; machineArchitecture from the RID; no osMinVersion).
    return (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd">\n'
        '<metadata>\n'
        f'<id>{PACK_ID}</id>\n'
        f'<title>{PACK_ID}</title>\n'
        f'<description>{PACK_ID}</description>\n'
        f'<authors>{PACK_ID}</authors>\n'
        f'<version>{version}</version>\n'
        f'<channel>{channel.lower()}</channel>\n'
        f'<mainExe>Contents/MacOS/{PACK_ID}</mainExe>\n'
        '<os>osx</os>\n'
        '<rid>osx-arm64</rid>\n'
        '<machineArchitecture>arm64</machineArchitecture>\n'
        '</metadata>\n'
        '</package>'
    )


def inject(bundle: str, version: str, channel: str, updater: str) -> None:
    macos_dir = os.path.join(bundle, "Contents", "MacOS")
    resources = os.path.join(bundle, "Contents", "Resources")
    if not os.path.isdir(macos_dir):
        raise SystemExit(f"not a .app bundle: {bundle}")
    shutil.copyfile(updater, os.path.join(macos_dir, "UpdateMac"))
    with open(os.path.join(resources, "sq.version"), "w", encoding="utf-8",
              newline="") as f:
        f.write(nuspec_text(version, channel))
    print(f"velopack-macos: injected UpdateMac + sq.version "
          f"({version}, channel {channel.lower()})")


def content_types_xml(staged_files) -> str:
    exts = sorted({os.path.splitext(p)[1].lstrip(".").lower()
                   for p in staged_files} - {""})
    lines = "\n".join(
        f'  <Default Extension="{e}" ContentType="application/octet" />'
        for e in exts)
    return (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">\n'
        '  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />\n'
        f'{lines}\n'
        '</Types>'
    )


def rels_xml() -> str:
    return (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">\n'
        f'  <Relationship Type="http://schemas.microsoft.com/packaging/2010/07/manifest" '
        f'Target="/{PACK_ID}.nuspec" Id="R1" />\n'
        '</Relationships>'
    )


def pack(bundle: str, version: str, channel: str, out_dir: str) -> None:
    channel = channel.lower()
    contents = os.path.join(bundle, "Contents")
    sq = os.path.join(contents, "Resources", "sq.version")
    if not os.path.isfile(sq):
        raise SystemExit("bundle has no sq.version — run `inject` before signing")
    with open(sq, encoding="utf-8") as f:
        nuspec = f.read()
    if nuspec != nuspec_text(version, channel):
        raise SystemExit(f"sq.version does not carry {version} — inject/pack mismatch")

    # entry name -> absolute source path, mirroring the vpk staging tree:
    # nuspec at root, ceremony files, the .app's Contents under lib/app/.
    entries = {}
    for cur, dirs, files in os.walk(contents):
        for name in dirs + files:
            path = os.path.join(cur, name)
            if os.path.islink(path) or os.path.isjunction(path):
                raise ValueError("Links are forbidden in the update bundle")
        for name in files:
            full = os.path.join(cur, name)
            rel = os.path.relpath(full, contents).replace(os.sep, "/")
            entries[f"lib/app/Contents/{rel}"] = full

    nupkg_name = f"{PACK_ID}-{version}-{channel}-full.nupkg"
    nupkg_path = os.path.join(out_dir, nupkg_name)
    os.makedirs(out_dir, exist_ok=True)
    staged_names = [f"{PACK_ID}.nuspec"] + list(entries)
    stamp = (1980, 1, 1, 0, 0, 0)  # vpk zeroes zip timestamps for determinism
    with zipfile.ZipFile(nupkg_path, "x", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        def put(name: str, data: bytes) -> None:
            info = zipfile.ZipInfo(name, date_time=stamp)
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
        put(f"{PACK_ID}.nuspec", nuspec.encode("utf-8"))
        put("[Content_Types].xml", content_types_xml(staged_names).encode("utf-8"))
        put("_rels/.rels", rels_xml().encode("utf-8"))
        for name in sorted(entries):
            with open(entries[name], "rb") as f:
                put(name, f.read())

    sha1, sha256 = hashlib.sha1(), hashlib.sha256()
    with open(nupkg_path, "rb") as f:
        while chunk := f.read(1 << 20):
            sha1.update(chunk)
            sha256.update(chunk)
    size = os.path.getsize(nupkg_path)

    feed = {"Assets": [{
        "PackageId": PACK_ID,
        "Version": version,
        "Type": "Full",
        "FileName": nupkg_name,
        "SHA1": sha1.hexdigest().upper(),
        "SHA256": sha256.hexdigest().upper(),
        "Size": size,
    }]}
    feed_path = os.path.join(out_dir, f"releases.{channel}.json")
    with open(feed_path, "x", encoding="utf-8", newline="") as f:
        json.dump(feed, f)
    print(f"velopack-macos: {nupkg_name} ({size / (1024.0 * 1024.0):.0f} MB) "
          f"+ releases.{channel}.json")


def main() -> None:
    if len(sys.argv) != 6:
        raise SystemExit("Expected operation, bundle, version, channel and updater or output path")
    cmd, bundle, version, channel, path = sys.argv[1:]
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-(?:alpha|beta)\.[0-9]+)?", version):
        raise SystemExit("Invalid version")
    if channel not in {"alpha-osx", "beta-osx", "stable-osx"}:
        raise SystemExit("Invalid update channel")
    if cmd == "inject":
        inject(bundle, version, channel, path)
    elif cmd == "pack":
        pack(bundle, version, channel, path)
    else:
        raise SystemExit("Unknown packaging operation")


if __name__ == "__main__":
    main()
