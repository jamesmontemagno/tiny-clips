#!/usr/bin/env python3
"""Delete all but the newest builds of one nightly channel.

Every nightly build is an immutable release tagged `<prefix>-<yyyyMMddHHmm>-<sha7>`. The rolling
feed release (`<prefix>`) and the stable releases never match, so they are never touched.
"""

import argparse
import json
import os
import re
import subprocess
import sys


def stale_tags(tags, prefix, keep):
    """The tags of builds older than the newest `keep`, oldest last."""
    pattern = re.compile(rf"^{re.escape(prefix)}-[0-9]{{12}}-[0-9a-f]{{7}}$")
    builds = sorted((tag for tag in tags if pattern.match(tag)), reverse=True)
    return builds[keep:]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prefix", required=True, help="Tag prefix of the channel, for example mac-nightly.")
    parser.add_argument("--keep", type=int, default=10)
    parser.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    args = parser.parse_args(argv)
    if args.keep < 1:
        parser.error("--keep must be at least 1")

    listing = subprocess.run(
        ["gh", "release", "list", "--repo", args.repo, "--limit", "500", "--json", "tagName"],
        capture_output=True, check=True, text=True,
    ).stdout
    stale = stale_tags([entry["tagName"] for entry in json.loads(listing)], args.prefix, args.keep)
    for tag in stale:
        print(f"Deleting {tag}")
        subprocess.run(
            ["gh", "release", "delete", tag, "--repo", args.repo, "--cleanup-tag", "--yes"], check=True
        )
    print(f"Kept the newest {args.keep} of {args.prefix}; deleted {len(stale)}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
