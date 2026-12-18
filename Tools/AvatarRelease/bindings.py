"""Validate the logical avatar catalog and materialize private, ignored Unity scenes."""

import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import sys

from Tools.GuidanceChecks.repository import BLUEPRINT, logical_id, scene_blueprints
from Tools.UnityPackages.sources import relative_path
from Tools.VpmPackages.restore import editor_open

PROFILES = ("selestia", "shinano-danzai", "shinano-danzai-nsfw")
ROOT = Path("Tools/AvatarRelease")
SCENES = ROOT / "Scenes"
LOCAL = Path("UserSettings/AvatarReleaseBindings.json")
PRIVATE = Path("UserSettings/AvatarRelease")
OWNER = re.compile(r"usr_[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}")
IDENTITY = re.compile(rb"(?i)(?:avtr|usr)_[0-9a-f-]{36}")
EXTRA = ("Assets/_Project/Selestia/Avatar/Original/Authoring/SelestiaPrivate.unity",
         "Assets/_Project/Selestia/Avatar/Wardrobe/Wardrobe.unity")


def unique(fields):
    result = {}
    for name, value in fields:
        if name in result:
            raise ValueError("Duplicate JSON field in release configuration")
        result[name] = value
    return result


def decode(raw):
    try:
        return json.loads(raw, object_pairs_hook=unique)
    except (TypeError, ValueError):
        raise ValueError("Invalid or duplicate JSON field in release configuration") from None


def scene_path(entry):
    key = entry["key"]
    return entry.get("scene", f"Assets/_Project/Selestia/Avatar/{key}/{key}.unity")


def template(scene):
    return SCENES / Path(relative_path(scene)).relative_to("Assets/_Project")


def catalog(project):
    records, keys, paths = [], set(), set()
    for profile in PROFILES:
        doc = decode((project / ROOT / (profile + ".json")).read_bytes())
        if set(doc) != {"version", "profile", "targets"} or doc["version"] != 2 or doc["profile"] != profile:
            raise ValueError(f"Expected logical {profile} catalog")
        if not isinstance(doc["targets"], list) or not doc["targets"]:
            raise ValueError(f"Empty {profile} catalog")
        for entry in doc["targets"]:
            fields = {"key"} if profile == "selestia" else {"key", "scene", "root", "name"}
            if (set(entry) != fields or not all(isinstance(v, str) and v.strip() for v in entry.values())
                    or not re.fullmatch("[A-Za-z0-9_-]{1,48}", entry["key"])
                    or IDENTITY.search(json.dumps(entry).encode())):
                raise ValueError(f"Unexpected release fields in {profile} catalog")
            key, scene = entry["key"], scene_path(entry)
            if (key.casefold() in keys or scene.casefold() in paths or scene in EXTRA
                    or not scene.endswith(".unity") or not scene.startswith(
                        "Assets/_Project/" + ("Selestia" if profile == "selestia" else "Shinano") + "/Avatar/")):
                raise ValueError(f"Invalid or duplicate logical target {key}")
            template(scene)
            keys.add(key.casefold())
            paths.add(scene.casefold())
            records.append((profile, entry))
    if "original" not in keys:
        raise ValueError("Missing Original target")
    return records


def plans(records):
    for _, entry in records:
        key = entry["key"]
        yield scene_path(entry), key, 2 if key == "ShinanoDanzai" else 1
    for scene in EXTRA:
        yield scene, "Original", 1


def checked_template(project, scene, key, count):
    path = project / template(scene)
    data = path.read_bytes()
    token = logical_id(key).encode()
    if (IDENTITY.search(data) or scene_blueprints(data) != Counter({token: count})
            or data.count(b"__avatar_") != count):
        raise ValueError(f"Unexpected identity in the {key} scene template")
    return data


def validate(config, records):
    keys = {entry["key"] for _, entry in records}
    if (not isinstance(config, dict) or set(config) != {"version", "authorId", "blueprints"}
            or config["version"] != 1 or not isinstance(config["authorId"], str)
            or not OWNER.fullmatch(config["authorId"]) or config["authorId"][4:].replace("-", "") == "0" * 32
            or not isinstance(config["blueprints"], dict) or set(config["blueprints"]) != keys):
        raise ValueError("Expected one owner and exactly the maintained private bindings")
    ids = config["blueprints"]
    if (any(not isinstance(i, str) or not BLUEPRINT.fullmatch(i) or i[5:].replace("-", "") == "0" * 32
            for i in ids.values()) or len(set(ids.values())) != len(keys)):
        raise ValueError("Private blueprint bindings must be valid and distinct")
    return ids


def migrate(source, records):
    """Read a licensed pre-migration checkout. No SDK session, receipts or credentials are used."""
    ids = {}
    for profile in PROFILES:
        doc = decode((source / ROOT / (profile + ".json")).read_bytes())
        if doc["profile"] != profile:
            raise ValueError("The previous release profile does not match")
        expected = {entry["key"]: entry for name, entry in records if name == profile}
        for old in doc["targets"]:
            key = old["key"]
            if key in ids or expected.get(key) != {k: v for k, v in old.items() if k != "blueprintId"}:
                raise ValueError("Unexpected legacy release target")
            ids[key] = old["blueprintId"]
    author = source / "Assets/_Project/Shinano/Avatar/Release/ShinanoDanzaiRelease.cs"
    match = re.findall(r'private const string Author = "([^"]+)";', author.read_text(encoding="utf-8-sig"))
    if len(match) != 1:
        raise ValueError("Expected an unambiguous legacy release owner")
    config = dict(version=1, authorId=match[0], blueprints=ids)
    validate(config, records)
    for scene, key, count in plans(records):
        if scene_blueprints((source / scene).read_bytes()) != Counter({ids[key].encode(): count}):
            raise ValueError(f"Legacy scene disagrees with the catalog for {key}")
    return config


def local_path(project, relative):
    path = project / relative
    if any(p.is_symlink() or p.is_junction() for p in (path, *path.parents) if p.is_relative_to(project)):
        raise ValueError("Refusing a linked local release path")
    if not path.resolve().is_relative_to(project.resolve()):
        raise ValueError("Release path escaped the project")
    return path


def json_bytes(data):
    return (json.dumps(data, ensure_ascii=False, indent=2) + "\n").encode()


def configuration(project, *, source=None, env=False):
    """Validate the owner and the complete catalog before any download or materialization."""
    records = catalog(project)
    path = local_path(project, LOCAL)
    if source:
        config = migrate(source.resolve(), records)
    elif env:
        config = decode(os.environ.get("AVATAR_RELEASE_BINDINGS", ""))
    else:
        if not path.is_file():
            raise ValueError(f"Missing {LOCAL}. Supply your own local release bindings before building.")
        config = decode(path.read_bytes())
    validate(config, records)
    if path.exists() and decode(path.read_bytes()) != config:
        raise ValueError("Existing local bindings differ. Nothing was overwritten.")
    return config, records


def prepare(project, *, source=None, check=False, env=False):
    project = project.resolve()
    config, records = configuration(project, source=source, env=env)
    path = local_path(project, LOCAL)
    ids = config["blueprints"]
    outputs = {}
    if not path.exists():
        outputs[path] = json_bytes(config)
    for profile in PROFILES:
        targets = [dict(entry, blueprintId=ids[entry["key"]]) for name, entry in records if name == profile]
        output = local_path(project, PRIVATE / (profile + ".json"))
        outputs[output] = json_bytes(dict(run=profile + "-plan", profile=profile, targets=targets))
    for scene, key, count in plans(records):
        data = checked_template(project, scene, key, count)
        outputs[local_path(project, scene)] = data.replace(logical_id(key).encode(), ids[key].encode())
    missing = {}
    for output, data in outputs.items():
        if not output.exists():
            missing[output] = data
        elif not output.is_file() or output.read_bytes() != data:
            raise ValueError(f"Local edits or stale identity in {output.relative_to(project)}. No changes made.")
    if missing and (check or editor_open(project)):
        raise ValueError("Missing private scenes or manifests. Run bindings with Unity closed.")
    for output, data in missing.items():
        output.parent.mkdir(parents=True, exist_ok=True)
        with output.open("xb") as stream:
            stream.write(data)
    return ids


def capture_scene(project, scene):
    """Update one reviewed template without putting the bound working scene into Git."""
    project = project.resolve()
    if editor_open(project):
        raise ValueError("Close Unity before capturing the saved scene")
    records = catalog(project)
    ids = validate(decode(local_path(project, LOCAL).read_bytes()), records)
    choices = {path: (key, count) for path, key, count in plans(records)}
    if scene not in choices:
        raise ValueError("Expected the exact maintained project-relative scene path")
    key, count = choices[scene]
    data = local_path(project, scene).read_bytes()
    expected = ids[key].encode()
    if (scene_blueprints(data) != Counter({expected: count}) or data.count(expected) != count
            or b"__avatar_" in data):
        raise ValueError(f"Wrong or ambiguous scene binding for {key}")
    neutral = data.replace(expected, logical_id(key).encode())
    if IDENTITY.search(neutral):
        raise ValueError(f"Unrecognized private identity in {key}")
    destination = local_path(project, template(scene))
    if not destination.is_file():
        raise ValueError("Missing scene template")
    destination.write_bytes(neutral)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--project", type=Path, default=Path(__file__).resolve().parents[2])
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--from-project", type=Path, help="Read bindings from a licensed legacy checkout")
    source.add_argument("--from-env", action="store_true", help="Use protected AVATAR_RELEASE_BINDINGS JSON")
    source.add_argument("--capture-scene", metavar="SCENE", help="Update the neutral template for one saved scene")
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args(argv)
    try:
        if args.capture_scene:
            if args.check:
                parser.error("Cannot capture during a read-only check")
            capture_scene(args.project, args.capture_scene)
            print("Updated one neutral scene template. Review it before committing.")
            return 0
        ids = prepare(args.project, source=args.from_project, env=args.from_env, check=args.check)
    except (KeyError, OSError, ValueError, TypeError) as exc:
        print(f"Release binding check failed: {exc}", file=sys.stderr)
        return 1
    print(f"Verified {len(ids)} local blueprint bindings and {len(ids) + len(EXTRA)} scenes.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
