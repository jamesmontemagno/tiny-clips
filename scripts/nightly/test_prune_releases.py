import unittest

import prune_releases

TAGS = [
    "mac-nightly",
    "mac-nightly-202605200800-aaaaaaa",
    "mac-nightly-202605210800-bbbbbbb",
    "mac-nightly-202605220800-ccccccc",
    "mac-nightly-test",
    "mac-nightly-test-202605230800-ddddddd",
    "windows-nightly-202605200800-aaaaaaa",
    "v2.5.0-mac",
    "v1.9.0-windows",
]


class StaleTagsTests(unittest.TestCase):
    def test_keeps_the_newest_builds(self):
        self.assertEqual(
            prune_releases.stale_tags(TAGS, "mac-nightly", 2),
            ["mac-nightly-202605200800-aaaaaaa"],
        )

    def test_nothing_is_stale_within_the_limit(self):
        self.assertEqual(prune_releases.stale_tags(TAGS, "mac-nightly", 3), [])

    def test_test_builds_are_a_channel_of_their_own(self):
        self.assertEqual(prune_releases.stale_tags(TAGS, "mac-nightly-test", 1), [])
        self.assertNotIn("mac-nightly-test-202605230800-ddddddd", prune_releases.stale_tags(TAGS, "mac-nightly", 1))

    def test_never_matches_the_rolling_feed_or_stable_releases(self):
        stale = prune_releases.stale_tags(TAGS, "mac-nightly", 1)
        for protected in ("mac-nightly", "mac-nightly-test", "v2.5.0-mac", "v1.9.0-windows"):
            self.assertNotIn(protected, stale)


if __name__ == "__main__":
    unittest.main()
