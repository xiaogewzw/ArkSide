from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from ..domain import DEFAULT_DATA, RecognitionError, is_disabled, load_data, resolve_catalog_path, select_operators


class RuleTests(unittest.TestCase):
    def setUp(self):
        self.bans = {"mainCovenant": ["谢拉格", "维多利亚"], "viceCovenant": ["坚守", "奥术"]}

    def op(self, main=(), vice=()):
        return {"name": "测试干员", "mainCovenant": list(main), "viceCovenant": list(vice)}

    def test_nonempty_main_has_priority_over_banned_vice(self):
        self.assertFalse(is_disabled(self.op(["炎"], ["坚守"]), self.bans))

    def test_all_main_banned_even_when_vice_available(self):
        self.assertTrue(is_disabled(self.op(["谢拉格", "维多利亚"], ["精准"]), self.bans))

    def test_one_main_available_is_enough(self):
        self.assertFalse(is_disabled(self.op(["谢拉格", "炎"]), self.bans))

    def test_no_main_and_all_vice_banned(self):
        self.assertTrue(is_disabled(self.op(vice=["坚守", "奥术"]), self.bans))

    def test_no_main_and_one_vice_available(self):
        self.assertFalse(is_disabled(self.op(vice=["坚守", "精准"]), self.bans))

    def test_both_empty_is_available(self):
        self.assertFalse(is_disabled(self.op(), self.bans))

    def test_unknown_ban_is_rejected(self):
        options, operators = load_data()
        with self.assertRaises(RecognitionError):
            select_operators(operators, {"mainCovenant": ["不存在"], "viceCovenant": []}, options)

    def test_operator_data_is_valid_and_complete(self):
        options, operators = load_data()
        self.assertEqual(len(operators), 142)
        self.assertEqual(len(options["mainCovenant"]), 10)
        self.assertEqual(len(options["viceCovenant"]), 16)

    def test_archive_resolution_uses_the_latest_valid_filename_date(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            latest = root / "干员详细数据26-12-02.json"
            for path in (latest, root / "干员详细数据26-11-08.json", root / "干员详细数据99-99-99.json",
                         root / "干员详细信息.json"):
                path.touch()
            self.assertEqual(resolve_catalog_path(root), latest)

    def test_explicit_catalog_overrides_the_default_and_accepts_utf8_bom(self):
        archived = DEFAULT_DATA / "干员详细数据26-11-08.json"
        with TemporaryDirectory() as folder:
            custom = Path(folder) / "选中的自定义数据.JSON"
            custom.write_bytes(b"\xef\xbb\xbf" + archived.read_bytes())
            _, selected = load_data(DEFAULT_DATA, catalog_file=custom)
            _, default = load_data(DEFAULT_DATA)
            self.assertEqual(len(selected), 141)
            self.assertEqual(len(default), 142)
