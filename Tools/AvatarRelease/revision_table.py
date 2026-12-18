import argparse
import base64
from html import escape
import json
from pathlib import Path
import re
from uuid import UUID


def unique_fields(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            raise ValueError(f"duplicate journal field {key!r}")
        obj[key] = value
    return obj


def verified_row(entry):
    key = entry["key"]
    if not isinstance(key, str) or not key.strip() or any(ord(c) < 32 or 127 <= ord(c) <= 159 for c in key):
        raise ValueError("invalid target key")
    attempt = entry.get("attempt")
    if entry.get("verified") is not True or not isinstance(attempt, dict):
        raise ValueError(f"{key!r} has no verified upload receipt")
    blueprint = attempt["BlueprintId"]
    if not isinstance(blueprint, str) or not blueprint.startswith("avtr_"):
        raise ValueError(f"invalid blueprint for {key!r}")
    uid = UUID(blueprint[5:])
    if not uid.int or str(uid) != blueprint[5:].lower() or attempt["SuccessId"] != blueprint:
        raise ValueError(f"inconsistent SDK success identity for {key!r}")
    owner = attempt["AuthorId"]
    if not isinstance(owner, str) or not owner.strip():
        raise ValueError(f"missing verified owner for {key!r}")
    previous, version = attempt["PreviousVersion"], attempt["VerifiedVersion"]
    if type(previous) is not int or type(version) is not int or previous < -1 or version <= previous:
        raise ValueError(f"invalid Windows revision transition for {key!r}")
    pinned = entry["blueprintId"]
    if (previous == -1 and pinned not in (None, "")) or (previous >= 0 and pinned != blueprint):
        raise ValueError(f"journal target and verified blueprint disagree for {key!r}")
    return key, blueprint, version, owner


def revision_table(receipts: list[Path]) -> str:
    rows = {}
    keys_by_blueprint = {}
    for path in receipts:
        try:
            state = json.loads(path.read_bytes(), object_pairs_hook=unique_fields)
            if len(base64.b64decode(state["manifestHash"], validate=True)) != 32:
                raise ValueError("invalid manifest digest")
            if not isinstance(state["targets"], list) or not state["targets"]:
                raise ValueError("empty or invalid target list")
            seen = set()
            for entry in state["targets"]:
                row = verified_row(entry)
                key, blueprint, _, owner = row
                name = key.casefold()
                identity = (owner, name)
                if (name in seen or identity in rows and rows[identity] != row
                        or keys_by_blueprint.get(blueprint.lower(), identity) != identity):
                    raise ValueError(f"duplicate or conflicting revision for {key!r}")
                rows[identity] = row
                keys_by_blueprint[blueprint.lower()] = identity
                seen.add(name)
        except (KeyError, OSError, TypeError, ValueError) as exc:
            raise ValueError(f"{path}: {exc}") from exc
    lines = ["| Target | Blueprint ID | Windows revision |", "| --- | --- | ---: |"]
    for key, blueprint, version, _ in rows.values():
        label = re.sub(r"([\\`*_\[\]~|])", r"\\\1", escape(key))
        lines.append(f"| {label} | `{blueprint}` | {version} |")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description="Print release-note rows from verified avatar batch journals.")
    parser.add_argument("receipts", nargs="+", type=Path, metavar="state.json")
    args = parser.parse_args()
    try:
        print(revision_table(args.receipts))
    except ValueError as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
