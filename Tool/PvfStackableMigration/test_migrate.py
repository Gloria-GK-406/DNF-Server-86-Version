"""Run from the repository root with unittest discovery, no client archive needed."""

import json
import re
import unittest

from migrate import BASE_SHA256, BUFFS, INDEX, NO_DEFAULTS, STOCK, block, overlay, verify_report


class MigrationTests(unittest.TestCase):
    def setUp(self):
        self.path = "stackable/sample.stk"
        self.sources = {
            INDEX: 'Int32 701\nQuotedString A "sample.stk"\n',
            self.path: 'Identifier A "[name]"\nQuotedString W "sample"\n',
            BUFFS: 'Identifier A "[index]"\nInt32 7010\nIdentifier A "[/index]"\n',
        }
        self.potion = {"Tag": "[server timed potion]", "Values": [25], "MissingProbabilityList": [802, 100]}

    def test_build_must_verify_the_exact_overlay_and_archive(self):
        expected = {self.path: "original", BUFFS: "extra"}
        report = {"baseSha256": BASE_SHA256, "outputSha256": "digest", "verified": True,
                  "sourceCount": 2, "changedFiles": [BUFFS, self.path]}
        verify_report(report, expected, "digest")
        for change in ({"verified": False}, {"outputSha256": "other"}, {"baseSha256": "other"},
                       {"sourceCount": 1}, {"changedFiles": [BUFFS, BUFFS]}, {"changedFiles": [BUFFS, "unknown"]}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                verify_report({**report, **change}, expected, "digest")

    def test_references_follow_the_list_and_the_native_table_is_separate(self):
        files = overlay({self.path: self.potion}, self.sources)
        self.assertEqual(self.sources[self.path] + NO_DEFAULTS + block("[server timed potion]", [25]), files[self.path])
        self.assertEqual(self.sources[BUFFS] + block("[index]", [701]) + block("[probability buff list]", [802, 100])
                         + block("[/probability buff list]", []) + block("[/index]", []), files[BUFFS])
        with self.assertRaisesRegex(ValueError, "Already migrated"):
            overlay({self.path: self.potion}, {**self.sources, **files})

    def test_never_overwrites_a_native_mapping(self):
        self.sources[BUFFS] += block("[index]", [701])
        with self.assertRaisesRegex(ValueError, "Native buff mapping already exists"):
            overlay({self.path: self.potion}, self.sources)

    def test_missing_or_ambiguous_template_is_rejected(self):
        for entries in ("", 2 * self.sources[INDEX]):
            with self.subTest(entries=entries), self.assertRaisesRegex(ValueError, "one stock template"):
                overlay({self.path: self.potion}, {**self.sources, INDEX: entries})

    def test_only_supported_int32_operands_are_emitted(self):
        for value in [True, "1", None, 1.0, 2**31, -2**31 - 1]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                block("[server skill points]", [value])

    def test_every_compatibility_entry_has_a_unique_path_and_a_migration(self):
        pairs = json.loads(STOCK.read_text(encoding="utf-8-sig"), object_pairs_hook=list)
        self.assertEqual(len(pairs), len({path.casefold() for path, _ in pairs}))
        entries = {path: dict(declaration) for path, declaration in pairs}
        sources = {INDEX: "", BUFFS: "#!pvf-tokens 1\n"}
        for number, (path, entry) in enumerate(entries.items(), start=1):
            self.assertTrue(entry["Scripts"], path)
            self.assertEqual(len(entry["Scripts"]), len(set(entry["Scripts"])), path)
            for script in entry["Scripts"]:
                self.assertRegex(script, r"^[0-9a-f]{64}$")
            sources[INDEX] += f'Int32 {number}\nQuotedString A "{path.removeprefix("stackable/")}"\n'
            sources[path] = self.sources[self.path]
        output = overlay(entries, sources)
        for path, entry in entries.items():
            self.assertEqual(output[path], sources[path] + NO_DEFAULTS + block(entry["Tag"], entry["Values"]))
            self.assertTrue(re.fullmatch(r"\[server [a-z ]+\]", entry["Tag"]))


if __name__ == "__main__":
    unittest.main()
