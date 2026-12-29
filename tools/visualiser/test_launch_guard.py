"""Exercise the real file lock with inert shells only. Never start FM."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import launch_guard as guard


class LaunchGuardTests(unittest.TestCase):
    def test_client_paths_and_unrelated_helpers(self):
        for name in ("FMSkydive7a67R15", "FMAuto44", "fm"):
            with self.subTest(name=name), self.assertRaises(guard.UnsafeLaunch):
                guard.check_clients(f"  123 /private/tmp/shadow/{name}.app/Contents/MacOS/Football Manager 27")
        for path in ("/test/FMSkydive7a67R4.app/Contents/MacOS/game", "/test/fm", "FM27"):
            with self.assertRaises(guard.UnsafeLaunch):
                guard.check_clients(f"1 /bin/launchd\n345 {path}")
        guard.check_clients("1 /bin/launchd\n 5 /usr/bin/python3\n 6 /usr/bin/fmt")
        with self.assertRaises(guard.UnsafeLaunch):
            guard.check_clients("")

    def test_resource_boundaries(self):
        guard.check_resources("1", guard.MIN_FREE + 1)
        for pressure, free in (("2", 10**11), ("4", 10**11), ("", 10**11),
                               ("1", guard.MIN_FREE), ("1", 0)):
            with self.assertRaises(guard.UnsafeLaunch):
                guard.check_resources(pressure, free)

    def test_refuses_symlinks_and_releases_after_failed_preflight(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "lock"
            with patch.object(guard, "LOCK", path):
                path.symlink_to(Path(directory) / "unrelated")
                with self.assertRaises(OSError):
                    guard.acquire()
                path.unlink()
                with patch.object(guard, "check", side_effect=guard.UnsafeLaunch):
                    with self.assertRaises(guard.UnsafeLaunch):
                        guard.main(["--check"])
                os.close(guard.acquire())

    def test_two_copies_share_lock_until_normal_exit(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            test_driver = root / "driver.py"
            test_driver.write_text(
                "import sys, launch_guard as g\n"
                "g.LOCK = g.Path(__file__).parent / 'lock'\n"
                "g.check = lambda: None\n"
                "try:\n"
                "    g.main(sys.argv[1:])\n"
                "except g.UnsafeLaunch as e:\n"
                "    sys.exit(str(e))\n"
            )
            env = dict(os.environ, PYTHONPATH=str(Path(__file__).resolve().parent),
                       TEST_PYTHON=sys.executable, TEST_DRIVER=str(test_driver))
            copies = []
            for name in ("auto44", "skydive"):
                copy = root / name
                copy.mkdir()
                script = copy / "launch.sh"
                script.write_text(
                    'set -eu\n'
                    'test "$FM27_QA_LAUNCH_PID" = "$$"\n'
                    '"$TEST_PYTHON" -B "$TEST_DRIVER" --recheck\n'
                    'echo ready\nread -r finish || true\n'
                )
                copies.append([sys.executable, "-B", str(test_driver), str(script)])
            with subprocess.Popen(copies[0], env=env, text=True, stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE) as first:
                self.assertEqual(first.stdout.readline().strip(), "ready")
                second = subprocess.run(copies[1], env=env, text=True, input="",
                                        capture_output=True, timeout=5)
                self.assertNotEqual(second.returncode, 0)
                self.assertIn("another QA client", second.stderr)
                self.assertIsNone(first.poll())
                first.communicate("exit\n", timeout=5)
                self.assertEqual(first.returncode, 0)
            retry = subprocess.run(copies[1], env=env, text=True, input="",
                                   capture_output=True, timeout=5, check=True)
            self.assertEqual(retry.stdout.strip(), "ready")


if __name__ == "__main__":
    unittest.main()
