#!/usr/bin/env python3
"""Add release notes to the item of a Sparkle appcast that generate_appcast wrote for a build.

generate_appcast signs the archive and fills in the enclosure but knows nothing about release
notes, so the description and the release notes link are written here.
"""

import argparse
import re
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


def build_identity(xml):
    document = minidom.parseString(xml)
    items = document.getElementsByTagName("item")
    if len(items) != 1:
        raise SystemExit("Expected one nightly appcast item.")
    version = direct_child(items[0], lambda node: is_sparkle(node, "version"))
    stamp = version.firstChild.nodeValue.strip() if version and version.firstChild else ""
    enclosure = direct_child(items[0], lambda node: node.tagName == "enclosure")
    if not re.fullmatch(r"[0-9]{12}", stamp) or not enclosure:
        raise SystemExit("Missing or invalid nightly build version or enclosure.")
    return stamp, enclosure.getAttribute("url"), enclosure.getAttributeNS(SPARKLE_NAMESPACE, "edSignature")


def check_promotion(published, candidate):
    current = build_identity(published)
    new = build_identity(candidate)
    if current[0] > new[0] or (current[0] == new[0] and current != new):
        raise SystemExit(f"Refusing to downgrade or replace nightly build {current[0]} with {new[0]}.")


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
    parser.add_argument("--published-appcast", help="Existing rolling appcast to check before promotion.")
    parser.add_argument("--version", required=True, help="CFBundleShortVersionString of the build.")
    parser.add_argument("--notes-html", required=True, help="File with the HTML for the description.")
    parser.add_argument("--notes-url", required=True, help="Page that shows the full release notes.")
    args = parser.parse_args(argv)

    with open(args.appcast, "rb") as handle:
        appcast = handle.read()
    if args.published_appcast:
        with open(args.published_appcast, "rb") as handle:
            check_promotion(handle.read(), appcast)
    with open(args.notes_html, encoding="utf-8") as handle:
        notes_html = handle.read().strip()
    updated = annotate(appcast, args.version, notes_html, args.notes_url)
    with open(args.appcast, "wb") as handle:
        handle.write(updated)
    return 0


if __name__ == "__main__":
    sys.exit(main())
