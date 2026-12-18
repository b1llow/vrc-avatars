import argparse
import json
from pathlib import Path
import re

from Tools.AvatarRelease import bindings


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Print a Selestia update manifest preserving the existing covers.")
    parser.add_argument("--project", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--run", required=True, help="Batch journal name")
    parser.add_argument("keys", nargs="+", help="Existing outfit keys in release order")
    args = parser.parse_args(argv)
    if (not re.fullmatch(r"[a-zA-Z0-9_-]{1,80}", args.run)
            or re.fullmatch(r"CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]", args.run, re.ASCII | re.IGNORECASE)):
        parser.error(f"Invalid avatar release run name: {args.run!r}")
    if len(set(args.keys)) != len(args.keys):
        parser.error("Select each outfit only once")
    try:
        root = args.project.resolve()
        records = bindings.catalog(root)
        config = bindings.decode((root / bindings.LOCAL).read_bytes())
        pinned = bindings.validate(config, records)
        ids = {e["key"]: pinned[e["key"]] for profile, e in records if profile == "selestia"}
    except (OSError, ValueError, KeyError, TypeError) as exc:
        parser.error(f"Invalid Selestia release catalog: {exc}")
    targets = []
    for key in args.keys:
        if key not in ids:
            parser.error(f"Unknown Selestia outfit {key!r}. Choices: {', '.join(ids)}")
        targets.append({"key": key, "blueprintId": ids[key]})
    print(json.dumps({"run": args.run, "profile": "selestia", "targets": targets}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
