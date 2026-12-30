from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest.mock import patch


class PlayTest(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        home = Path(work.name).resolve()
        self.save = home / "Documents/FM27 AIWB Tests/session-example/Wing Match.fm"
        self.save.parent.mkdir(parents=True)
        self.save.write_bytes(b"test")
        self.save.with_name("Live Test.fm").write_bytes(b"original")
        self.save.with_name("Link.fm").symlink_to(self.save)
        self.play = runpy.run_path(str(Path(__file__).resolve().parents[2] /
                                       "tools/aiwb-trace/Play AIWB.command"))["main"]
        for mock in (patch.object(Path, "home", return_value=home), patch("builtins.print")):
            mock.start()
            self.addCleanup(mock.stop)

    def test_cancel_and_invalid(self):
        with patch("subprocess.run") as run, patch("builtins.input", side_effect=["", "3", "0", "-1"]):
            self.play()
            for _ in range(3):
                with self.assertRaises(SystemExit):
                    self.play()
            run.assert_not_called()

    def test_guard_failure_preserves_copy(self):
        with patch("subprocess.run", side_effect=subprocess.CalledProcessError(1, "guard")) as run, \
                patch("builtins.input", return_value="1"):
            with self.assertRaises(subprocess.CalledProcessError):
                self.play()
            self.assertEqual(run.call_count, 1)
            self.assertEqual(run.call_args.args[0],
                             ["/bin/bash", "tools/visualiser/launch.sh", str(self.save), "--aiwb-role"])
            self.assertTrue(run.call_args.kwargs["check"])

    def test_archive_after_normal_exit(self):
        with patch("subprocess.run") as run, patch("builtins.input", return_value="1"):
            self.play()
            self.assertEqual(run.call_count, 2)
            self.assertEqual(run.call_args.args[0][-1], "tools/aiwb-trace/archive.py")
            self.assertEqual(self.save.read_bytes(), b"test")

    def test_quit_fault_requests_recovery_and_reports_failure(self):
        for code in (-11, 139):
            with patch("subprocess.run", side_effect=[subprocess.CalledProcessError(code, "FM"), None]) as run, \
                    patch("builtins.input", return_value="1"), self.assertRaisesRegex(SystemExit, "abnormally"):
                self.play()
            self.assertEqual(run.call_args.args[0][-2], "--quit-fault")

    def test_duplicate_input_hidden_but_distinct_same_size_save_kept(self):
        live = self.save.with_name("Live Test.fm")
        live.write_bytes(self.save.read_bytes())
        with patch("subprocess.run") as run, patch("builtins.input", return_value="2"):
            with self.assertRaises(SystemExit):
                self.play()
            run.assert_not_called()
            live.write_bytes(b"play")
            self.play()
            self.assertEqual(run.call_args_list[0].args[0][2], str(live))
