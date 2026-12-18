"""Regenerate the UnityPackage import index from reviewed local imports and pinned originals."""

import argparse
from dataclasses import astuple
import difflib
import json
from pathlib import Path
import subprocess
import tempfile

from Tools.UnityPackages import archives, overlay
from Tools.UnityPackages.lock import Asset, EDITS, HEADER, INDEX, apply_edits, read_inventory, read_sources, recipe_id
from Tools.UnityPackages.restore import PROJECT
from Tools.UnityPackages.sources import Downloads, sha256
from Tools.VpmPackages.restore import editor_open


def installed(project: Path):
    # Ignore owned code, generated build prefabs and the retired face system.
    names = subprocess.check_output(["git", "ls-files", "--others", "--ignored", "--exclude-standard",
                                     "-z", "--", "Assets"], cwd=project)
    paths, directories = {}, {}
    for raw in names.split(b"\0"):
        name = raw.decode("utf-8")
        if not name or name.startswith(("Assets/_Project/", "Assets/FacialTracking/", "Assets/prefab-id-")):
            continue
        if name == "Assets/FacialTracking.meta" or not name.endswith(".meta"):
            continue
        meta = project / name
        file = project / name[:-5]
        if not file.exists() or file.is_symlink() or meta.is_symlink() or file.is_junction():
            raise ValueError(f"Orphaned or linked entry: {name}")
        key = archives.guid(meta.read_bytes())
        if key in paths or key in directories:
            raise ValueError(f"Duplicate vendor GUID: {key}")
        if file.is_dir():
            style = "folder-crlf" if b"\r\n" in meta.read_bytes() else "folder-lf"
            entry = Asset(style, key, "-", sha256(meta), "-", "-", name[:-5])
            if entry.folder_meta() != meta.read_bytes():
                raise ValueError(f"Nonstandard folder settings: {name}")
            directories[key] = entry
        else:
            paths[key] = name[:-5]
    return paths, directories


def capture_edit(original: Path, installed_file: Path, recipes: dict):
    before, after = sha256(original), sha256(installed_file)
    if before == after:
        return before, after, "-"
    if installed_file.suffix not in {".meta", ".mat"} and installed_file.name != "SFX.prefab":
        raise ValueError(f"Keep edited content in Assets/_Project: {installed_file.name}")
    old, new = original.read_bytes(), installed_file.read_bytes()
    left = old.decode("utf-8").splitlines(keepends=True)
    right = new.decode("utf-8").splitlines(keepends=True)
    changes = difflib.SequenceMatcher(None, left, right, autojunk=False).get_opcodes()
    recipe = [[i, j-i, "".join(right[x:y])] for op, i, j, x, y in changes if op != "equal"]
    if apply_edits(old, recipe) != new:
        raise ValueError(f"Could not reproduce {installed_file.name}")
    key = recipe_id(recipe)
    recipes[key] = recipe
    return before, after, key


def capture(project: Path, booth: Path):
    paths, entries = installed(project)
    if not paths:
        raise ValueError("No installed vendor assets found. Restore the project before capturing changes.")
    origins, recipes = {}, {}
    sfx = {key: name for key, name in paths.items() if name.startswith(overlay.SFX_ROOT)}
    if sfx:
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            overlay.stage_sfx(project, sfx, folder)
            for key, path in sfx.items():
                _, data, change = capture_edit(folder / key, project / path, recipes)
                _, meta, meta_change = capture_edit(folder / (key + ".meta"), project / (path + ".meta"), recipes)
                entries[key] = Asset(overlay.SFX, key, data, meta, change, meta_change, path)
                del paths[key]
    # The fitted inputs have no vendor package to recapture. Preserve their reviewed pins.
    if (project / overlay.PIN).exists():
        for key, asset in read_inventory(project, fitted_only=True)[1].items():
            if key in paths or key in entries or any(sha256(project / name) != digest
                                                    for name, digest, _ in asset.files()):
                raise ValueError(f"Private input missing, modified or duplicated: {asset.path}")
            entries[key] = asset
    # Prefer the first copy only if both asset AND metadata match. Some full packs
    # contain the same resources as their companion material packages.
    with Downloads(None, booth) as downloads:
        for source, packages in read_sources(project).items():
            with downloads.fetch(source) as outer:
                for pkg in packages:
                    print("Checking", pkg.key, flush=True)
                    with archives.package(outer, source.name, pkg.members, pkg.sha256) as original, \
                            tempfile.TemporaryDirectory() as tmp:
                        scratch = Path(tmp)
                        selected = archives.unpack(original, paths, scratch, discover=True)
                        if not selected:
                            raise ValueError(f"No installed assets from {pkg.key}. Check the package selection.")
                        for key in selected:
                            path = paths[key]
                            raw, data, change = capture_edit(scratch / key, project / path, recipes)
                            raw_meta, meta, meta_change = capture_edit(
                                scratch / (key + ".meta"), project / (path + ".meta"), recipes)
                            if key in origins:
                                if (raw, raw_meta) != origins[key]:
                                    raise ValueError(f"Conflicting vendor copies of {path}")
                                continue
                            origins[key] = raw, raw_meta
                            entries[key] = Asset(pkg.key, key, data, meta, change, meta_change, path)
    missing = sorted(paths[k] for k in paths.keys() - origins.keys())
    if missing:
        raise ValueError(f"{len(missing)} assets missing from pins, including {missing[0]}")
    index = HEADER + "\n" + "".join("\t".join(astuple(a)) + "\n" for a in sorted(entries.values(), key=lambda a: a.path))
    lines = [f'  "{k}": [\n' + ",\n".join("    " + json.dumps(op, ensure_ascii=False) for op in value)
             + "\n  ]" for k, value in sorted(recipes.items())]
    return {INDEX: index, EDITS: "{\n" + ",\n".join(lines) + "\n}\n"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--booth-dir", type=Path, required=True)
    parser.add_argument("--write", action="store_true", help="Update the reviewed import index and overrides")
    args = parser.parse_args()
    if editor_open(PROJECT):
        parser.error("Close Unity before capturing its import settings")
    outputs = capture(PROJECT, args.booth_dir)
    for path, text in outputs.items():
        if args.write:
            (PROJECT / path).write_text(text, encoding="utf-8", newline="\n")
        elif (PROJECT / path).read_bytes() != text.encode("utf-8"):
            parser.error(f"{path} differs from installed asset selection or overrides")
    print("Verified the import selection and text overrides against pinned source packages.")


if __name__ == "__main__":
    main()
