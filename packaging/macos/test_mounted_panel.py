"""Synthetic event and helper output checks. No GUI or system access."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import probe_bundle as probe


class MountedPanelTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.image = self.root / "panel.png"
        self.row = {}
        self.child = Mock(pid=731)
        self.child.poll.return_value = None

    def test_denials_are_bounded_by_event_and_stage(self):
        data = (b"10:20:30.111 [Warning] Single-instance listener failed\n"
                b"System.Net.Sockets.SocketException (13): Permission denied\n"
                b"10:20:30.112 [Debug] something private: /Users/Example/data\n"
                b"10:20:30.113 [Information] App ready in 12.3 s\n"
                b"10:20:30.114 [Warning] System.IO.IOException: operation not permitted\n"
                b"10:20:30.115 [Debug] denied call EACCES\n")
        path = self.root / "trace"
        path.write_bytes(data + b"10:20:31.111 [Error] System.Net.Http EACCES\n")
        found = probe.classify_denials(path, len(data))
        self.assertEqual(found, {"startup-ipc": 1, "ready-file": 1, "ready-unknown": 1, "shutdown-network": 1})
        self.assertNotIn("Example", json.dumps(found))

    def test_ready_marker_across_chunk_boundary_and_exit(self):
        trace = self.root / "trace"
        trace.write_bytes(b"." * 16380 + b"[Information] App ready in 14 s\n")
        probe.wait_ready(self.child, trace, probe.time.monotonic() + 1)
        self.child.poll.return_value = 0
        with self.assertRaisesRegex(probe.ProbeError, "panel-exit"):
            probe.wait_ready(self.child, trace, probe.time.monotonic() + 1)

    def simulate(self, code, output, width=800):
        def finish(*args, **kwargs):
            self.assertEqual(list(args[:len(probe.OFFLINE)]), probe.OFFLINE)
            self.image.write_bytes(b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR" +
                                   width.to_bytes(4, "big") + (600).to_bytes(4, "big"))
            return subprocess.CompletedProcess(args, code, output, b"private stderr")
        with patch.object(probe, "run", side_effect=finish):
            probe.capture_panel(self.child, self.root / "helper", self.image, {"HOME": str(self.root)}, self.row)

    def test_only_the_live_child_window_with_valid_dimensions_can_pass(self):
        self.simulate(0, b"731 27 800 600\n")
        self.assertEqual((731, 27, 800, 600), tuple(self.row[k] for k in ("panel_pid", "window_id", "width", "height")))
        self.assertEqual(len(self.row["png_sha256"]), 64)
        self.assertNotIn("private", json.dumps(self.row))

    def test_denied_ambiguous_mismatched_and_malformed_results_fail(self):
        for code, output, width, reason in [
            (10, b"", 800, "capture-unavailable"), (12, b"", 800, "capture-window"),
            (0, b"732 27 800 600", 800, "capture-owner"), (0, b"731 0 800 600", 800, "capture-owner"),
            (0, b"731 27 800 600 junk", 800, "capture-format"), (0, b"731 27 800 600", 801, "capture-size")
        ]:
            with self.subTest(reason=reason):
                self.image.unlink(missing_ok=True)
                with self.assertRaisesRegex(probe.ProbeError, reason):
                    self.simulate(code, output, width)

    def test_image_cannot_be_reused_after_exit(self):
        self.child.poll.side_effect = [None, None, 0]
        with self.assertRaisesRegex(probe.ProbeError, "capture-exit"):
            self.simulate(0, b"731 27 800 600")
        with self.assertRaisesRegex(probe.ProbeError, "panel-preflight"):
            self.child.poll.side_effect = None
            self.simulate(0, b"731 27 800 600")


if __name__ == "__main__":
    unittest.main()
