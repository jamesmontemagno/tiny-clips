import unittest
from xml.dom import minidom

import annotate_appcast

APPCAST = b"""<?xml version="1.0" standalone="yes"?>
<rss xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle" version="2.0">
    <channel>
        <title>Tiny Clips Nightly</title>
        <item>
            <title>2.5.0-nightly.20260520.abc1234</title>
            <sparkle:version>202605200800</sparkle:version>
            <sparkle:shortVersionString>2.5.0-nightly.20260520.abc1234</sparkle:shortVersionString>
            <enclosure url="https://example.test/a.zip" length="1" type="application/octet-stream" sparkle:edSignature="sig"/>
        </item>
    </channel>
</rss>
"""


def read(xml):
    item = minidom.parseString(xml).getElementsByTagName("item")[0]
    description = item.getElementsByTagName("description")
    links = item.getElementsByTagNameNS(annotate_appcast.SPARKLE_NAMESPACE, "releaseNotesLink")
    return item, description, links


class AnnotateTests(unittest.TestCase):
    def test_only_promotes_newer_builds_or_an_identical_retry(self):
        newer = APPCAST.replace(b"202605200800", b"202605210800")
        annotate_appcast.check_promotion(APPCAST, newer)
        annotate_appcast.check_promotion(APPCAST, APPCAST)
        with self.assertRaises(SystemExit):
            annotate_appcast.check_promotion(newer, APPCAST)
        with self.assertRaises(SystemExit):
            annotate_appcast.check_promotion(APPCAST, APPCAST.replace(b"a.zip", b"b.zip"))
        with self.assertRaises(SystemExit):
            annotate_appcast.check_promotion(APPCAST.replace(b"202605200800", b"bad"), newer)

    def test_adds_notes_before_the_enclosure_and_keeps_the_signature(self):
        xml = annotate_appcast.annotate(
            APPCAST, "2.5.0-nightly.20260520.abc1234", "<ul><li>Fix</li></ul>", "https://example.test/notes"
        )
        item, description, links = read(xml)
        self.assertEqual(description[0].firstChild.nodeValue, "<ul><li>Fix</li></ul>")
        self.assertEqual(links[0].firstChild.nodeValue, "https://example.test/notes")
        elements = [node.tagName for node in item.childNodes if node.nodeType == node.ELEMENT_NODE]
        self.assertLess(elements.index("description"), elements.index("enclosure"))
        self.assertIn(b'sparkle:edSignature="sig"', xml)

    def test_running_twice_replaces_the_notes(self):
        once = annotate_appcast.annotate(APPCAST, "2.5.0-nightly.20260520.abc1234", "<p>One</p>", "https://a")
        twice = annotate_appcast.annotate(once, "2.5.0-nightly.20260520.abc1234", "<p>Two</p>", "https://b")
        _, description, links = read(twice)
        self.assertEqual(len(description), 1)
        self.assertEqual(len(links), 1)
        self.assertEqual(description[0].firstChild.nodeValue, "<p>Two</p>")
        self.assertEqual(links[0].firstChild.nodeValue, "https://b")

    def test_refuses_an_appcast_without_the_build(self):
        with self.assertRaises(SystemExit):
            annotate_appcast.annotate(APPCAST, "9.9.9", "<p>x</p>", "https://a")


if __name__ == "__main__":
    unittest.main()
