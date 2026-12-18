"""Synchronize reviewed, encrypted inputs with a dedicated Unity Asset Manager project."""

import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path, PurePosixPath
import re
import sys
import tempfile
import time

from Tools.PublicProject import companion, input_store as store, uam_tools
from Tools.UnityPackages.sources import sha256
from Tools.VpmPackages.restore import editor_open

ROOT = Path(__file__).resolve().parents[2]
LOCAL = Path("UserSettings/UnityAssetManager.json")
ASSET = "Avatar build inputs"
PRIVATE = ("UAM_PROJECT", "UAM_KEY_ID", "UAM_KEY_SECRET", "UAM_AGE_IDENTITY")


def scope(spec):
    if not re.fullmatch(r"[0-9]+/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", spec):
        raise ValueError("Invalid Asset Manager project")
    return tuple(spec.split("/"))


@contextmanager
def session(tools, credentials=None):
    # Load the verified official SDK only in the upload or protected download process.
    sys.path.insert(0, str(tools))
    import unity_cloud as cloud
    cloud.set_logger_path(tools / "logs")
    cloud.initialize()
    try:
        cloud.set_timeout(600)
        if credentials:
            if not cloud.identity.service_account.use(**credentials):
                raise ValueError("Could not initialize the Asset Manager consumer")
        else:
            user = cloud.identity.user_login
            user.use()
            time.sleep(2)
            if user.get_authentication_state().name != "LOGGED_IN":
                print("Authorize Unity Asset Manager in the local browser.", flush=True)
                user.login()
                time.sleep(1)
                if user.get_authentication_state().name != "LOGGED_IN":
                    raise ValueError("Unity login not confirmed")
        yield cloud
    finally:
        cloud.uninitialize()


def versions(cloud, project, marker=None):
    assets = [a for a in cloud.assets.get_asset_list(*project) if a.name == ASSET]
    ids = {a.id for a in assets}
    if not ids:
        return []
    if len(ids) != 1:
        raise ValueError("Ambiguous managed input asset")
    # Consumers can read labelled frozen versions without access to the version table.
    if marker and frozen_version(assets, marker):
        return assets
    unique, = ids
    rows = cloud.assets.search_versions_in_asset(*project, unique)
    if not rows or any(a.id != unique for a in rows):
        raise ValueError("Incomplete version listing")
    return rows


def dataset(cloud, project, asset):
    path = (*project, asset.id, asset.version)
    datasets = cloud.assets.get_dataset_list(*path)
    original = [d for d in datasets if d.name.casefold() == "source" or "Source" in (d.system_tags or [])]
    if len(original) != 1:
        raise ValueError("Expected a single source dataset")
    return (*path, original[0].id)


def contents(cloud, address):
    items = cloud.assets.get_file_list(*address)
    names = {str(item.path) for item in items}
    if (len(items) != len(names) or any(not re.fullmatch(r"[0-9a-f]{64}\.age", name) for name in names)
            or any(not 0 < int(item.size_by_bytes) <= store.MAX_BYTES for item in items)):
        raise ValueError("Unrecognized source data")
    return names


def download(cloud, address, name, folder):
    dest = folder / name
    if dest.exists() or not re.fullmatch(r"[0-9a-f]{64}\.age", name):
        raise ValueError("Unsafe or duplicate download")
    params = cloud.FileDownloadInformation(*address, PurePosixPath(name), folder)
    if not cloud.assets.download_file(params) or not dest.is_file():
        raise ValueError("Incomplete Asset Manager download")
    return dest


def frozen_version(rows, marker):
    found = [a for a in rows if a.is_frozen and a.changelog == marker]
    if len(found) > 1:
        raise ValueError("Duplicate frozen input revision")
    return found[0] if found else None


def select_draft(cloud, project, rows, marker):
    if not rows:
        return cloud.assets.create_asset(cloud.AssetCreation(
            name=ASSET, type=cloud.AssetType.OTHER, description=marker), *project)
    pending = [version for version in rows if not version.is_frozen]
    if pending:
        if len(pending) != 1 or pending[0].description != marker:
            raise ValueError("An unrelated input draft exists")
        return pending[0]
    previous = max(rows, key=lambda row: int(row.frozen_sequence_number))
    draft = cloud.assets.create_unfrozen_asset_version(*project, previous.id, previous.version)
    if draft.id != previous.id or draft.is_frozen or draft.version == previous.version:
        raise ValueError("Failed to create a distinct writable draft")
    update = cloud.AssetUpdate(name=ASSET, type=cloud.AssetType.OTHER, description=marker)
    if not cloud.assets.update_asset(update, *project, draft.id, draft.version):
        raise ValueError("Could not mark the new draft")
    return draft


def sync(project, source, tools):
    source = source.resolve()
    config = json.loads(companion.safe_path(source, LOCAL).read_bytes(), object_pairs_hook=companion.unique)
    location = scope(config["project"])
    recipient = config["recipient"]
    if not re.fullmatch("age1[a-z0-9]{48,4096}", recipient):
        raise ValueError("Provide the local encryption recipient")
    files = store.inventory(project)[2]
    # Rebuild both archives locally before starting a draft or sending any bytes.
    with tempfile.TemporaryDirectory(dir=tools) as tmp:
        store.pack(project, source, Path(tmp))
    groups = store.group_files(files, recipient)
    marker = store.revision(groups)
    with session(tools) as cloud:
        rows = versions(cloud, location)
        existing = frozen_version(rows, marker)
        if existing:
            if contents(cloud, dataset(cloud, location, existing)) != groups.keys():
                raise ValueError("Frozen input revision is incomplete")
            print(f"Already synchronized. Reused {len(groups)} groups. Uploaded 0 bytes.")
            return
        draft = select_draft(cloud, location, rows, marker)
        address = dataset(cloud, location, draft)
        present = contents(cloud, address)
        # Only remove superseded ciphertext from our new draft. Earlier frozen versions stay intact.
        if draft.is_frozen:
            raise ValueError("Expected a writable draft")
        for name in sorted(present - groups.keys()):
            cloud.assets.remove_file(*address, PurePosixPath(name))
        additions = sorted(groups.keys() - present)
        count = 0
        print(f"Reusing {len(groups) - len(additions)} groups. Uploading {len(additions)} changes.", flush=True)
        with tempfile.TemporaryDirectory(dir=tools) as tmp:
            folder = Path(tmp)
            check = folder / "verify"
            check.mkdir()
            for number, name in enumerate(additions, 1):
                packet = folder / name
                raw = store.archive(source, groups[name])
                packet.write_bytes(store.encrypt(tools / "age.exe", recipient, raw))
                info = cloud.FileUploadInformation(*address, packet, PurePosixPath(name))
                cloud.assets.upload_file(info, disable_automatic_transformations=True)
                if sha256(download(cloud, address, name, check)) != sha256(packet):
                    raise ValueError("Uploaded bytes failed verification")
                count += packet.stat().st_size
                if number == len(additions) or number % 5 == 0:
                    print(f"Verified {number}/{len(additions)} uploads.", flush=True)
        if contents(cloud, address) != groups.keys():
            raise ValueError("Staged groups do not match the local source")
        cloud.assets.freeze_asset_version(*address[:4], marker)
        for attempt in range(10):
            verified = cloud.assets.get_asset(*address[:4])
            if verified.is_frozen and verified.changelog == marker:
                break
            time.sleep(2)
        else:
            raise ValueError("Asset Manager did not freeze the requested version")
        print(f"Frozen {len(groups)} groups for {len(files)} inputs. Uploaded {count} bytes.")


def restore(project, tools):
    private = {key: os.environ.pop(key, "") for key in PRIVATE}
    if not all(private.values()):
        raise ValueError("Missing protected environment inputs")
    org = scope(private["UAM_PROJECT"])
    identity = private["UAM_AGE_IDENTITY"]
    recipient = store.recipient_for(tools / "age-keygen.exe", identity)
    files = store.inventory(project)[2]
    groups = store.group_files(files, recipient)
    credentials = dict(key_id=private["UAM_KEY_ID"], key=private["UAM_KEY_SECRET"])
    print("Checking frozen inputs.", flush=True)
    with session(tools, credentials) as cloud:
        marker = store.revision(groups)
        asset = frozen_version(versions(cloud, org, marker), marker)
        if not asset:
            raise ValueError("No frozen revision matches the local locks")
        address = dataset(cloud, org, asset)
        if contents(cloud, address) != groups.keys():
            raise ValueError("Unexpected or missing groups")
        with tempfile.TemporaryDirectory(dir=tools) as tmp:
            folder = Path(tmp)
            content = folder / "inputs"
            content.mkdir()
            print("Downloading managed files.", flush=True)
            for number, (name, group) in enumerate(sorted(groups.items()), 1):
                packet = download(cloud, address, name, folder)
                store.extract(store.decrypt(tools / "age.exe", identity, packet), content, group)
                if number % 10 == 0:
                    print(f"Authenticated {number}/{len(groups)} groups.", flush=True)
            if editor_open(project):
                raise ValueError("Close the Editor before installing inputs")
            print("Rebuilding pinned archives.", flush=True)
            store.rebuild(project, content)
    print(f"Verified {len(files)} managed files from a frozen revision.")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--sync", type=Path, help="Licensed project containing reviewed files and publisher settings")
    mode.add_argument("--restore", action="store_true", help="Restore with the project-scoped consumer account")
    args = parser.parse_args(argv)
    try:
        if editor_open(ROOT) or args.sync and editor_open(args.sync):
            raise ValueError("Close Unity first")
        tools = uam_tools.tools(ROOT)
        if args.sync:
            sync(ROOT, args.sync, tools)
        else:
            restore(ROOT, tools)
    except Exception as exc:
        # The native SDK may include cloud IDs and signed URLs in diagnostics.
        print(f"Asset Manager operation failed ({type(exc).__name__}). Check the input pins, version and role.",
              file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
