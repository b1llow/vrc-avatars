"""Audit local purchase pins and private inputs without writing files, going online or logging identities."""

import json
import os
from pathlib import Path
import re
import shutil
from urllib.parse import urlsplit

from Tools.AvatarRelease import bindings
from Tools.PublicProject import companion
from Tools.UnityPackages import lock, overlay, purchases, restore
from Tools.UnityPackages.sources import Downloads, Source, sha256
from Tools.VpmPackages import restore as vpm

ERRORS = (ValueError, OSError, TypeError, KeyError)


def local_status(downloads, source):
    try:
        return "verified" if downloads.local(source) else "remote-unchecked"
    except ERRORS:
        return "missing-or-invalid"


def archive(project, downloads, pin, variable, local):
    uri = os.getenv(variable) or companion.safe_path(project, local).as_uri()
    return local_status(downloads, Source(uri, pin["sha256"], pin["size"]))


def authoring(project, downloads, licensed):
    if not (project / companion.PIN).exists():
        lock.read_lock(project)
        return "private-checkout"
    spec = companion.manifest(project)
    missing = companion.installed(project, spec["files"])
    if not missing:
        return "installed"
    if licensed:
        required = {name: spec["files"][name] for name in missing}
        return "missing-or-invalid" if companion.installed(licensed, required) else "verified"
    return archive(project, downloads, spec, "AVATAR_COMPANION_URI", companion.LOCAL)


def required_inputs(project, assets, licensed):
    missing = restore.inspect_assets(project, assets)
    required = set()
    for asset in assets.values():
        if asset.package in lock.FOLDERS or not {asset.path, asset.path + ".meta"} & missing:
            continue
        if licensed and overlay.checked_file(licensed, asset.path).is_file():
            for name, expected, _ in asset.files():
                if name in missing and sha256(overlay.checked_file(licensed, name)) != expected:
                    raise ValueError("Licensed source differs from the reviewed input")
        else:
            required.add(asset.package)
    return required


def products(sources, required, purchases_dir, downloads):
    matches = None
    if purchases_dir is not None:
        matches = purchases.find(purchases_dir, sources, required)
    unresolved = 0
    for outer, packages in sources.items():
        number = re.match(r"([0-9]+) - ", outer.name)
        label = f"https://booth.pm/ja/items/{number[1]}" if number and urlsplit(outer.uri).scheme == "booth" else "package"
        status = None
        for package in packages:
            if package.key not in required:
                result = "installed-or-licensed"
            elif matches is not None:
                found = matches.get(package.key)
                result = found.choice.kind if found else "missing-or-invalid"
            else:
                status = status or local_status(downloads, outer)
                result = status
            unresolved += result in {"remote-unchecked", "missing-or-invalid"}
            print(f"{label}  {package.key}  {result}")
    return unresolved


def inspect(project, args):
    project = project.resolve()
    booth = args.booth_dir or os.getenv("BOOTH_DIR")
    downloads = Downloads(None, Path(booth) if booth else None)
    licensed = args.licensed_project
    if licensed is not None:
        licensed = licensed.resolve()
        if licensed == project or not licensed.is_dir():
            print("Expected a separate licensed project.")
            return 1

    def check(label, action):
        try:
            result = action()
        except ERRORS:
            result = "missing-or-invalid"
        print(f"{label}  {result}")
        return result not in {"missing-or-invalid", "remote-unchecked"}

    def identity():
        config, _ = bindings.configuration(project, source=args.bindings_from_project, env=args.bindings_from_env)
        return f"validated {len(config['blueprints'])} local bindings"

    def packages():
        missing = vpm.version_problems(project)
        if not missing:
            return "installed versions match"
        if not shutil.which("vrc-get"):
            print("Install vrc-get to resolve missing VPM packages.")
            return "missing-or-invalid"
        return f"vrc-get available for {len(missing)} packages, listing access untested"

    print("Offline input check. No downloads, extraction, Unity or remote identity checks.")
    ok = check("Release", identity)
    ok &= check("Authoring", lambda: authoring(project, downloads, licensed))
    ok &= check("VPM", packages)
    try:
        sources, assets, _ = lock.read_inventory(project)
        required = required_inputs(project, assets, licensed)
        if overlay.DERIVED in required:
            ok &= check("Fitted assets", lambda: archive(project, downloads, json.loads(
                (project / overlay.PIN).read_bytes()), "AVATAR_OVERLAY_URI", overlay.LOCAL))
        else:
            print("Fitted assets  installed-or-licensed")
        unresolved = products(sources, required, args.purchases_dir, downloads)
    except ERRORS:
        print("Cannot validate the purchase directory, local assets or dependency inventory.")
        return 1
    print(f"{len(sources)} products. {unresolved} unresolved package inputs.")
    if not ok or unresolved:
        print("One or more inputs could not be verified offline. Supply the matching authorized inputs.")
        return 1
    print("Local inputs located. Run prepare and then --check to verify the actual installation.")
    return 0
