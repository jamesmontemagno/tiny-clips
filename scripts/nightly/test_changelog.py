import os
import subprocess
import tempfile
import unittest
from pathlib import Path

import changelog


def log_output(*commits):
    return "".join(
        f"{changelog.RECORD}{short}{changelog.FIELD}{subject}\n" + "".join(f"{path}\n" for path in files) + "\n"
        for short, subject, files in commits
    )


class ParseLogTests(unittest.TestCase):
    def test_reads_hash_subject_and_files(self):
        output = log_output(("abc1234", "Fix capture", ["mac/A.swift", "README.md"]), ("def5678", "Docs", ["README.md"]))
        self.assertEqual(
            changelog.parse_log(output),
            [("abc1234", "Fix capture", ["mac/A.swift", "README.md"]), ("def5678", "Docs", ["README.md"])],
        )


class RenderTests(unittest.TestCase):
    def test_escapes_subjects_in_the_html(self):
        markdown, page = changelog.render("mac", [("abc1234", "Handle <b> & more")], "o/r", "base", "head")
        self.assertIn("- Handle <b> & more (`abc1234`)", markdown)
        self.assertIn("Handle &lt;b&gt; &amp; more", page)
        self.assertNotIn("<b>", page)
        self.assertIn("https://github.com/o/r/compare/base...head", page)

    def test_caps_a_long_list(self):
        commits = [(f"{index:07d}", f"Change {index}") for index in range(changelog.MAX_ENTRIES + 5)]
        markdown, _ = changelog.render("mac", commits, "o/r", "", "head")
        self.assertIn("...and 5 more", markdown)
        self.assertIn("https://github.com/o/r/commits/head", markdown)

    def test_an_empty_list_still_says_something(self):
        markdown, page = changelog.render("mac", [], "o/r", "base", "head")
        self.assertIn("Rebuilt from the latest commit.", markdown)
        self.assertIn("Rebuilt from the latest commit.", page)


class CommitsForTests(unittest.TestCase):
    def test_lists_only_commits_that_touched_the_platform(self):
        with tempfile.TemporaryDirectory() as directory:
            def git(*args):
                return subprocess.run(
                    ["git", "-c", "user.name=t", "-c", "user.email=t@example.com", *args],
                    cwd=directory, check=True, capture_output=True, text=True,
                ).stdout.strip()

            def commit(path, message):
                target = Path(directory) / path
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text(message)
                git("add", ".")
                git("commit", "-qm", message)

            git("init", "-q")
            commit("README.md", "start")
            base = git("rev-parse", "HEAD")
            commit("mac/TinyClips/App.swift", "Change the mac app")
            commit("windows/src/TinyClips.App/App.cs", "Change the windows app")
            commit("mac/README.md", "Mac docs")
            head = git("rev-parse", "HEAD")

            previous = Path.cwd()
            try:
                os.chdir(directory)
                self.assertEqual([subject for _, subject in changelog.commits_for("mac", base, head)], ["Change the mac app"])
                self.assertEqual([subject for _, subject in changelog.commits_for("windows", base, head)], ["Change the windows app"])
                # A base that is not in the history falls back to recent history.
                self.assertEqual(
                    [subject for _, subject in changelog.commits_for("mac", "0" * 40, head)],
                    ["Change the mac app"],
                )
            finally:
                os.chdir(previous)


if __name__ == "__main__":
    unittest.main()
