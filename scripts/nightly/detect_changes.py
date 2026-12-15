#!/usr/bin/env python3
"""Decide which nightly builds are needed.

Each platform keeps the commit of its last nightly in a small state file. A platform is rebuilt
only when a file that ends up in its shipped app or package changed since that commit.
"""

import argparse
import os
import re
import subprocess
import sys

PLATFORMS = ("mac", "windows", "agent")

# Fixtures and documentation never ship, whatever folder they sit in.
COMMON_EXCLUDES = ("**/*.md", "**/fixtures/**")

NUGET_AND_SDK_INPUTS = (
    "global.json",
    "Directory.Build.props",
    "Directory.Build.targets",
    "Directory.Packages.props",
    "[Nn]u[Gg]et.[Cc]onfig",
)

# Only inputs of the shipped app or package. Tests, docs and workflows are deliberately absent so
# that touching them does not publish an identical build.
FILTERS = {
    "mac": {
        "include": ("mac/**", "shared/**"),
        "exclude": COMMON_EXCLUDES + ("mac/TinyClipsTests/**",),
    },
    "windows": {
        "include": (
            "windows/src/**",
            "windows/*.props",
            "windows/*.targets",
            "windows/*.slnx",
            "windows/*.sln",
            "windows/packaging/New-AppInstaller.ps1",
            "windows/packaging/Assert-DirectPackage.ps1",
            "shared/**",
        ) + NUGET_AND_SDK_INPUTS,
        "exclude": COMMON_EXCLUDES,
    },
    "agent": {
        "include": (
            "agent/src/**",
            "agent/README.md",
            "shared/automation/commands.json",
        ) + NUGET_AND_SDK_INPUTS,
        "exclude": ("**/fixtures/**",),
    },
}


def glob_to_regex(pattern):
    """Translate a path glob: `**` crosses folders, `*` and `?` stay inside one, `[...]` is a set."""
    parts = []
    index = 0
    while index < len(pattern):
        if pattern.startswith("**/", index):
            parts.append("(?:.*/)?")
            index += 3
        elif pattern.startswith("**", index):
            parts.append(".*")
            index += 2
        elif pattern[index] == "*":
            parts.append("[^/]*")
            index += 1
        elif pattern[index] == "?":
            parts.append("[^/]")
            index += 1
        elif pattern[index] == "[":
            end = pattern.index("]", index)
            parts.append(pattern[index:end + 1])
            index = end + 1
        else:
            parts.append(re.escape(pattern[index]))
            index += 1
    return re.compile("^" + "".join(parts) + "$")


def matches(path, patterns):
    return any(glob_to_regex(pattern).match(path) for pattern in patterns)


def relevant_files(platform, changed_files):
    rules = FILTERS[platform]
    return [
        path for path in changed_files
        if matches(path, rules["include"]) and not matches(path, rules["exclude"])
    ]


def changed_files_since(base, head):
    """Files that differ between two commits, or None when `base` cannot be compared."""
    if not base:
        return None
    known = subprocess.run(["git", "cat-file", "-e", f"{base}^{{commit}}"], capture_output=True)
    if known.returncode != 0:
        return None
    diff = subprocess.run(
        ["git", "diff", "--name-only", "--no-renames", "-z", base, head],
        capture_output=True, check=True, text=True,
    )
    return [path for path in diff.stdout.split("\0") if path]


def decide(platform, base, head, changed_files, forced):
    """Returns (build, reason)."""
    if forced:
        return True, "forced"
    if not base:
        return True, "no earlier nightly"
    if base == head:
        return False, "already built from this commit"
    if changed_files is None:
        return True, "the last nightly commit is not in the history"
    relevant = relevant_files(platform, changed_files)
    if relevant:
        shown = ", ".join(relevant[:3]) + (f" and {len(relevant) - 3} more" if len(relevant) > 3 else "")
        return True, f"changed: {shown}"
    return False, "no shipped files changed"


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--head", required=True, help="Commit to build.")
    for platform in PLATFORMS:
        parser.add_argument(f"--{platform}-base", default="", help=f"Commit of the last {platform} nightly.")
    parser.add_argument("--force", default="", help="Comma separated platforms, or 'all', to build regardless.")
    parser.add_argument("--github-output", default=os.environ.get("GITHUB_OUTPUT", ""))
    args = parser.parse_args(argv)

    requested = {item.strip() for item in args.force.split(",") if item.strip()}
    unknown = requested - set(PLATFORMS) - {"all"}
    if unknown:
        parser.error(f"Unknown platform to force: {', '.join(sorted(unknown))}")
    forced_all = "all" in requested

    lines = []
    summary = []
    for platform in PLATFORMS:
        base = getattr(args, f"{platform}_base").strip()
        changed = changed_files_since(base, args.head)
        build, reason = decide(platform, base, args.head, changed, forced_all or platform in requested)
        lines.append(f"{platform}={'true' if build else 'false'}")
        summary.append(f"| {platform} | {'build' if build else 'skip'} | {reason} |")

    print("\n".join(lines))
    print("\n".join(["", "| Platform | Decision | Why |", "| --- | --- | --- |", *summary]), file=sys.stderr)
    if args.github_output:
        with open(args.github_output, "a", encoding="utf-8") as output:
            output.write("\n".join(lines) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
