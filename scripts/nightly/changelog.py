#!/usr/bin/env python3
"""Write the release notes for a nightly: the commits since the last one that touched the platform.

The same path rules as detect_changes.py decide what counts, so the notes list the changes that
made the build necessary and leave out commits that only touched docs or tests.
"""

import argparse
import html
import subprocess
import sys

from detect_changes import PLATFORMS, relevant_files

MAX_ENTRIES = 30
FIRST_NIGHTLY_ENTRIES = 10
RECORD = "\x1e"
FIELD = "\x1f"


def parse_log(output):
    """Turns `git log --name-only` output into (short hash, subject, [files]) tuples."""
    commits = []
    for record in output.split(RECORD):
        lines = [line for line in record.split("\n") if line]
        if not lines or FIELD not in lines[0]:
            continue
        short, subject = lines[0].split(FIELD, 1)
        commits.append((short, subject, lines[1:]))
    return commits


def commits_for(platform, base, head):
    """Commits newest first. Without a usable base this is a bounded look at recent history."""
    known = bool(base) and subprocess.run(
        ["git", "cat-file", "-e", f"{base}^{{commit}}"], capture_output=True
    ).returncode == 0
    command = ["git", "log", head if not known else f"{base}..{head}", "--no-merges", "--name-only", "--no-renames",
               f"--pretty=format:{RECORD}%h{FIELD}%s"]
    if not known:
        command.insert(3, "-n200")
    output = subprocess.run(command, capture_output=True, check=True, text=True).stdout
    matching = [
        (short, subject) for short, subject, files in parse_log(output)
        if relevant_files(platform, files)
    ]
    return matching if known else matching[:FIRST_NIGHTLY_ENTRIES]


def render(platform, commits, repo, base, head):
    shown = commits[:MAX_ENTRIES]
    hidden = len(commits) - len(shown)
    compare = f"https://github.com/{repo}/compare/{base}...{head}" if base else f"https://github.com/{repo}/commits/{head}"

    markdown = ["### What's changed"]
    page = ["<h3>What's changed</h3>"]
    if shown:
        markdown += [f"- {subject} (`{short}`)" for short, subject in shown]
        page.append("<ul>")
        page += [f"<li>{html.escape(subject)} ({html.escape(short)})</li>" for short, subject in shown]
        page.append("</ul>")
    else:
        markdown.append("- Rebuilt from the latest commit.")
        page.append("<p>Rebuilt from the latest commit.</p>")
    if hidden > 0:
        markdown.append(f"- ...and {hidden} more")
        page.append(f"<p>...and {hidden} more.</p>")
    markdown += ["", f"[Full comparison]({compare})"]
    page.append(f'<p><a href="{html.escape(compare, quote=True)}">Full comparison</a></p>')
    return "\n".join(markdown) + "\n", "".join(page)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", required=True, choices=PLATFORMS)
    parser.add_argument("--base", default="", help="Commit of the last nightly for this platform.")
    parser.add_argument("--head", required=True)
    parser.add_argument("--repo", required=True, help="owner/name, for the comparison link.")
    parser.add_argument("--markdown-out", required=True)
    parser.add_argument("--html-out", required=True)
    args = parser.parse_args(argv)

    commits = commits_for(args.platform, args.base.strip(), args.head)
    markdown, page = render(args.platform, commits, args.repo, args.base.strip(), args.head)
    with open(args.markdown_out, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(markdown)
    with open(args.html_out, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(page)
    return 0


if __name__ == "__main__":
    sys.exit(main())
