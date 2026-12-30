import unittest
from pathlib import Path


class WindowsInstallGuidanceTests(unittest.TestCase):
    def test_release_notes_and_summary_use_downloaded_installers(self):
        workflow = (Path(__file__).resolve().parents[2] / ".github/workflows/nightly.yml").read_text()
        notes = workflow.split("      - name: Write release notes", 1)[1].split(
            "      - name: Upload build artifacts", 1
        )[0]
        summary = workflow.split('"### Windows nightly" >> $env:GITHUB_STEP_SUMMARY', 1)[1].split(
            "      - name: Keep only the newest builds", 1
        )[0]
        for guidance in (notes, summary):
            self.assertIn("TinyClips-Nightly-x64.appinstaller", guidance)
            self.assertIn("TinyClips-Nightly-arm64.appinstaller", guidance)
            self.assertIn("Download", guidance)
            self.assertIn("double-click", guidance.lower())
            self.assertNotIn("ms-appinstaller:", guidance)


if __name__ == "__main__":
    unittest.main()
