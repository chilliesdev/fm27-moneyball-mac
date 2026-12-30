from pathlib import Path
import tempfile
import unittest

from observations import intervals, progression


class ProgressionTest(unittest.TestCase):
    def test_conflicting_restart_excludes_both_endpoints(self):
        line = ("Role menu follow slot=4 dir=-1 ticks=11309,11317 movement=Underlap "
                "start=20.91,-13.67 requested=13.60,8 actual=16.92,-8.16 pivot=-9.79 attack=True\n")
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "LogOutput.log"
            log.write_text(line * 2)
            self.assertEqual(len(list(intervals(log))), 1)
            log.write_text(line + line.replace("16.92", "17.12") * 2)
            with self.assertWarnsRegex(UserWarning, "Excluded conflicting"):
                self.assertEqual(list(intervals(log)), [])

    def test_repeat_requires_adjacent_known_observations_in_one_direction(self):
        def row(tick, direction=1, action="Underlap", pivot="2"):
            return (f"Role menu progress slot=4 dir={direction} tick={tick} movement={action} "
                    f"halfWidth=34 actual=15,11 requested=14,15 pivot={pivot}\n")
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "LogOutput.log"
            log.write_text(row(1200) + row(1216, -1) + row(1232) + row(1248, pivot="") +
                           row(1264) + row(1280, action="HoldWidth") + row(1296) +
                           row(1320) + row(1328) + row(1344, action="Recycle"))
            self.assertEqual(progression(log, repeat=True), {(4, "Recycle"): [1, 1, 1, 1]})

    def test_distinguishes_requests_from_measured_positions(self):
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "LogOutput.log"
            log.write_text(
                "Role menu progress slot=4 movement=Underlap halfWidth=34 actual=27,8 requested=14,15 pivot=0\n"
                "Role menu progress slot=4 movement=Underlap halfWidth=34 actual=14,8 requested=14,15 pivot=\n"
                "Role menu progress slot=64 movement=Recycle halfWidth=34 actual=-10,11 requested=-15,9 pivot=10\n"
                "Role menu progress slot=64 movement=Recycle halfWidth=34 actual=10,11 requested=-15,12 pivot=10\n")
            self.assertEqual(progression(log), {(4, "Underlap"): [2, 1, 1, 0], (64, "Recycle"): [2, 2, 1, 1]})
