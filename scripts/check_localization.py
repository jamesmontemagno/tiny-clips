"""Offline checks for Tiny Clips' native catalogs and newly introduced UI copy."""

import argparse
import collections
import json
from pathlib import Path
import plistlib
import re
import subprocess
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
MAC = ROOT / "mac/TinyClips"
WIN = ROOT / "windows/src/TinyClips.App"
MOBILE = ROOT / "mobile/src/TinyClips.Mobile"
SHARE = ROOT / "mobile/src/TinyClips.Share"
IOS = MOBILE / "Platforms/iOS"
LOCALES = json.loads((ROOT / "shared/localization/locales.json").read_text(encoding="utf-8"))
UID = "{http://schemas.microsoft.com/winfx/2006/xaml}Uid"
PRINTF = re.compile(r"%%|%(?:(\d+)\$)?[-+0 #]*\d*(?:\.\d+)?((?:ll|l|z|h)?[diuoxXfFeEgGaAcCsSp@])")
COMPOSITE = re.compile(r"\{\{|\}\}|\{(\d+)(?:,-?\d+)?(:[^{}]*)?\}")
FILENAME_TOKEN = re.compile(r"\{(?:app|type|date|time|datetime)\}")


def unique(items):
    result = {}
    for key, value in items:
        if key in result:
            raise ValueError(f"duplicate key: {key}")
        result[key] = value
    return result


def arguments(text, mac):
    """Compare indices and types, allowing translators to reorder arguments."""
    found = []
    pattern = PRINTF if mac else COMPOSITE
    indexed = set()
    for match in pattern.finditer(text):
        if match[0] in ("%%", "{{", "}}"):
            continue
        index, spec = match.groups()
        indexed.add(index is not None)
        found.append((int(index) if index else len(found) + 1, spec or ""))
    if mac and ("%" in pattern.sub("", text) or len(indexed) > 1 or any(i < 1 for i, _ in found)):
        raise ValueError(f"malformed printf format: {text}")
    if not mac and re.search(r"[{}]", pattern.sub("", text)):
        raise ValueError(f"malformed composite format: {text}")
    return sorted(found)


def plural_forms(tag):
    if tag in ("ja", "zh-Hans", "ko"):
        return {"other"}
    if tag in ("es", "fr", "pt-BR", "it"):
        return {"one", "many", "other"}
    return {"one", "other"}


def read_mac(data):
    doc = json.loads(data, object_pairs_hook=unique)
    if doc["sourceLanguage"] != "en":
        raise ValueError("English must be the source language")
    result = {}
    for key, item in doc["strings"].items():
        if item.get("extractionState") == "stale":
            raise ValueError(f"{key}: stale")
        result[key] = {}
        for tag, translation in item["localizations"].items():
            forms = translation.get("variations", {}).get("plural")
            if forms is not None and set(forms) != plural_forms(tag):
                raise ValueError(f"{tag}/{key}: incorrect plural forms")
            values = {}
            for form, entry in (forms or {"other": translation}).items():
                unit = entry["stringUnit"]
                if unit["state"] != "translated":
                    raise ValueError(f"{tag}/{key}: {unit['state']}")
                values[form] = unit["value"]
            result[key][tag] = values if forms else values["other"]
    return result


def read_windows(data):
    rows = unique((node.attrib["name"], node.findtext("value")) for node in ET.fromstring(data).findall("data"))
    names = unique((name.casefold(), name) for name in rows)
    for key in rows:
        if "." in key and key.partition(".")[0].casefold() in names:
            raise ValueError(f"{key}: a resource cannot be both a string and a XAML property group")
    return rows


def review_notes(data, mac, language=None):
    """A new, key-specific translator comment can explain unchanged wording."""
    if not data or b"reviewed-unchanged[" not in data:
        return set()
    if mac:
        comments = ((key, item.get("comment", "")) for key, item in json.loads(data)["strings"].items())
    else:
        comments = ((item.attrib["name"], item.findtext("comment", "")) for item in ET.fromstring(data).findall("data"))
    notes = set()
    for key, comment in comments:
        for tag, reason in re.findall(r"(?m)^reviewed-unchanged\[([\w-]+)\]:[ \t]*(\S.*)$", comment):
            if tag not in LOCALES or tag == "en" or (language and tag != language):
                raise ValueError(f"{key}: invalid review language {tag}")
            notes.add((key, tag, reason.strip()))
    return notes


def validate(catalog, previous, mac, reviews=()):
    reviewed = {(key, tag) for key, tag, _ in reviews}
    for key, translations in catalog.items():
        if set(translations) != set(LOCALES):
            yield f"{key}: missing or unexpected locales {sorted(set(translations) ^ set(LOCALES))}"
            continue
        old = previous.get(key, {})
        english = translations["en"]
        plural = isinstance(english, dict)
        source = english["other"] if plural else english or ""
        # Plain labels can look like formats ("100% is", "Tokens: {date}").
        # Validate the actual, unmodified format string at format call sites.
        tokens = sorted(FILENAME_TOKEN.findall(source))
        if plural:
            expected = arguments(source, True)
        elif not mac:
            expected = arguments(FILENAME_TOKEN.sub("", source), False)
        else:
            expected = []
        if plural and expected != [(1, "ld")]:
            yield f"{key}: counts require one %ld argument"
        for tag, value in translations.items():
            if isinstance(value, dict) != plural:
                yield f"{tag}/{key}: inconsistent plural forms"
                continue
            for text in (value.values() if plural else [value]):
                if not text or not text.strip():
                    yield f"{tag}/{key}: empty translation"
                elif sorted(FILENAME_TOKEN.findall(text)) != tokens:
                    yield f"{tag}/{key}: filename token mismatch"
                elif (plural or not mac) and expected != arguments(FILENAME_TOKEN.sub("", text), mac):
                    yield f"{tag}/{key}: placeholder mismatch"
            if "en" in old and old["en"] != english and old.get(tag) == value and (key, tag) not in reviewed:
                yield f"{tag}/{key}: English changed without translation review"
            if not plural and tag != "en" and value and value == english and len(re.findall(r"[a-zA-Z]+", value)) >= 4:
                yield f"{tag}/{key}: untranslated English sentence"


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def before(path, base, tracked):
    name = path.relative_to(ROOT).as_posix()
    return git("show", f"{base}:{name}") if name in tracked else None


def xml_catalog(paths, load, reviews):
    result = collections.defaultdict(dict)
    for tag, path in paths.items():
        data = load(path)
        if data is not None:
            reviews.update(review_notes(data, False, tag))
            for key, value in read_windows(data).items():
                result[key][tag] = value
    return result


def mobile_permissions(load):
    result = collections.defaultdict(dict)
    for tag in LOCALES:
        data = load(IOS / "Resources" / f"{tag}.lproj" / "InfoPlist.strings")
        if data is None:
            continue
        for line in data.decode("utf-8-sig").splitlines():
            if not line.strip():
                continue
            match = re.fullmatch(r'\s*"(\w+)"\s*=\s*(".*")\s*;\s*', line)
            if not match or tag in result[match[1]]:
                raise ValueError(f"{tag}/InfoPlist.strings: invalid or duplicate message")
            result[match[1]][tag] = json.loads(match[2])
    return result


def check_mobile(previous):
    strings = MOBILE / "Resources/Strings"
    paths = {tag: strings / ("Editor.resx" if tag == "en" else f"Editor.{tag}.resx") for tag in LOCALES}
    if set(paths.values()) != set(strings.glob("Editor*.resx")):
        raise ValueError("missing or unexpected mobile resource files")
    reviews, old_reviews = set(), set()
    messages = xml_catalog(paths, Path.read_bytes, reviews)
    old = xml_catalog(paths, previous, old_reviews)
    if not messages:
        raise ValueError("empty mobile catalog")
    yield from validate(messages, old, False, reviews - old_reviews)
    permissions = mobile_permissions(Path.read_bytes)
    yield from validate(permissions, mobile_permissions(previous), False)
    for folder in (IOS, SHARE):
        plist = plistlib.loads((folder / "Info.plist").read_bytes())
        if set(plist.get("CFBundleLocalizations", [])) != set(LOCALES):
            yield f"{folder.name}: missing or unexpected bundle languages"
        if folder == IOS:
            prompts = {k: v for k, v in plist.items() if k.endswith("UsageDescription")}
            if prompts != {k: v.get("en") for k, v in permissions.items()}:
                yield "iOS: usage descriptions must match localized English metadata"
    for folder in (MOBILE, SHARE, ROOT / "mobile/web"):
        for path in folder.rglob("*.cs"):
            if {"bin", "obj"}.intersection(path.parts):
                continue
            source = path.read_text(encoding="utf-8-sig")
            for key in re.findall(r'\b(?:L|Format|Icon|panel\.(?:Number|Toggle|Options|Heading|Swatch|Choice))\("(\w+)"\s*[,)]', source):
                if key not in messages:
                    yield f"{path.name}: missing mobile resource {key}"
    print(f"Mobile: {len(messages)} messages + {len(permissions)} iOS permission prompts")


def check_xaml(path, groups):
    root = ET.parse(path).getroot()
    if root.get(UID) and root.tag.split("}")[-1].endswith("Window"):
        # WinUI cannot apply x:Uid resources to Window, which is not a DependencyObject.
        yield f"{path.name}: set the window title with AppText, not x:Uid"
    for element in root.iter():
        uid = element.get(UID)
        if uid is None:
            continue
        if uid not in groups:
            yield f"{path.name}: missing properties for {uid}"
        for prop in groups.get(uid, ()):
            name = prop.split("]")[-1]
            if name in element.attrib or any(child.tag.endswith("." + name) for child in element):
                yield f"{path.name}: {uid}.{name} overwrites a local attribute or binding"
            if path.name.endswith("SettingsSection.xaml") and name == "Header" and element.tag.endswith(("}SettingsCard", "}SettingsExpander")):
                if not element.get(UID.replace("Uid", "Name")):
                    yield f"{path.name}: {uid} needs a stable x:Name for Settings search"


LABEL = r'"(?:\d+[.)]\s+)?[A-Za-z][^"\n]*"'
LITERALS = {
    ".xaml": re.compile(
        r'\b(?:Text|Content|Header|Title|Subtitle|Description|PlaceholderText|PaneTitle|'
        r'(?:Primary|Secondary|Close)ButtonText|AutomationProperties\.(?:Name|HelpText|FullDescription)|'
        r'ToolTipService\.ToolTip)\s*=\s*' + LABEL),
    ".cs": re.compile(
        r'\b(?:(?:Text|Content|Header|Title|Subtitle|Label|Description|PlaceholderText|ToolTip|'
        r'(?:Primary|Secondary|Close)ButtonText)\s*=|'
        r'(?:AutomationProperties\.Set(?:Name|HelpText|FullDescription)|ToolTipService\.SetToolTip)\([^,]+,|'
        r'(?:Announce|Notify|SetStatus|ShowError|ShowErrorAsync|ShowToast|ShowNotice|ShowNotification|'
        r'ShowMessage|ShowBanner|ShowExportError|ShowOutputWarning|ShowMessageNotification|ShowUpdateCheckNotification|'
        r'CollapsedItem)\()\s*\$?' + LABEL),
    ".swift": re.compile(
        r'\b(?:(?:Text|Label|Button|Toggle|Picker|Section|LabeledContent|Link|Menu|TextField|SecureField|'
        r'ProgressView|GroupBox|ContentUnavailableView|feature|alert|confirmationDialog|navigationTitle|'
        r'help|accessibilityLabel|accessibilityHint|accessibilityValue|setAccessibilityLabel|'
        r'SettingsFormSection|Settings(?:Toggle|Action|Slider)Row|NSMenuItem|addButton|announce|'
        r'noteText|showError|showNotice|showToast)\(\s*(?:(?:title|withTitle|verbatim):\s*)?|'
        r'(?:messageText|informativeText|statusMessage|toolTip|title)\s*=\s*)'
        r'(?:[\w.]+\s*\?\s*)?' + LABEL),
}

# Exact source contexts only. A technical label is not an exemption for a
# sentence that mentions the same format or for another property on the control.
INVARIANTS = {
    "OnboardingWizardWindow.swift": {'Text(verbatim: "TinyClips"'},
    "StartRecordingPanel.swift": {'Text(verbatim: "Studio"'},
    "StudioWindow.swift": {'title = "Tiny Clips Studio"'},
    "SaveService.swift": {'messageText = "TinyClips"'},
    "StudioAnnotationViews.swift": {'Text(verbatim: "Aa"'},
    "GifTrimmerWindow.swift": {'Text("KB"', 'Text("MB"'},
    "PrecisionResultWindow.swift": {'Text(verbatim: "px"'},
    "StudioDemoKitViews.swift": {'Text("SubRip (.srt)"', 'Text("WebVTT (.vtt)"'},
    "ScreenshotEditorControls.swift": {'Text("Aa"'},
    "ScreenshotEditorWindow.swift": {'Text("Aa"'},
    "StudioInspector.xaml.cs": {'Text = "Aa"'},
    "TextAppearancePicker.xaml": {'Text="Aa"'},
    "EditorInspector.xaml": {'Content="B"', 'Content="I"', 'Text="U"', 'Text="S"'},
    "AgentControlSettingsSection.xaml": {'Text="VS Code"', 'Text="GitHub Copilot CLI"'},
    "ScreenshotSettingsSection.xaml": {'Content="PNG"', 'Content="JPEG"', 'Content="WebP"'},
    "StudioAudioExportOptionsPanel.xaml": {
        f'{prop}="{fmt}"' for prop in ("Content", "AutomationProperties.Name") for fmt in ("M4A", "MP3", "WAV")
    },
    "TrayPopupWindow.cs": {'Title = "Tiny Clips"'},
    "SavedClipDialogs.cs": {'Title = "Tiny Clips"'},
    "ClipsLibraryWindow.xaml.cs": {'Content = "Studio"'},
    "GifTrimmerWindow.xaml": {'Content="KB"', 'Content="MB"'},
    "GuideWindow.xaml": {
        'Text="https://github.com/jamesmontemagno/tiny-clips.git"',
        'Text="dnx TinyClips --yes -- pair --name &quot;My agent&quot;&#x0a;dnx TinyClips --yes -- status"',
    },
    "PrecisionResultWindow.cs": {'Text = "px"', 'Title = $"Tiny Clips — {title}"'},
    "RecordingSetupWindow.xaml": {'Text="Studio"'},
    "RegionSelectWindow.xaml": {'Text="X 0 · Y 0 · 0 × 0 px"'},
    "SettingsWindow.xaml": {'Content="Studio"', 'Content="GIF"'},
    "StudioWindow.xaml": {'Title="Studio"', 'Title="Tiny Clips — Studio"', 'Text="Full HD"', 'Text="HD"'},
    "StudioAnnotations.cs": {'Text = "text"'},  # Serialized annotation kind, not its display name.
}
SHORTCUT = re.compile(r'Text="(?:Ctrl|Shift|Alt|Space|Left|Right|Enter|Esc|Home|End|Delete|Page Up|Page Down|F2|[A-Z0-9]|[+;/ -])+"')
REFERENCE = re.compile(r'\b(?:L10n\.(text|format|count)|AppText\.(Get|Format|Count))\(\s*"([^"]+)"')


def references(source, catalog, mac):
    for swift_call, cs_call, key in sorted(set(REFERENCE.findall(source))):
        count = (swift_call or cs_call).lower() == "count"
        count_format = None
        for suffix in (("One", "Many", "Other") if count and not mac else ("",)):
            name = key + suffix
            if name not in catalog:
                yield f"missing resource {name}"
            elif mac and isinstance(catalog[name].get("en"), dict) != count:
                yield f"incorrect plural API for {name}"
            elif not count and (swift_call or cs_call).lower() == "format":
                expected = arguments(catalog[name].get("en") or "", mac)
                if not expected:
                    yield f"{name}: format has no arguments"
                for tag, value in catalog[name].items():
                    if arguments(value, mac) != expected:
                        yield f"{tag}/{name}: placeholder mismatch"
            elif count and not mac:
                current = arguments(catalog[name].get("en") or "", False)
                if current not in ([(0, "")], [(0, ":N0")]):
                    yield f"{name}: counts require one {{0}} or {{0:N0}} argument"
                elif count_format is not None and current != count_format:
                    yield f"{name}: inconsistent plural format"
                count_format = current


def literals(path, source):
    # Compare occurrences per file, not line numbers or project-wide counts.
    result = collections.Counter()
    for raw in LITERALS[path.suffix].findall(source):
        match = re.sub(r"\s+", " ", raw)
        if match in INVARIANTS.get(path.name, ()):
            continue
        if path.name == "HotkeysSettingsSection.xaml" and SHORTCUT.fullmatch(match):
            continue
        result[match] += 1
    return result


def sources():
    for folder, suffixes in [(MAC, [".swift"]), (WIN, [".xaml", ".cs"]), (WIN.parent / "TinyClips.Core", [".cs"])]:
        for suffix in suffixes:
            for path in folder.rglob("*" + suffix):
                if not {"obj", "bin"}.intersection(path.parts):
                    yield path


def check(base, release, inventory):
    tracked = set(git("ls-tree", "-r", "--name-only", base).decode().splitlines()) if base else set()
    changed = set(git("diff", "--name-only", base, "--").decode().splitlines()) if base else set()
    tables = {}
    for table in ("AppStrings", "InfoPlist"):
        path = MAC / f"{table}.xcstrings"
        data, old = path.read_bytes(), before(path, base, tracked)
        tables[table] = read_mac(data)
        reviews = review_notes(data, True) - review_notes(old, True)
        yield from validate(tables[table], read_mac(old) if old else {}, True, reviews)
    mac, metadata = tables["AppStrings"], tables["InfoPlist"]
    reviews, previous_reviews = set(), set()
    paths = {tag: WIN / "Strings" / folder / "Resources.resw" for tag, folder in LOCALES.items()}
    windows = xml_catalog(paths, Path.read_bytes, reviews)
    if not mac or not windows:
        raise ValueError("empty resource catalog")
    previous = xml_catalog(paths, lambda p: before(p, base, tracked), previous_reviews)
    yield from validate(windows, previous, False, reviews - previous_reviews)
    yield from check_mobile(lambda p: before(p, base, tracked))
    for path in MAC.glob("Info*.plist"):
        for key, value in plistlib.loads(path.read_bytes()).items():
            if key.endswith("UsageDescription") and metadata.get(key, {}).get("en") != value:
                yield f"{path.name}: missing or incorrect English {key}"
    for path in WIN.glob("Package*.appxmanifest"):
        for node in ET.parse(path).iter():
            if node.tag.endswith("}VisualElements"):
                desc = node.get("Description", "")
                if not desc.startswith("ms-resource:") or desc[12:] not in windows:
                    yield f"{path.name}: missing localized Description"
    groups = collections.defaultdict(list)
    for key in windows:
        uid, _, prop = key.partition(".")
        if prop:
            groups[uid].append(prop)
    total = 0
    for path in sorted(sources()):
        name = path.relative_to(ROOT).as_posix()
        source = path.read_text(encoding="utf-8-sig")
        if path.suffix == ".xaml":
            yield from check_xaml(path, groups)
        else:
            swift = path.suffix == ".swift"
            for error in references(source, mac if swift else windows, swift):
                yield f"{name}: {error}"
            if path.name == "SettingsSearch.swift":
                for match in re.finditer(r'^\s+(?:localized\(\.\w+,|library\()([^)]+)', source, re.MULTILINE):
                    for key in re.findall(r'"(\w+)"', match[1].partition("keywords:")[0]):
                        if key not in mac:
                            yield f"{name}: missing Settings search resource {key}"
        matches = literals(path, source)
        total += matches.total()
        if inventory and matches:
            print(f"{name}: {matches.total()}")
        if release or (base and (name not in tracked or name in changed)):
            old = None if release else before(path, base, tracked)
            if old:
                matches.subtract(literals(path, old.decode("utf-8-sig")))
            for match in (+matches):
                yield f"{name}: hardcoded UI candidate: {match[:110]}"
    print(f"{len(LOCALES)} languages; macOS: {len(mac)} messages + {len(metadata)} metadata; "
          f"Windows: {len(windows)} messages; {total} literal candidates remaining")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", help="reject new hardcoded copy and stale translations relative to a Git revision")
    parser.add_argument("--release", action="store_true", help="reject remaining legacy literals")
    parser.add_argument("--inventory", action="store_true", help="show candidate counts by source file")
    options = parser.parse_args()
    try:
        errors = list(check(options.base, options.release, options.inventory))
    except (ValueError, KeyError, ET.ParseError) as error:
        sys.exit(f"Invalid localization data: {error}")
    for error in errors:
        print(error, file=sys.stderr)
    sys.exit(bool(errors))
