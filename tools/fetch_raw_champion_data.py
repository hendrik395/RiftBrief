#!/usr/bin/env python3
"""Fetch upstream DataDragon and Meraki Analytics champion data into raw/."""

from __future__ import annotations

import hashlib
import json
import sys
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

DDRAGON_VERSIONS_URL = "https://ddragon.leagueoflegends.com/api/versions.json"
DDRAGON_CHAMPION_FULL_URL_TEMPLATE = (
    "https://ddragon.leagueoflegends.com/cdn/{patch}/data/en_US/championFull.json"
)
MERAKI_CHAMPION_RATES_URL = (
    "https://cdn.merakianalytics.com/riot/lol/resources/latest/en-US/championrates.json"
)
MERAKI_CHAMPIONS_URL = (
    "https://cdn.merakianalytics.com/riot/lol/resources/latest/en-US/champions.json"
)

USER_AGENT = "RiftBrief-DataPipeline/1.0 (+https://github.com/riftbrief)"
TIMEOUT_SECONDS = 30


def fetch_bytes(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=TIMEOUT_SECONDS) as response:
        if response.status != 200:
            raise RuntimeError(f"HTTP {response.status} fetching {url}")
        return response.read()


def sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def write_raw_file(path: Path, data: bytes) -> dict[str, object]:
    path.write_bytes(data)
    return {
        "file": path.name,
        "bytes": len(data),
        "sha256": sha256_hex(data),
    }


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    raw_dir = repo_root / "raw"
    raw_dir.mkdir(parents=True, exist_ok=True)

    fetched_at_utc = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    print(f"Fetching {DDRAGON_VERSIONS_URL} ...")
    versions_bytes = fetch_bytes(DDRAGON_VERSIONS_URL)
    versions = json.loads(versions_bytes.decode("utf-8"))
    if not isinstance(versions, list) or not versions or not isinstance(versions[0], str):
        raise RuntimeError("Unexpected versions.json structure")
    latest_patch = versions[0]
    print(f"Latest DataDragon patch: {latest_patch}")

    ddragon_champ_full_url = DDRAGON_CHAMPION_FULL_URL_TEMPLATE.format(patch=latest_patch)

    downloads = [
        ("ddragon_versions.json", DDRAGON_VERSIONS_URL, versions_bytes),
        ("ddragon_championFull.json", ddragon_champ_full_url, fetch_bytes(ddragon_champ_full_url)),
        ("meraki_championrates.json", MERAKI_CHAMPION_RATES_URL, fetch_bytes(MERAKI_CHAMPION_RATES_URL)),
        ("meraki_champions.json", MERAKI_CHAMPIONS_URL, fetch_bytes(MERAKI_CHAMPIONS_URL)),
    ]

    manifest_files: list[dict[str, object]] = []
    for filename, url, payload in downloads:
        # Validate JSON before writing
        json.loads(payload.decode("utf-8"))
        entry = write_raw_file(raw_dir / filename, payload)
        entry["url"] = url
        manifest_files.append(entry)
        print(f"Saved raw/{filename} ({entry['bytes']} bytes, sha256={entry['sha256'][:12]}...)")

    manifest = {
        "schema_version": "1.0.0",
        "patch": latest_patch,
        "fetched_at_utc": fetched_at_utc,
        "files": manifest_files,
    }
    manifest_text = json.dumps(manifest, indent=2, ensure_ascii=False) + "\n"
    (raw_dir / "manifest.json").write_text(manifest_text, encoding="utf-8", newline="\n")
    print(f"Saved raw/manifest.json (patch={latest_patch}, utc={fetched_at_utc})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
