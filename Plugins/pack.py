"""Builds every add-on in this folder into one zip each, and the list of them (catalog.json): python Plugins/pack.py <where to>

The same code always gives the same zip, so Grim only downloads an add-on again when it changed."""
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
FIELDS = {"name", "about", "icon", "needs", "leaves", "shortcut", "panel", "shares"}


def pack(folder: pathlib.Path, out: pathlib.Path) -> dict:
    add_on = folder.name
    about = json.loads((folder / "plugin.json").read_text("utf-8"))
    if not re.fullmatch(r"[a-z][a-z0-9-]{1,39}", add_on) or add_on.endswith("hotkey"):
        raise SystemExit(f"{add_on}: an add-on's folder has a name of small letters, numbers and -")
    if set(about) - FIELDS or not {"name", "about", "icon", "needs"} <= set(about):
        raise SystemExit(f"{add_on}: plugin.json has {sorted(about)}")
    built = out / "build" / add_on
    subprocess.run(["dotnet", "build", str(folder), "-c", "Release", "-o", str(built), "-v", "q", "--nologo"], check=True)
    files = {"plugin.dll": built / "plugin.dll", "plugin.json": folder / "plugin.json"}
    files |= {f.relative_to(folder).as_posix(): f for f in (folder / "web").rglob("*") if f.is_file()}
    made = out / f"{add_on}.zip"
    with zipfile.ZipFile(made, "w") as z:
        for name, file in sorted(files.items()):
            data = file.read_bytes()
            if file.suffix in (".json", ".js", ".css", ".html"):
                data = data.replace(b"\r\n", b"\n")         # git on Windows
            entry = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            entry.compress_type, entry.create_system = zipfile.ZIP_DEFLATED, 0
            z.writestr(entry, data)
    data = made.read_bytes()
    sha = hashlib.sha256(data).hexdigest()
    # The fingerprint is in the name: a new version never takes the place of the file an older list still points to.
    final = made.rename(out / f"{add_on}-{sha[:12]}.zip")
    return {"id": add_on, **about, "file": final.name, "size": len(data), "sha256": sha}


def main():
    out = pathlib.Path(sys.argv[1]).resolve()
    out.mkdir(parents=True, exist_ok=True)
    for old in [*out.glob("*.zip"), *out.glob("catalog.json")]:
        old.unlink()
    catalog = [pack(f.parent, out) for f in sorted(HERE.glob("*/plugin.json"))]
    (out / "catalog.json").write_text(json.dumps(catalog, ensure_ascii=False, indent=1) + "\n", "utf-8", newline="\n")
    for a in catalog:
        print(f"{a['name']}: {a['file']}, {a['size'] / 1000:.0f} KB")


if __name__ == "__main__":
    main()
