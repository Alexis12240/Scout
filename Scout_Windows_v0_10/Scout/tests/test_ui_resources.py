"""Structural checks for actual shipped XAML dictionaries, independent of WPF."""
from pathlib import Path
import xml.etree.ElementTree as ET
import unittest

ROOT = Path(__file__).parents[1] / "src" / "Scout.App"
KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"

class Resources(unittest.TestCase):
    def test_no_duplicate_resource_keys(self):
        for path in ROOT.rglob("*.xaml"):
            with self.subTest(file=path.name):
                tree = ET.parse(path)
                for node in tree.iter():
                    if not (node.tag.endswith("ResourceDictionary") or node.tag.endswith(".Resources")):
                        continue
                    keys = set()
                    for item in node:
                        key = item.get(KEY)
                        if key is None and item.tag.endswith("Style"):
                            key = "style:" + item.get("TargetType", "")
                        if key is not None:
                            self.assertNotIn(key, keys, f"duplicate resource {key} in {path}")
                            keys.add(key)

if __name__ == "__main__":
    unittest.main()
