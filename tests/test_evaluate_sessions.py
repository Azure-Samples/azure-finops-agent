import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1] / ".github/skills/evaluate-sessions/scripts"


def load(name):
    spec = importlib.util.spec_from_file_location(name, SCRIPTS / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


EXPORT = load("export_sessions")
JUDGE = load("judge_sessions")


def turn(number, question="What did we spend?", answer="USD 10.", context=None, filler=0, at="2026-01-05T10:00:00Z", browser=None):
    return {"turn": number, "at": at, "question": question, "hostContext": context, "browser": browser, "answers": [answer],
            "toolCalls": [{"tool": "QueryAzure", "result": "x" * filler}]}


def conversation(name, turns, owner="owner-a", kind="anonymous", countries=None):
    return {"conversation": name, "owner": owner, "ownerKind": kind, "clientCountries": countries, "turnCount": len(turns), "turns": turns}


def verdict(name, score, turns=1, part=None, classification="fulfilled", problems=()):
    row = {"conversation": name, "turns": turns, "score": score, "classification": classification,
           "userGoal": "goal", "summary": "summary", "problems": list(problems)}
    return row | ({"part": part} if part else {})


class SplitTests(unittest.TestCase):
    def test_a_long_conversation_is_split_between_turns_and_keeps_every_turn(self):
        turns = [turn(1, context="[CONTEXT: signed in]\n[TIME: now]", filler=1_500)]
        turns += [turn(n, question=f"Question {n}", answer="long " * 1_000, context="[TIME: now]", filler=1_500) for n in range(2, 13)]
        record = conversation("long", turns)

        parts, too_large = JUDGE.split_record(record, 24_000)

        self.assertGreater(len(parts), 1)
        self.assertEqual([], too_large)
        self.assertEqual(turns, [t for part in parts for t in part["turns"]])
        for number, part in enumerate(parts, 1):
            self.assertLessEqual(len(json.dumps(part, ensure_ascii=False)), 24_000)
            self.assertEqual({"number": number, "of": len(parts), "firstTurn": part["turns"][0]["turn"],
                              "lastTurn": part["turns"][-1]["turn"]}, part["part"])
        self.assertNotIn("earlier", parts[0])
        earlier = parts[1]["earlier"]
        self.assertEqual("[CONTEXT: signed in]\n[TIME: now]", earlier["hostContext"])
        self.assertEqual(parts[1]["part"]["firstTurn"] - 1, earlier["turns"][-1]["turn"])
        self.assertIn("[cut:", earlier["turns"][-1]["answer"])

    def test_a_conversation_that_fits_is_sent_unchanged(self):
        record = conversation("short", [turn(1), turn(2)])
        self.assertEqual(([record], []), JUDGE.split_record(record, 24_000))

    def test_only_a_turn_too_large_on_its_own_is_left_out_and_named(self):
        record = conversation("mixed", [turn(1), turn(2, filler=30_000), turn(3)])
        parts, too_large = JUDGE.split_record(record, 10_000)
        self.assertEqual([2], too_large)
        self.assertEqual([1, 3], [t["turn"] for part in parts for t in part["turns"]])

    def test_a_turn_that_fits_without_all_the_background_is_still_rated(self):
        long_answers = [turn(n, answer="long " * 1_000, context="[CONTEXT: signed in]") for n in range(1, 4)]
        for room, expected in ((2_500, 2), (1_000, 0), (90, None)):
            with self.subTest(room=room):
                record = conversation("near", long_answers + [turn(4)])
                bare = len(json.dumps(record | {"turns": [turn(4)]}, ensure_ascii=False))
                record["turns"][3] = turn(4, filler=20_000 - bare - room)
                parts, too_large = JUDGE.split_record(record, 20_000)
                self.assertEqual([], too_large)
                self.assertEqual([4], [t["turn"] for t in parts[-1]["turns"]])
                self.assertLessEqual(len(json.dumps(parts[-1], ensure_ascii=False)), 20_000)
                earlier = parts[-1].get("earlier")
                self.assertEqual(expected, earlier and len(earlier["turns"]))
                self.assertEqual(expected is not None, bool(earlier) and earlier["hostContext"] == "[CONTEXT: signed in]")


class SummaryTests(unittest.TestCase):
    def summarize(self, rows, manifest=(), too_large=None, exported=()):
        with tempfile.TemporaryDirectory() as folder:
            export = Path(folder)
            (export / "conversations").mkdir()
            for conversation in exported:
                (export / "conversations" / f"{conversation}.json").write_text("{}", encoding="utf-8")
            for name, lines in (("ratings", rows), ("manifest", manifest)):
                (export / f"{name}.jsonl").write_text("".join(json.dumps(line) + "\n" for line in lines), encoding="utf-8")
            return JUDGE.summarize(export, too_large)

    def test_parts_count_as_one_conversation_weighted_by_turns(self):
        slow = {"turn": 1, "category": "slow_or_inefficient", "severity": "low", "description": "", "evidence": ""}
        summary = self.summarize([
            verdict("long", 9, 9, {"number": 1, "of": 2, "firstTurn": 1, "lastTurn": 9}, problems=[slow]),
            verdict("long", 4, 1, {"number": 2, "of": 2, "firstTurn": 10, "lastTurn": 10}, "failed", [slow | {"turn": 10}]),
            verdict("short", 6),
        ])
        self.assertEqual((2, 3, 0), (summary["rated"], summary["verdicts"], summary["notFullyRated"]))
        self.assertEqual(7.25, summary["meanScore"])
        self.assertEqual(2, sum(summary["histogram"].values()))
        self.assertEqual({"partial": 1, "fulfilled": 1}, summary["byClassification"])
        self.assertEqual((1, 2), tuple(summary["problemCategories"]["slow_or_inefficient"][key] for key in ("conversations", "problems")))

    def test_a_conversation_counts_only_when_every_part_has_a_verdict(self):
        first = verdict("long", 9, 9, {"number": 1, "of": 2, "firstTurn": 1, "lastTurn": 9})
        summary = self.summarize([first, verdict("short", 6)])
        self.assertEqual((1, 1, 2, 6), tuple(summary[key] for key in ("rated", "notFullyRated", "verdicts", "meanScore")))
        self.assertEqual(["short"], [row["conversation"] for row in summary["lowest"]])

    def test_a_conversation_with_a_turn_too_large_to_rate_is_left_out(self):
        rated = [verdict("long", 9, 9, {"number": 1, "of": 2, "firstTurn": 1, "lastTurn": 9}),
                 verdict("long", 9, 1, {"number": 2, "of": 2, "firstTurn": 11, "lastTurn": 11})]
        summary = self.summarize([*rated, verdict("short", 6)], too_large={"long": [10]})
        self.assertEqual((1, 1, 1, 6), tuple(summary[key] for key in ("rated", "notFullyRated", "turnsTooLargeToRate", "meanScore")))
        summary = self.summarize([verdict("short", 6)], too_large={"long": [1, 2]}, exported=("long", "short"))
        self.assertEqual((1, 1, 2, 6), tuple(summary[key] for key in ("rated", "notFullyRated", "turnsTooLargeToRate", "meanScore")))

    def test_a_conversation_without_any_verdict_is_counted(self):
        summary = self.summarize([verdict("short", 6)], exported=("failed", "short", "skipped"))
        self.assertEqual((1, 2, 3), tuple(summary[key] for key in ("rated", "notFullyRated", "conversations")))

    def test_likely_probes_stay_in_the_mean_and_are_reported_apart(self):
        summary = self.summarize([verdict("probe", 10), verdict("person", 5)],
                                 [{"conversation": "probe", "likelyProbe": True}, {"conversation": "person", "likelyProbe": False}])
        self.assertEqual((7.5, 1, 5), (summary["meanScore"], summary["likelyProbes"], summary["meanScoreWithoutLikelyProbes"]))


class ProbeTests(unittest.TestCase):
    def test_only_repeated_single_questions_without_telemetry_are_marked(self):
        def single(name, minute, **options):
            details = {key: options.pop(key) for key in ("question", "browser") if key in options}
            return conversation(name, [turn(1, at=f"2026-01-05T{10 + minute // 60}:{minute % 60:02}:00Z", **details)],
                                **({"owner": f"owner-{name}"} | options))

        records = [
            single("first", 0), single("second", 20, question="what did  we spend?"),
            single("three-hours-later", 200),
            single("another-question", 5, question="Which VMs are idle?"),
            single("with-telemetry", 5, browser={"delivery": "rendered"}),
            single("with-country", 5, countries=["Norway"]),
            single("signed-in", 5, kind="entra"),
            single("returning-1", 5, owner="returning"), single("returning-2", 6, owner="returning"),
        ]
        self.assertEqual({"first", "second"}, EXPORT.likely_probes(records))


class RubricTests(unittest.TestCase):
    def test_a_reply_finished_in_a_background_tab_counts_as_delivered(self):
        self.assertIn("unseen (with renderedLive false) is a delivered answer, never a delivery failure", JUDGE.RUBRIC)


if __name__ == "__main__":
    unittest.main()
