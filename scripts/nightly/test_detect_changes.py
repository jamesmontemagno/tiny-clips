import os
import subprocess
import tempfile
import unittest
from pathlib import Path

import detect_changes as nightly


class RelevantFilesTests(unittest.TestCase):
    def test_each_platform_only_sees_its_own_shipped_files(self):
        changed = [
            "mac/TinyClips/CaptureManager.swift",
            "windows/src/TinyClips.App/App.xaml.cs",
            "agent/src/TinyClips.Cli/Program.cs",
        ]
        self.assertEqual(nightly.relevant_files("mac", changed), [changed[0]])
        self.assertEqual(nightly.relevant_files("windows", changed), [changed[1]])
        self.assertEqual(nightly.relevant_files("agent", changed), [changed[2]])

    def test_docs_tests_and_workflows_do_not_trigger_a_build(self):
        changed = [
            "README.md",
            "CHANGELOG.md",
            "docs/agent-integration.md",
            "mac/README.md",
            "mac/TinyClipsTests/SaveServiceTests.swift",
            "windows/tests/TinyClips.Core.Tests/TrayRefreshTests.cs",
            "windows/CHANGELOG.md",
            "windows/packaging/README.md",
            "agent/tests/TinyClips.Cli.Tests/CliTests.cs",
            "agent/CHANGELOG.md",
            ".github/workflows/nightly.yml",
            "shared/automation/README.md",
            "shared/studio/fixtures/basic/project.json",
        ]
        for platform in nightly.PLATFORMS:
            self.assertEqual(nightly.relevant_files(platform, changed), [], platform)

    def test_shared_inputs_trigger_the_platforms_that_bundle_them(self):
        self.assertEqual(nightly.relevant_files("mac", ["shared/studio/StudioMagnify.hlsl"]), ["shared/studio/StudioMagnify.hlsl"])
        self.assertEqual(nightly.relevant_files("windows", ["shared/backgrounds/catalog.json"]), ["shared/backgrounds/catalog.json"])
        self.assertEqual(nightly.relevant_files("agent", ["shared/automation/commands.json"]), ["shared/automation/commands.json"])
        self.assertEqual(nightly.relevant_files("agent", ["shared/studio/StudioMagnify.hlsl"]), [])

    def test_the_agent_readme_ships_inside_the_package(self):
        self.assertEqual(nightly.relevant_files("agent", ["agent/README.md"]), ["agent/README.md"])

    def test_nuget_config_matches_either_casing(self):
        for name in ("NuGet.Config", "nuget.config", "NuGet.config"):
            self.assertEqual(nightly.relevant_files("windows", [name]), [name], name)


class DecideTests(unittest.TestCase):
    def test_builds_when_there_is_no_earlier_nightly(self):
        self.assertEqual(nightly.decide("mac", "", "abc", [], False), (True, "no earlier nightly"))

    def test_skips_when_the_commit_was_already_built(self):
        self.assertEqual(nightly.decide("mac", "abc", "abc", [], False)[0], False)

    def test_builds_when_the_last_commit_is_gone_from_the_history(self):
        self.assertEqual(nightly.decide("mac", "old", "new", None, False)[0], True)

    def test_force_builds_even_without_relevant_changes(self):
        self.assertEqual(nightly.decide("mac", "old", "new", ["README.md"], True), (True, "forced"))

    def test_skips_a_platform_without_shipped_changes(self):
        build, _ = nightly.decide("windows", "old", "new", ["mac/TinyClips/Info.plist"], False)
        self.assertFalse(build)


class GitDiffTests(unittest.TestCase):
    def test_lists_files_that_differ_between_commits(self):
        with tempfile.TemporaryDirectory() as directory:
            def git(*args):
                return subprocess.run(
                    ["git", "-c", "user.name=t", "-c", "user.email=t@example.com", *args],
                    cwd=directory, check=True, capture_output=True, text=True,
                ).stdout.strip()

            git("init", "-q")
            (Path(directory) / "a.txt").write_text("1")
            git("add", ".")
            git("commit", "-qm", "first")
            first = git("rev-parse", "HEAD")
            (Path(directory) / "mac").mkdir()
            (Path(directory) / "mac" / "App.swift").write_text("2")
            git("add", ".")
            git("commit", "-qm", "second")
            second = git("rev-parse", "HEAD")

            previous = Path.cwd()
            try:
                os.chdir(directory)
                self.assertEqual(nightly.changed_files_since(first, second), ["mac/App.swift"])
                self.assertIsNone(nightly.changed_files_since("0" * 40, second))
                self.assertIsNone(nightly.changed_files_since("", second))
            finally:
                os.chdir(previous)


if __name__ == "__main__":
    unittest.main()
