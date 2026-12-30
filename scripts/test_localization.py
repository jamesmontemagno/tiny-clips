import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from check_localization import LOCALES, arguments, check_xaml, literals, read_mac, read_windows, references, review_notes, validate


class LocalizationTests(unittest.TestCase):
    def test_formats_allow_reordering_not_type_changes(self):
        self.assertEqual(arguments("%@ %ld%%", True), arguments("%2$ld%% %1$@", True))
        self.assertNotEqual(arguments("%@ %ld", True), arguments("%ld %@", True))
        self.assertEqual(arguments("{0} {1:N2}", False), arguments("{1:N2} {0}", False))
        self.assertNotEqual(arguments("{0} {1:N2}", False), arguments("{1} {0}", False))
        with self.assertRaises(ValueError):
            arguments("{0", False)
        for malformed in ("%q", "%1$@ %ld", "%0$ld"):
            with self.assertRaises(ValueError):
                arguments(malformed, True)

    def test_missing_blank_and_stale_translations(self):
        old = {tag: tag + " {0}" for tag in LOCALES}
        new = dict(old, en="New {0}", es="", de="Ohne Argument")
        del new["ja"]
        self.assertIn("ja", next(validate({"K": new}, {}, False)))
        new["ja"] = "新規 {0}"
        errors = list(validate({"K": new}, {"K": old}, False))
        self.assertIn("es/K: empty translation", errors)
        self.assertIn("de/K: placeholder mismatch", errors)
        self.assertIn("fr/K: English changed without translation review", errors)

    def test_duplicate_and_stale_catalog_entries(self):
        with self.assertRaisesRegex(ValueError, "duplicate"):
            read_windows('<root><data name="Test"/><data name="test"/></root>')
        with self.assertRaisesRegex(ValueError, "stale"):
            read_mac('{"sourceLanguage":"en","strings":{"Message":{"extractionState":"stale"}}}')
        with self.assertRaisesRegex(ValueError, "property group"):
            read_windows('<root><data name="Key"/><data name="KEY.Text"/></root>')

    def test_review_covers_only_the_specified_translation_and_change(self):
        comment = b'reviewed-unchanged[de]: German already uses sentence case'
        mac = review_notes(b'{"strings":{"K":{"comment":"' + comment + b'"}}}', True)
        xml = b'<root><data name="K"><comment>' + comment + b'</comment></data></root>'
        self.assertEqual(mac, review_notes(xml, False, "de"))
        with self.assertRaisesRegex(ValueError, "invalid review language"):
            review_notes(xml, False, "fr")
        previous = {"K": {tag: tag for tag in LOCALES}}
        current = {"K": dict(previous["K"], en="Changed")}
        errors = list(validate(current, previous, True, mac))
        self.assertIn("fr/K: English changed without translation review", errors)
        self.assertNotIn("de/K: English changed without translation review", errors)
        self.assertIn("de/K: English changed without translation review",
                      list(validate(current, previous, True, mac - review_notes(xml, False, "de"))))

    def test_plural_variants_are_required(self):
        with self.assertRaisesRegex(ValueError, "plural forms"):
            read_mac('{"sourceLanguage":"en","strings":{"Count":{"localizations":{"fr":'
                     '{"variations":{"plural":{"other":{}}}}}}}}')
        messages = {"ClipsOne": {"en": "{0} clip"}, "ClipsOther": {"en": "{0} clips"}}
        self.assertEqual(list(references('AppText.Count("Clips", n)', messages, False)),
                         ["missing resource ClipsMany"])
        grouped = {f"Clips{form}": {"en": "{0:N0} clips"} for form in ("One", "Other", "Many")}
        self.assertFalse(list(references('AppText.Count("Clips", n)', grouped, False)))
        grouped["ClipsOther"]["en"] = "{1:N0} clips"
        self.assertIn("counts require", next(references('AppText.Count("Clips", n)', grouped, False)))
        grouped["ClipsOther"]["en"] = "{0} clips"
        self.assertIn("inconsistent plural format", next(references('AppText.Count("Clips", n)', grouped, False)))

    def test_static_percentages_are_not_printf_formats(self):
        messages = {"Zoom": {tag: f"{tag} 100 %" for tag in LOCALES}}
        messages["Zoom"]["en"] = "25% to 1000%. 100% is original size."
        self.assertFalse(list(validate(messages, {}, True)))
        with self.assertRaisesRegex(ValueError, "printf"):
            list(references('L10n.format("Zoom", value)', messages, True))
        messages["Zoom"] = {"en": "Zoom %ld%%", "es": "Zoom %@%%"}
        self.assertIn("es/Zoom: placeholder mismatch", list(references('L10n.format("Zoom", n)', messages, True)))

    def test_filename_tokens_are_invariant_not_composite_format_items(self):
        messages = {"Example": {tag: f"{tag}: {{date}} {{time}}" for tag in LOCALES}}
        messages["Example"]["de"] = "Beispiel: {time} {date}"
        for mac in [True, False]:
            self.assertFalse(list(validate(messages, {}, mac)))
        with self.assertRaisesRegex(ValueError, "composite"):
            list(references('AppText.Format("Example", value)', messages, False))
        messages["Example"]["es"] = "Ejemplo: {date}"
        for mac in [True, False]:
            self.assertIn("es/Example: filename token mismatch", list(validate(messages, {}, mac)))

    def test_replacing_a_legacy_literal_cannot_hide_new_copy(self):
        path = Path("Example.swift")
        old = literals(path, 'Text("Old")')
        current = literals(path, 'Text(L10n.text("New")).accessibilityLabel("New")')
        self.assertEqual(current - old, {'accessibilityLabel("New"': 1})

    def test_helper_and_numbered_guide_copy_is_not_missed(self):
        self.assertEqual(literals(Path("GuideWindow.xaml"),
                                  '<GuideRow Title="2. Save" Subtitle="Choose a file" />').total(), 2)
        self.assertEqual(literals(Path("GuideWindow.swift"),
                                  'feature("Help", detail); alert.addButton(withTitle: "Retry")').total(), 2)
        self.assertEqual(literals(Path("Capture.cs"),
                                  'Announce("Done", id); ShowError($"Save failed: {reason}");').total(), 2)
        self.assertTrue(literals(Path("Studio.swift"), 'noteText("Untranslated note")'))
        self.assertTrue(literals(Path("Trim.swift"), 'alert.messageText = unsaved ? "Save?" : "Open?"'))
        self.assertEqual(literals(Path("Studio.cs"),
                                  'ShowExportError("Review the step"); ShowMessageNotification("Retry");').total(), 2)

    def test_invariants_are_local_to_a_control_and_do_not_cover_prose(self):
        self.assertFalse(literals(Path("HotkeysSettingsSection.xaml"), 'Text="Ctrl+Shift+S / Esc"'))
        self.assertTrue(literals(Path("HotkeysSettingsSection.xaml"), 'Text="Ctrl+S to save"'))
        self.assertFalse(literals(Path("ScreenshotSettingsSection.xaml"), 'Content="PNG"'))
        self.assertTrue(literals(Path("ScreenshotSettingsSection.xaml"), 'Content="PNG image"'))
        self.assertTrue(literals(Path("AnotherPage.xaml"), 'Content="PNG"'))

    def test_uid_cannot_overwrite_binding(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / "Test.xaml"
            path.write_text('<TextBlock xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" '
                            'x:Uid="Title" Text="{x:Bind Title}"/>', encoding="utf-8")
            self.assertIn("overwrites", next(check_xaml(path, {"Title": ["Text"]})))
            self.assertIn("missing", next(check_xaml(path, {})))

    def test_root_window_cannot_use_uid(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / "Test.xaml"
            path.write_text('<Window xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Uid="Picker"/>',
                            encoding="utf-8")
            self.assertIn("window title", next(check_xaml(path, {"Picker": ["Title"]})))
