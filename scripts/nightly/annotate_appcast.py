#!/usr/bin/env python3
"""Add release notes to the item of a Sparkle appcast that generate_appcast wrote for a build.

generate_appcast signs the archive and fills in the enclosure but knows nothing about release
notes, so the description and the release notes link are written here.
"""

import argparse
import sys
from xml.dom import minidom

SPARKLE_NAMESPACE = "http://www.andymatuschak.org/xml-namespaces/sparkle"


def direct_child(parent, predicate):
    for node in parent.childNodes:
        if node.nodeType == node.ELEMENT_NODE and predicate(node):
            return node
    return None


def is_sparkle(node, name):
    return node.namespaceURI == SPARKLE_NAMESPACE and node.localName == name


def replace_text(node, text, document, cdata=False):
    while node.firstChild is not None:
        node.removeChild(node.firstChild)
    node.appendChild(document.createCDATASection(text) if cdata else document.createTextNode(text))


def annotate(appcast_xml, short_version, notes_html, notes_url):
    """Returns the appcast with notes on the item whose sparkle:shortVersionString matches."""
    document = minidom.parseString(appcast_xml)

    target = None
    for item in document.getElementsByTagName("item"):
        version = direct_child(item, lambda node: is_sparkle(node, "shortVersionString"))
        if version is not None and version.firstChild is not None and version.firstChild.nodeValue == short_version:
            target = item
            break
    if target is None:
        raise SystemExit(f"Could not find appcast item for version {short_version}")

    enclosure = direct_child(target, lambda node: node.tagName == "enclosure")

    def ensure(existing, create):
        if existing is not None:
            return existing
        created = create()
        if enclosure is not None:
            target.insertBefore(created, enclosure)
        else:
            target.appendChild(created)
        return created

    description = ensure(
        direct_child(target, lambda node: node.tagName == "description"),
        lambda: document.createElement("description"),
    )
    replace_text(description, notes_html, document, cdata=True)

    link = ensure(
        direct_child(target, lambda node: is_sparkle(node, "releaseNotesLink")),
        lambda: document.createElementNS(SPARKLE_NAMESPACE, "sparkle:releaseNotesLink"),
    )
    replace_text(link, notes_url, document)

    return document.toprettyxml(indent="    ", encoding="utf-8")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--appcast", required=True, help="appcast.xml to update in place.")
    parser.add_argument("--version", required=True, help="CFBundleShortVersionString of the build.")
    parser.add_argument("--notes-html", required=True, help="File with the HTML for the description.")
    parser.add_argument("--notes-url", required=True, help="Page that shows the full release notes.")
    args = parser.parse_args(argv)

    with open(args.appcast, "rb") as handle:
        appcast = handle.read()
    with open(args.notes_html, encoding="utf-8") as handle:
        notes_html = handle.read().strip()
    updated = annotate(appcast, args.version, notes_html, args.notes_url)
    with open(args.appcast, "wb") as handle:
        handle.write(updated)
    return 0


if __name__ == "__main__":
    sys.exit(main())
