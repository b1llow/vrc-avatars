"""Check the files of a checkout against their last committed Unity contracts."""

import argparse
from collections import Counter
from collections.abc import Callable
from dataclasses import dataclass
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys

from Tools.PublicProject import companion


MANIFEST = "Tools/AvatarRelease/selestia.json"
SELESTIA_AVATARS = "Assets/_Project/Selestia/Avatar"
MAIN_SCENE = f"{SELESTIA_AVATARS}/Original/Authoring/SelestiaPrivate.unity"
BASE_PREFAB = "Assets/_Project/Selestia/Base/Selestia Base.prefab"
ASSEMBLY = "Assets/_Project/Project.Editor.asmdef"
LEGACY_OWN = ("Assets/Editor", "Assets/SelestiaCustom", "Assets/ShinanoDanzai", "Assets/SelestiaVariants",
              "Assets/SelestiaPrivate.unity", "Assets/_Project/ShinanoDanzai")
OLD_LAYOUT = ("Assets/_Project/Editor", "Assets/_Project/Avatars", "Assets/_Project/SelestiaCustom",
              "Assets/_Project/SelestiaVariants", "Assets/_Project/Shinano/Custom", "Assets/_Project/SelestiaPrivate.unity")
GENERATED_DIRS = {
    "build", "builds", "library", "logs", "obj", "temp", "tmp",
    "usersettings", "facetrackingpreview", "memorycaptures", "recordings",
}
REPORT = re.compile(r"(?:.*-(?:validation|face-upload)|flight-checks)\.txt$", re.I)
GUID = re.compile(rb"^guid: ([a-f0-9]{32})\r?$", re.M)
BLUEPRINT = re.compile(r"avtr_[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}")
MA_MENU_ITEM_SCRIPT = b"fileID: 11500000, guid: 3b29d45007c5493d926d2cd45a489529"
MA_PARAMETERS_SCRIPT = b"fileID: 11500000, guid: 71a96d4ea0c344f39e277d82035bf9bd"
SDK_MENU_SCRIPT = b"fileID: -340790334, guid: 67cc4cb7839cd3741b63733d5adf0442"
EXPRESSION_SCRIPT = b"fileID: -1506855854, guid: 67cc4cb7839cd3741b63733d5adf0442"


@dataclass
class Tree:
    files: set[str]
    read: Callable[[str], bytes]


def git(root: Path, *args: str) -> bytes:
    return subprocess.check_output(["git", *args], cwd=root)


def names(raw: bytes) -> list[str]:
    return raw.rstrip(b"\0").decode("utf-8").split("\0") if raw else []


TEMPLATES = "Tools/AvatarRelease/Scenes/"


def logical_id(key: str) -> str:
    return f"__avatar_{key}__"


def logical_path(name: str) -> str:
    if name.startswith(TEMPLATES) and name.endswith(".unity"):
        return "Assets/_Project/" + name[len(TEMPLATES):]
    return name


def logical_tree(files, read) -> Tree:
    # Scene templates are reviewed at the same logical path as the private working scenes.
    paths = {}
    for name in files:
        key = logical_path(name)
        if key in paths and paths[key] != name:
            raise ValueError(f"Cannot track both a bound scene and its template: {key}")
        paths[key] = name
    return Tree(set(paths), lambda name: read(paths[name]))


def working_tree(root: Path) -> Tree:
    paths = names(git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard"))
    if (root / companion.PIN).exists() and not companion.declared(root):
        paths.extend(companion.manifest(root)["files"])
    return logical_tree({p for p in paths if (root / p).is_file()}, lambda p: (root / p).read_bytes())


def base_tree(root: Path, rev: str) -> Tree:
    paths = names(git(root, "ls-tree", "-rz", "--name-only", rev))
    return logical_tree(paths, lambda p: git(root, "show", f"{rev}:{p}"))


def changed_paths(root: Path, rev: str) -> tuple[set[str], dict[str, str]]:
    # NUL-delimited operands also preserve tabs, non-ASCII and quoted filenames.
    fields = iter(names(git(root, "diff", "--name-status", "-z", "--find-renames", rev)))
    changed, renamed = set(), {}
    for status in fields:
        path = next(fields)
        if status.startswith("R"):
            old, path = path, next(fields)
            renamed[path] = old
        changed.add(path)
    changed.update(names(git(root, "ls-files", "-zo", "--exclude-standard")))
    return {logical_path(p) for p in changed}, {logical_path(k): logical_path(v) for k, v in renamed.items()}


def unity_path(path: str) -> bool:
    parts = PurePosixPath(path).parts
    return parts[0] == "Assets" and all(
        not part.startswith(".") and not part.endswith("~") for part in parts
    )


def asset_guids(tree: Tree, issues: list[str]) -> dict[str, bytes]:
    assets = {p for p in tree.files if unity_path(p)}
    directories = {str(parent) for p in assets for parent in PurePosixPath(p).parents}
    imported = (assets | directories) - {"Assets", "."}
    guids = {}
    owners = {}
    for path in sorted(imported):
        if not path.endswith(".meta"):
            if path + ".meta" not in assets:
                issues.append(f"{path}: missing .meta")
            continue
        target = path[:-5]
        if target not in imported:
            issues.append(f"{path}: missing asset or directory")
        matches = GUID.findall(tree.read(path))
        if len(matches) != 1:
            issues.append(f"{path}: expected one Unity GUID")
            continue
        guid = guids[target] = matches[0]
        if guid in owners:
            issues.append(f"{path}: GUID also used by {owners[guid]}")
        owners[guid] = path
    return guids


def scene_blueprints(data: bytes) -> Counter:
    # Unity serializes the field directly or as a PrefabInstance modification.
    fields = re.findall(
        rb"(?m)^ +(?:blueprintId: |propertyPath: blueprintId\r?\n +value: )(avtr_[\w-]+|__avatar_[\w-]+__)\r?$",
        data,
    )
    return Counter(fields)


def manifest_ids(data: bytes) -> dict[str, str]:
    manifest = json.loads(data)
    if manifest["profile"] != "selestia":
        raise ValueError("expected selestia profile")
    ids = {}
    logical = manifest.get("version") == 2
    for target in manifest["targets"]:
        key = target["key"]
        if logical and set(target) != {"key"}:
            raise ValueError("Release identities must be stored locally")
        blueprint = logical_id(key) if logical else target["blueprintId"]
        if (not isinstance(key, str) or not re.fullmatch("[A-Za-z0-9_-]{1,48}", key)
                or not logical and not BLUEPRINT.fullmatch(blueprint)):
            raise ValueError(f"invalid target {key!r}")
        if key in ids or blueprint in ids.values():
            raise ValueError(f"duplicate target key or blueprint for {key}")
        ids[key] = blueprint
    if "Original" not in ids:
        raise ValueError("missing Original target")
    return ids


def check_avatar_scenes(tree: Tree, guids: dict[str, bytes], targets: dict[str, str]) -> list[str]:
    """A release must open from its own scene, base and menus without a local generation cache."""
    issues = []
    outfits = {guid for path, guid in guids.items()
               if path.startswith("Assets/_Project/Selestia/Outfit/") and path.endswith(".prefab")}
    def check(scene: str, key: str, blueprint: str, *prefabs: str) -> None:
        if scene not in tree.files:
            issues.append(f"{scene}: missing maintained avatar scene")
            return
        folder = str(PurePosixPath(scene).parent)
        data = tree.read(scene)
        if scene_blueprints(data) != Counter([blueprint.encode()]):
            issues.append(f"{scene}: expected exactly the {key} blueprint from {MANIFEST}")
        references = set(re.findall(rb"guid: ([a-f0-9]{32})", data))
        menus = (f"{folder}/Menus/{name}.asset" for name in ("Menu", "Parameters", "Animes", "Settings", "Avatar Extra"))
        for path in (*prefabs, *menus):
            if path not in tree.files or guids.get(path) not in references:
                issues.append(f"{scene}: missing tracked dependency or reference to {path}")
        # A composition may wear several garments. The avatar key does not identify a garment.
        if scene != MAIN_SCENE and not outfits.intersection(references):
            issues.append(f"{scene}: no reference to a tracked Selestia outfit prefab")

    for key, blueprint in targets.items():
        check(f"{SELESTIA_AVATARS}/{key}/{key}.unity", key, blueprint, BASE_PREFAB)
    authoring = f"{SELESTIA_AVATARS}/Original/Authoring"
    check(MAIN_SCENE, "Original", targets["Original"],
          f"{authoring}/Base/Selestia Base.prefab", f"{authoring}/Outfit/Original.prefab")
    return issues


def saved_parameters(data: bytes) -> Counter:
    """Keep sync contracts for every saved declaration, including multiple roots in a scene."""
    result = Counter()
    for component in re.split(rb"(?m)^--- !u!", data):
        if EXPRESSION_SCRIPT in component:
            start = rb"(?m)^  - name: "
            keys = (b"valueType", b"bitWidth", b"networkSynced", b"flippedRepresentation")
        elif MA_PARAMETERS_SCRIPT in component:
            start = rb"(?m)^  - nameOrPrefix: "
            keys = (b"syncType", b"bitWidth", b"localOnly", b"representation")
        else:
            continue
        for parameter in re.split(start, component)[1:]:
            name = parameter.splitlines()[0].strip()
            fields = dict(re.findall(rb"(?m)^    (\w+): ([^\r\n]*)\r?$", parameter))
            if name and fields.get(b"saved") == b"1":
                result[(name, keys[0], *(fields.get(key) for key in keys))] += 1
    return result


def menu_values(data: bytes, names: set[bytes]) -> Counter:
    """Pair saved selector values with their menu labels in Unity text assets."""
    choices = Counter()
    if not names or (MA_MENU_ITEM_SCRIPT not in data and SDK_MENU_SCRIPT not in data):
        return choices
    for component in re.split(rb"(?m)^--- !u!", data):
        if MA_MENU_ITEM_SCRIPT in component:
            controls = re.split(rb"(?m)^  Control:\r?\n    name: ", component)[1:]
        elif SDK_MENU_SCRIPT in component:
            controls = re.split(rb"(?m)^  - name: ", component)[1:]
        else:
            continue
        for control in controls:
            selection = re.search(rb"(?m)^    parameter:\r?\n      name: ([^\r\n]+)\r?\n    value: ([^\r\n]+)", control)
            if selection and selection[1] in names:
                choices[(selection[1], control.splitlines()[0], selection[2])] += 1
    return choices


def missing_choices(before: Counter, after: Counter) -> list[str]:
    added = after - before
    labels = {(name, label) for name, label, _ in added}
    values = Counter()
    for (name, _, value), count in added.items():
        values[name, value] += count
    failures = []
    for (name, label, value), count in (before - after).items():
        # Match unchanged copies first. A renamed choice must keep its value and leave its old label unused by new choices.
        if (name, label) in labels or values[name, value] < count:
            failures.append(f"saved choice {name.decode()!r} lost its mapping for value {value.decode()}")
        values[name, value] -= count
    return failures


def sdk_menu_choices(tree: Tree, names: set[bytes] | None = None) -> tuple[set[bytes], Counter]:
    # The SDK stores saved parameters and controls in separate assets. Compare all pages together so a
    # menu can be reorganized without changing what a previously saved number selects.
    pages = []
    saved = set()
    for path in sorted(tree.files):
        if not path.startswith("Assets/_Project/") or not path.endswith(".asset"):
            continue
        data = tree.read(path)
        if names is None and EXPRESSION_SCRIPT in data:
            saved.update(key[0] for key in saved_parameters(data))
        if SDK_MENU_SCRIPT in data:
            pages.append(data)
    if names is None:
        names = saved
    return names, sum((menu_values(data, names) for data in pages), Counter())


def moved_from(path: str, renamed: dict[str, str]) -> str:
    """Return the previous path of an asset, or the path itself when it did not move."""
    if path in renamed:
        return renamed[path]
    source = renamed.get(path + ".meta")
    if source is None:
        return path
    # Git pairs .meta files by text similarity, which also matches unrelated folders. Trust a .meta-only
    # rename when the folder's contents moved with it.
    old = source[:-5]
    if any(new.startswith(path + "/") and prior.startswith(old + "/") and new[len(path):] == prior[len(old):]
           for new, prior in renamed.items()):
        return old
    return path


def problems(tree: Tree, previous: Tree | None, changed: set[str], renamed: dict[str, str]) -> list[str]:
    issues = []
    for name in sorted(tree.files):
        parts = PurePosixPath(name.lower()).parts
        if (parts[0] in GENERATED_DIRS or name.lower().endswith((".vrca", ".vrcw"))
                or (len(parts) == 1 and REPORT.fullmatch(parts[0]))):
            issues.append(f"{name}: generated output in source control")
        elif parts[0] == "packages" and len(parts) > 2:
            issues.append(f"{name}: restored VPM package in source control")
        elif any(name in (old, old + ".meta") or name.startswith(old + "/") for old in OLD_LAYOUT):
            issues.append(f"{name}: obsolete project layout")
        elif name.startswith("Assets/_Project/") and "validation" in parts[4:]:
            issues.append(f"{name}: keep independent checks in <model>/Validation or Tools/Validation")
        elif name.startswith("Assets/_Project/") and name.endswith(".unity") and (
                len(parts) < 5 or parts[2] in ("common", "tools") or parts[3] != "avatar" or "outfit" in parts):
            issues.append(f"{name}: keep avatar scenes in Assets/_Project/<model>/Avatar, outside the fitted outfit")
        elif any(name in (old, old + ".meta") or name.startswith(old + "/") for old in LEGACY_OWN):
            issues.append(f"{name}: own content outside Assets/_Project")

    legacy_ids = {}
    guids = asset_guids(tree, issues)
    required_files = [MANIFEST, ASSEMBLY, "ProjectSettings/ProjectVersion.txt"]
    if companion.PIN.as_posix() in tree.files and MAIN_SCENE not in tree.files:
        # A public checkout contains authenticated metadata for the protected scenes.
        try:
            from Tools.AvatarRelease import bindings
            private = json.loads(tree.read(companion.PIN.as_posix()))["files"]
            selestia = manifest_ids(tree.read(MANIFEST))
            for key, token in selestia.items():
                scene = f"{SELESTIA_AVATARS}/{key}/{key}.unity"
                if token != logical_id(key) or bindings.template(scene).as_posix() not in private:
                    issues.append(f"{key}: missing neutral template pin")
            if bindings.template(MAIN_SCENE).as_posix() not in private:
                issues.append(f"{MAIN_SCENE}: missing authoring scene pin")
        except (KeyError, TypeError, ValueError) as exc:
            issues.append(f"Invalid private input catalog: {exc}")
    else:
        required_files.append(MAIN_SCENE)
    for required in required_files:
        if required not in tree.files:
            issues.append(f"{required}: missing project input")
    if ASSEMBLY in tree.files:
        try:
            assembly = json.loads(tree.read(ASSEMBLY))
            if assembly.get("includePlatforms") != ["Editor"]:
                issues.append(f"{ASSEMBLY}: project scripts must remain Editor-only")
        except (ValueError, AttributeError) as exc:
            issues.append(f"{ASSEMBLY}: {exc}")
    if MANIFEST in tree.files and MAIN_SCENE in tree.files:
        try:
            targets = manifest_ids(tree.read(MANIFEST))
            issues.extend(check_avatar_scenes(tree, guids, targets))
            if previous and MANIFEST in previous.files:
                old_ids = manifest_ids(previous.read(MANIFEST))
                for key in targets.keys() & old_ids.keys():
                    if BLUEPRINT.fullmatch(old_ids[key]) and targets[key] == logical_id(key):
                        legacy_ids[old_ids[key].encode()] = targets[key].encode()
                    elif targets[key] != old_ids[key]:
                        issues.append(f"{MANIFEST}: existing {key} blueprint changed")
        except (ValueError, KeyError, TypeError) as exc:
            issues.append(f"{MANIFEST}: {exc}")

    if previous:
        for path, guid in guids.items():
            if path not in changed and path + ".meta" not in changed:
                continue
            old = moved_from(path, renamed)
            # Rewritten scenes may exceed Git's rename threshold while the .meta still identifies the asset.
            if old == path and path not in previous.files and path + ".meta" in renamed:
                source = renamed[path + ".meta"]
                if source.endswith(".meta") and source in previous.files and GUID.findall(previous.read(source)) == [guid]:
                    old = source[:-5]
            if old + ".meta" not in previous.files:
                continue
            if GUID.findall(previous.read(old + ".meta")) != [guid]:
                # Git pairs renames by similarity. A rename that changes both content and GUID is another asset.
                if old != path and path in tree.files and previous.read(old) != tree.read(path):
                    continue
                issues.append(f"{path}: existing Unity GUID changed")
            if old not in previous.files or not path.endswith((".unity", ".asset", ".prefab")):
                continue
            before, after = previous.read(old), tree.read(path)
            if path.endswith(".unity") and scene_blueprints(before) - scene_blueprints(after):
                # On the one-way migration, only replacing the exact old binding is permitted.
                converted = before
                if legacy_ids:
                    for profile in ("shinano-danzai", "shinano-danzai-nsfw"):
                        filename = f"Tools/AvatarRelease/{profile}.json"
                        if filename in previous.files:
                            for entry in json.loads(previous.read(filename))["targets"]:
                                if entry["scene"] == path and entry.get("blueprintId"):
                                    legacy_ids[entry["blueprintId"].encode()] = logical_id(entry["key"]).encode()
                    for identity, token in legacy_ids.items():
                        converted = converted.replace(identity, token)
                if converted != after:
                    issues.append(f"{path}: existing scene blueprint removed or replaced")
            if path.endswith(".asset") or path.startswith("Assets/_Project/"):
                saved = saved_parameters(before)
                for name, *_ in saved - saved_parameters(after):
                    issues.append(f"{path}: saved parameter {name.decode()!r} removed or changed type, width or sync")
                names = {name for name, *_ in saved}
                for failure in missing_choices(menu_values(before, names), menu_values(after, names)):
                    issues.append(f"{path}: {failure}")
        if any(path.startswith("Assets/_Project/") and path.endswith(".asset") for path in changed):
            saved_names, pages = sdk_menu_choices(previous)
            if pages:
                _, updated = sdk_menu_choices(tree, saved_names)
                issues.extend("VRCExpressionsMenu: " + failure for failure in missing_choices(pages, updated))
    return issues


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", default="HEAD", help="Git revision used to check continuity")
    parser.add_argument("--initial", action="store_true", help="check an initial tree with no predecessor")
    args = parser.parse_args()
    root = Path(git(Path.cwd(), "rev-parse", "--show-toplevel").decode().strip())
    tree = working_tree(root)
    previous = None if args.initial else base_tree(root, args.base)
    changed, renamed = (set(), {}) if args.initial else changed_paths(root, args.base)
    issues = problems(tree, previous, changed, renamed)
    for issue in issues:
        print(issue, file=sys.stderr)
    print(f"Reviewed {len(tree.files)} repository files; {len(issues)} contract violations.")
    return int(bool(issues))


if __name__ == "__main__":
    raise SystemExit(main())
