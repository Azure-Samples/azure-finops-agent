import importlib.util
from pathlib import Path
from types import SimpleNamespace
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / ".github/skills/evaluate-sessions/scripts/export_sessions.py"
SPEC = importlib.util.spec_from_file_location("export_sessions", SCRIPT)
EXPORT = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(EXPORT)


class DeliveryTests(unittest.TestCase):
    def turn(self, *, done=None, answer=True, recovered=False, severed=False):
        exporter = object.__new__(EXPORT.Exporter)
        exporter.args = SimpleNamespace(max_context=100, max_arguments=100, max_tool_result=100)
        at = "2026-01-01T00:00:00Z"
        events = [{"type": "user", "content": "Synthetic question", "timestamp": at}]
        if answer:
            events.append({"type": "assistant", "content": "Synthetic answer", "timestamp": at})
        stream = [{"name": "chat.stream.start", "at": at, "properties": {}}]
        for name, data in [("done", done), ("severed", {} if severed else None),
                           ("recovered", {} if recovered else None)]:
            if data is not None:
                stream.append({"name": "chat.stream." + name, "at": at, "properties": data})
        record, _ = exporter.build({"records": []}, events, {}, {}, {"events": stream})
        return record["turns"][0]["browser"]

    def test_hidden_saved_reply_is_available_not_a_confirmed_view(self):
        done = {"delivery": "unseen", "committedToView": "true", "renderable": "true"}
        b = self.turn(done=done)
        self.assertTrue(b["answerSaved"] and b["renderable"] and b["committedToView"])
        self.assertFalse(b["renderedLive"])
        self.assertIn("hidden", b["deliveryMeaning"])
        self.assertNotIn("deliveryMeaning", self.turn(done=done, answer=False))
        self.assertNotIn("deliveryMeaning", self.turn(done={**done, "renderable": "false"}))

    def test_switch_recovery_and_legacy_streams_remain_distinct(self):
        self.assertTrue(self.turn(done={"delivery": "switched_away", "committedToView": "false"})["switchedAway"])
        self.assertEqual("recovered", self.turn(severed=True, recovered=True)["delivery"])
        self.assertIsNone(self.turn(severed=True)["renderedLive"])
        self.assertTrue(self.turn(done={"committedToView": "true", "renderable": "true"})["renderedLive"])
        self.assertIsNone(EXPORT.Exporter.browser_evidence(None, True))
