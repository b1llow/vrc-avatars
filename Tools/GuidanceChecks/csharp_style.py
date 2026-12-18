"""Run syntax-aware checks on new violations in owned Unity editor C#."""

import argparse
import json
from pathlib import Path
import subprocess

from Tools.GuidanceChecks.repository import SELESTIA_AVATARS, MANIFEST, base_tree, changed_paths, git, working_tree


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", default="HEAD")
    parser.add_argument("--initial", action="store_true")
    args = parser.parse_args()
    root = Path(git(Path.cwd(), "rev-parse", "--show-toplevel").decode().strip())
    tree = working_tree(root)
    previous = None if args.initial else base_tree(root, args.base)
    changed, renamed = (tree.files, {}) if args.initial else changed_paths(root, args.base)
    changes = []
    for path in sorted(tree.files & changed):
        if not path.startswith("Assets/_Project/") or not path.endswith(".cs"):
            continue
        old = renamed.get(path, path)
        before = previous.read(old) if previous and old in previous.files else b""
        changes.append({"Path": path, "Before": before.decode("utf-8-sig"),
                        "After": tree.read(path).decode("utf-8-sig")})
    project = root / "Tools/GuidanceChecks/CSharpStyle/CSharpStyle.csproj"
    return subprocess.run(["dotnet", "run", "--project", str(project), "--no-launch-profile", "--",
                           f"{SELESTIA_AVATARS}/SelestiaOutfitVariants.cs", MANIFEST, "Assets/_Project"],
                          input=json.dumps(changes).encode(), cwd=root).returncode


if __name__ == "__main__":
    raise SystemExit(main())
