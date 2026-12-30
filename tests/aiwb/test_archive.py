from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools/aiwb-trace"))
import archive


class RetainSession(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.base = Path(work.name).resolve()
        self.root = self.base / "test"
        for name in ["BepInEx/plugins/AiwbTrace.dll", "BepInEx/LogOutput.log",
                     "data/games/Live Test.fm", "data/games/New Save.fm", "player.log"]:
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("AIWB selector active in isolated client." if name.endswith("Output.log") else name)

    def test_retains_both(self):
        dest = archive.retain(self.root, self.base / "destination")
        for name in ("Live Test.fm", "New Save.fm"):
            self.assertEqual((dest / name).read_text(), "data/games/" + name)
            self.assertTrue((self.root / "data/games" / name).exists())

    def test_wrong_client(self):
        (self.root / "BepInEx/LogOutput.log").write_text("trace only")
        with self.assertRaises(ValueError):
            archive.sources(self.root)

    def test_refuses_links(self):
        (self.root / "data/games/link.fm").symlink_to(self.root / "player.log")
        with self.assertRaises(ValueError):
            archive.sources(self.root)

    def test_bad_copy(self):
        with patch.object(archive, "digest", side_effect=["abc", "def"]):
            with self.assertRaises(ValueError):
                archive.retain(self.root, self.base / "destination")
        self.assertTrue((self.root / "data/games/Live Test.fm").exists())
