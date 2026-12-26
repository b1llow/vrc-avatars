"""The archive lock pins sources. The import index pins the subset installed in Assets."""

from dataclasses import dataclass
import hashlib
import json
from pathlib import Path
import re

from Tools.UnityPackages import overlay
from Tools.UnityPackages.sources import Source, check_hash, relative_path

LOCK = Path("Packages/unitypackage-lock.json")
INDEX = Path("Tools/UnityPackages/assets.tsv")
EDITS = Path("Tools/UnityPackages/overrides.json")
HEADER = "package\tguid\tasset_sha256\tmeta_sha256\tasset_edit\tmeta_edit\tpath"
FOLDERS = ("folder-lf", "folder-crlf")


@dataclass(frozen=True)
class Package:
    key: str
    members: list[str]
    sha256: str
    size: int | None = None
    container: dict | None = None
    purchase: dict | None = None


@dataclass(frozen=True)
class Asset:
    package: str
    guid: str
    data: str
    meta: str
    asset_edit: str
    meta_edit: str
    path: str

    def files(self):
        if self.package not in FOLDERS:
            yield self.path, self.data, self.asset_edit
        yield self.path + ".meta", self.meta, self.meta_edit

    def folder_meta(self) -> bytes:
        text = (f"fileFormatVersion: 2\nguid: {self.guid}\nfolderAsset: yes\nDefaultImporter:\n"
                "  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n")
        return (text.replace("\n", "\r\n") if self.package == "folder-crlf" else text).encode()


def recipe_id(recipe: list) -> str:
    return hashlib.sha256(json.dumps(recipe, ensure_ascii=False).encode()).hexdigest()[:16]


def apply_edits(content: bytes, recipe: list) -> bytes:
    # Zero-based line offsets refer to the original, SHA-pinned .unitypackage.
    lines = content.decode("utf-8").splitlines(keepends=True)
    end = len(lines)
    for start, count, replacement in reversed(recipe):
        if start < 0 or count < 0 or start + count > end:
            raise ValueError("Invalid or overlapping import edits")
        lines[start:start + count] = [replacement]
        end = start
    return "".join(lines).encode("utf-8")


def read_sources(project: Path) -> dict[Source, list[Package]]:
    raw = json.loads((project / LOCK).read_text(encoding="utf-8"))
    if raw.get("version") != 1 or not raw.get("dependencies"):
        raise ValueError("Expected a version 1 UnityPackage lock with dependencies")
    sources = {}
    identifiers = set(FOLDERS) | {overlay.SFX, overlay.DERIVED}
    for dep in raw["dependencies"]:
        source = Source(dep["uri"], dep["sha256"], dep["size"])
        if source in sources or not dep["packages"]:
            raise ValueError("Duplicate source or empty package list")
        sources[source] = []
        for item in dep["packages"]:
            pkg = Package(**item)
            check_hash(pkg.sha256)
            if pkg.size is not None and (type(pkg.size) is not int or pkg.size <= 0):
                raise ValueError("Expected a positive UnityPackage size")
            if not re.fullmatch(r"[A-Za-z0-9_.-]+", pkg.key) or pkg.key in identifiers:
                raise ValueError(f"Invalid or duplicate package key: {pkg.key}")
            if not isinstance(pkg.members, list) or len(pkg.members) > 8:
                raise ValueError("Expected a short list of archive members")
            for name in pkg.members:
                relative_path(name)
            if pkg.container is not None:
                direct = pkg.container
                if (len(pkg.members) < 2 or not isinstance(direct, dict) or set(direct) != {"size", "sha256"}
                        or type(direct["size"]) is not int or direct["size"] <= 0):
                    raise ValueError("Invalid vendor container pin")
                check_hash(direct["sha256"])
            if pkg.purchase is not None:
                orig = pkg.purchase
                if (not isinstance(orig, dict) or not {"size", "sha256"} <= set(orig) <= {"size", "sha256", "container"}
                        or type(orig["size"]) is not int or orig["size"] <= 0):
                    raise ValueError("Invalid original purchase pin")
                check_hash(orig["sha256"])
                if "container" in orig:
                    cont = orig["container"]
                    if (not isinstance(cont, dict) or set(cont) != {"size", "sha256", "members"}
                            or type(cont["size"]) is not int or cont["size"] <= 0
                            or not isinstance(cont["members"], list) or not 2 <= len(cont["members"]) <= 8):
                        raise ValueError("Invalid original purchase container pin")
                    check_hash(cont["sha256"])
                    for name in cont["members"]:
                        relative_path(name)
                    if not cont["members"][-1].lower().endswith(".unitypackage"):
                        raise ValueError(f"{pkg.key}: last purchase container member must be a .unitypackage")
            if not (pkg.members or [source.name])[-1].lower().endswith(".unitypackage"):
                raise ValueError(f"{pkg.key}: last member must be a .unitypackage")
            sources[source].append(pkg)
            identifiers.add(pkg.key)
    return sources


def read_inventory(project: Path, *, fitted_only=False):
    # Packing a local overlay requires only its own reviewed rows. A vendor update can
    # legitimately refer to packages that have not been recaptured in the index yet.
    sources = {} if fitted_only else read_sources(project)
    available = {p.key for group in sources.values() for p in group}
    lines = (project / INDEX).read_text(encoding="utf-8").splitlines()
    if not lines or lines[0] != HEADER:
        raise ValueError("Invalid UnityPackage import index")
    assets = {}
    paths = set()
    used = set()
    for line in lines[1:]:
        asset = Asset(*line.split("\t"))
        if fitted_only and asset.package != overlay.DERIVED and asset.path not in overlay.ICONS:
            continue
        name = relative_path(asset.path)
        folder = asset.package in FOLDERS
        is_project = name.casefold().startswith("assets/_project/")
        allowed = (folder and name in overlay.ICONS) or (asset.package == overlay.DERIVED and overlay.derived(name))
        if (not name.startswith("Assets/") or is_project != allowed
                or (asset.package == overlay.DERIVED and not is_project)
                or name.casefold() in {"assets/_project.meta", "assets/_project"}
                or name.casefold().startswith("assets/_project.meta/")
                or name.casefold().endswith(".meta") or name.casefold() in paths):
            raise ValueError(f"Invalid or duplicate vendor path: {name}")
        if not re.fullmatch(r"[0-9a-f]{32}", asset.guid) or asset.guid in assets:
            raise ValueError(f"Invalid or repeated GUID: {asset.guid}")
        if asset.package in FOLDERS:
            if asset.data != "-" or asset.asset_edit != "-" or asset.meta_edit != "-":
                raise ValueError(f"Invalid folder entry: {name}")
        elif asset.package == overlay.SFX:
            overlay.sfx_member(name)
        elif asset.package not in available and asset.package != overlay.DERIVED:
            raise ValueError(f"Unknown package: {asset.package}")
        for path, digest, change in asset.files():
            check_hash(digest)
            if change != "-":
                if (not re.fullmatch(r"[0-9a-f]{16}", change) or asset.package == overlay.DERIVED or not (
                        path.endswith((".meta", ".mat")) or asset.package == overlay.SFX and path.endswith(".prefab"))):
                    raise ValueError(f"Invalid import edit: {path}")
                used.add(change)
        assets[asset.guid] = asset
        paths.add(name.casefold())
    if fitted_only and not any(a.package == overlay.DERIVED for a in assets.values()):
        raise ValueError("Missing fitted inputs in the import index")
    if available - {a.package for a in assets.values()}:
        raise ValueError("Unreferenced UnityPackage")
    return sources, assets, used


def read_lock(project: Path):
    sources, assets, used = read_inventory(project)
    edits = json.loads((project / EDITS).read_text(encoding="utf-8"))
    for key, recipe in edits.items():
        if not recipe or key != recipe_id(recipe):
            raise ValueError(f"Invalid edit identifier: {key}")
    if set(edits) != used:
        raise ValueError("Missing or unreferenced import edit")
    return sources, assets, edits
