import sys
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools/aiwb-trace"))
import steam


class CareerGuard(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.data = Path(tmp.name).resolve() / "profile"
        self.games = self.data / "games"
        self.games.mkdir(parents=True)
        self.wait = self.data / steam.PENDING
        self.backup = self.data.parent / "backups"
        (self.data / ".aiwb-profile").write_text(steam.VERSION)
        self.save = self.games / "Hull.fm"
        self.save.write_bytes(b"original")

    def lock(self):
        steam.lock_games(self.data, self.backup)

    def test_career_hidden_until_activation_and_backup_independent(self):
        self.lock()
        self.assertFalse(self.games.exists())
        self.assertEqual((self.wait / "Hull.fm").read_bytes(), b"original")
        self.lock()
        self.wait.rename(self.games)
        self.save.write_bytes(b"updated")
        self.assertEqual((self.backup / "Hull.fm").read_bytes(), b"original")
        self.lock()
        self.assertEqual((self.backup / "Hull.fm").read_bytes(), b"updated")

        self.assertEqual((self.backup / "previous/Hull.fm").read_bytes(), b"original")

    def test_conflicting_session_preserves_both(self):
        self.lock()
        self.games.mkdir()
        self.save.write_bytes(b"different")
        with self.assertRaises(ValueError):
            self.lock()
        self.assertEqual(self.save.read_bytes(), b"different")
        self.assertEqual((self.wait / "Hull.fm").read_bytes(), b"original")

    def test_redirected_file(self):
        (self.games / "link.fm").symlink_to(self.save)
        with self.assertRaises(ValueError):
            self.lock()
        self.assertTrue(self.save.exists())

    def test_wrong_profile(self):
        (self.data / ".aiwb-profile").write_text("other")
        with self.assertRaises(ValueError):
            self.lock()
        self.assertTrue(self.save.exists())

    def test_bad_copy_keeps_previous_backup(self):
        self.lock()
        self.wait.rename(self.games)
        self.save.write_bytes(b"updated")
        with patch.object(steam.subprocess, "run"):
            with self.assertRaises(ValueError):
                self.lock()
        self.assertEqual(self.save.read_bytes(), b"updated")
        self.assertEqual((self.backup / "Hull.fm").read_bytes(), b"original")

    def test_sandbox_protects_original_backup_and_cloud(self):
        import subprocess
        if not Path("/usr/bin/sandbox-exec").is_file():
            self.skipTest("macOS only")
        original = self.data.parent / "regular"
        (original / "games").mkdir(parents=True)
        (self.data / "cloud").mkdir()
        self.backup.mkdir()
        rules = steam.policy(original, self.data, self.backup)

        def run(*args):
            return subprocess.run(["/usr/bin/sandbox-exec", "-p", rules, *args],
                                  capture_output=True).returncode

        self.assertEqual(run("/usr/bin/touch", self.games / "new.fm"), 0)
        for folder in [original / "games", self.data / "cloud", self.backup, self.data.parent]:
            target = folder / "test.fm"
            self.assertNotEqual(run("/usr/bin/touch", target), 0)
            self.assertFalse(target.exists())
        secret = original / "games/regular.fm"
        secret.write_text("original")
        self.assertNotEqual(run("/bin/cat", secret), 0)

    def test_migration_preserves_original_and_redirects_continue(self):
        import install_steam
        prefs = self.data / "Preferences/version 6"
        prefs.mkdir(parents=True)
        recent = prefs / "last_saved_career.xml"
        recent.write_text(str(self.save))
        target = self.data.parent / "Steam"
        install_steam.prepare_profile(self.data, target, target)
        copy = target / "games/Hull.fm"
        self.assertFalse(self.save.samefile(copy))
        self.assertEqual(self.save.read_bytes(), copy.read_bytes())
        self.assertEqual(recent.read_text(), str(self.save))
        new = steam.preferences_root(target) / recent.relative_to(self.data)
        self.assertEqual(new.read_text(), str(copy))

    def test_wrong_build_prevents_access(self):
        with patch.object(steam.plistlib, "loads", return_value={"CFBundleShortVersionString":"new"}):
            with patch.object(Path, "read_bytes", return_value=b""):
                with self.assertRaisesRegex(ValueError, "Unsupported"):
                    steam.check_build(self.data, {})
        self.assertTrue(self.save.exists())

    def test_hidden_file_inaccessible_until_published(self):
        import subprocess
        if not Path("/usr/bin/sandbox-exec").is_file():
            self.skipTest("macOS only")
        self.lock()
        rules = steam.policy(self.data.parent / "stock", self.data, self.backup)

        def read(path):
            return subprocess.run(["/usr/bin/sandbox-exec", "-p", rules, "/bin/cat", path],
                                  capture_output=True)

        self.assertNotEqual(read(self.wait / self.save.name).returncode, 0)
        self.assertNotEqual(read(self.backup / self.save.name).returncode, 0)
        self.wait.rename(self.games)
        self.assertEqual(read(self.save).stdout, b"original")

    def test_restore_keeps_career_and_refuses_unknown_launcher(self):
        import install_steam as installer
        root = self.data.parent
        stage = root / "stage"
        guard = root / "guard"
        plugin = root / "plugin"
        backup = root / "rollback"
        for folder in (stage, guard, plugin, backup):
            folder.mkdir()
        entry = root / "entry"
        runner = root / "runner"
        runner.write_text("inner")
        entry.write_text("protected")
        base = backup / entry.name
        base.write_text("original")
        (guard / "rollback.txt").write_text(str(backup))
        (backup / "entry.sha256").write_text(steam.digest(entry))
        with patch.multiple(installer, LAUNCHER=entry, BASE_SHA=steam.digest(base), RUNNER=runner,
                            GUARD=guard, PLUGIN=plugin, PROFILE=self.data), \
                patch.object(installer.launch_guard, "check"):
            entry.write_text("changed")
            with self.assertRaises(ValueError):
                installer.rollback_install(stage)
            self.assertEqual(entry.read_text(), "changed")
            entry.write_text("protected")
            installer.rollback_install(stage)
            self.assertEqual(entry.read_text(), "original")
            self.assertEqual(self.save.read_bytes(), b"original")
            self.assertTrue((backup / "removed/plugin").is_dir())

    def test_plugin_update_and_recovery(self):
        import install_steam as installer
        import json
        mod = self.data.parent / "mod"
        guard = mod / "AIWB"
        plugins = mod / "plugins"
        plugin = plugins / "AIWB"
        built = self.data.parent / "build"
        money = self.data.parent / "mod/FM27MoneyballButton/bin/Release/net6.0"
        stage = self.data.parent / "stage"
        for folder in (guard, plugin, built, money, stage):
            folder.mkdir(parents=True)
        targets = [plugin / "AiwbTrace.dll", plugins / "FM27MoneyballButton.dll"]
        manifest = guard / "manifest.json"
        for target, folder in zip(targets, [built, money]):
            target.write_bytes(b"old")
            (folder / target.name).write_bytes(b"new")
        def hashes():
            return {str(p.relative_to(mod)): steam.digest(p) for p in targets}
        manifest.write_text(json.dumps(hashes()))
        def verify(_, expected):
            self.assertEqual(hashes(), expected)
            if targets[0].read_bytes() == b"new" and fail:
                raise ValueError("failed final check")
        with patch.multiple(installer, GUARD=guard, MOD=mod, PROFILE=self.data, PLUGIN=plugin,
                            PLUGINS=plugins, BUILT=built, HERE=self.data.parent / "tools/aiwb-trace"), \
                patch.object(installer.launch_guard, "check") as check, patch.object(steam, "check_build", verify):
            fail = True
            with self.assertRaisesRegex(ValueError, "failed final check"):
                installer.update_plugins(stage)
            self.assertTrue(all(p.read_bytes() == b"old" for p in targets))
            self.assertEqual(json.loads(manifest.read_text()), hashes())
            fail = False
            with patch.object(installer, "datetime") as clock:
                clock.now.return_value.strftime.return_value = "second-backup"
                installer.update_plugins(stage)
            self.assertTrue(all(p.read_bytes() == b"new" for p in targets))
            self.assertEqual(json.loads(manifest.read_text()), hashes())
            self.assertEqual(check.call_count, 2)
            self.assertEqual(self.save.read_bytes(), b"original")
