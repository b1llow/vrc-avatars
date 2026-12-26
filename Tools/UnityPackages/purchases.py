"""Match locally purchased packages by pinned bytes before opening any archive."""

from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path

from Tools.UnityPackages import archives
from Tools.UnityPackages.sources import Source, sha256


@dataclass(frozen=True)
class Choice:
    kind: str
    name: str
    members: list[str]
    size: int
    digest: str
    package_sha256: str
    package_size: int | None = None


def choices(source, pkg):
    # Use the format and member chain from the lock, never from a user-provided filename.
    if pkg.members and pkg.size:
        yield Choice("unitypackage", pkg.members[-1], [], pkg.size, pkg.sha256, pkg.sha256, pkg.size)
    if pkg.purchase:
        orig = pkg.purchase
        yield Choice("unitypackage", (pkg.members or [source.name])[-1], [],
                     orig["size"], orig["sha256"], orig["sha256"], orig["size"])
        if "container" in orig:
            cont = orig["container"]
            yield Choice("container", cont["members"][0], cont["members"][1:],
                         cont["size"], cont["sha256"], orig["sha256"], orig["size"])
    if pkg.container:
        yield Choice("container", pkg.members[0], pkg.members[1:],
                     pkg.container["size"], pkg.container["sha256"], pkg.sha256, pkg.size)
    yield Choice("archive", source.name, pkg.members, source.size, source.sha256, pkg.sha256, pkg.size)


def regular(root, path):
    return (not path.is_symlink() and not path.is_junction() and path.is_file()
            and path.resolve().is_relative_to(root))


@dataclass(frozen=True)
class Match:
    root: Path
    path: Path
    choice: Choice

    @contextmanager
    def open(self, pkg):
        if not regular(self.root, self.path):
            raise ValueError("Purchase file no longer available within the chosen directory")
        if self.choice.members:
            # Revalidate the exact input before invoking a ZIP/RAR/tar reader.
            Source(self.path.as_uri(), self.choice.digest, self.choice.size).verify(self.path)
        with archives.package(self.path, self.choice.name, self.choice.members, self.choice.package_sha256) as path:
            if self.choice.package_size and path.stat().st_size != self.choice.package_size:
                raise ValueError("Unexpected inner UnityPackage size")
            yield path


def find(folder, sources, required=None):
    """Scan only a chosen local directory. Ignore links and unrelated files, including Git metadata."""
    folder = Path(folder)
    if folder.is_symlink() or folder.is_junction() or not folder.is_dir():
        raise ValueError("Expected a local purchase directory without links")
    root = folder.resolve()
    options = {pkg.key: list(choices(outer, pkg)) for outer, packages in sources.items() for pkg in packages
               if required is None or pkg.key in required}
    if not options:
        return {}
    wanted = {(option.size, option.digest) for group in options.values() for option in group}
    sizes = {size for size, _ in wanted}
    matches = {}
    for parent, dirs, files in root.walk():
        dirs[:] = sorted(d for d in dirs if d.casefold() != ".git" and not (parent / d).is_symlink()
                         and not (parent / d).is_junction())
        for name in sorted(files):
            path = parent / name
            size = path.stat(follow_symlinks=False).st_size
            if size in sizes and regular(root, path):
                key = size, sha256(path)
                if key in wanted:
                    matches.setdefault(key, path)

    found = {}
    for key, variants in options.items():
        for option in variants:
            path = matches.get((option.size, option.digest))
            if path:
                found[key] = Match(root, path, option)
                break
    return found
