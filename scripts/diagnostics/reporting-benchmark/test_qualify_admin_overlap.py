import copy
import http.server
import json
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch
import uuid

import measure_reporting as bench
import qualify_admin_overlap as q


def request_id():
    return str(uuid.uuid4())


def evidence(key):
    contract = q.CONTRACT.encode("utf-16le").hex().upper()
    return dict(requestId=key, mode=2, targets=1, contractHex=contract,
                requestedUtc="2026-12-28T12:00:00Z",
                targetRows=[dict(ordinal=0, batch=0, resultId=q.RESULT)],
                events=[dict(number=1, state=1, utc="2026-12-28T12:00:01Z"),
                        dict(number=2, state=4, utc="2026-12-28T12:00:03Z")],
                linked=[dict(attemptId=request_id(), claim=1, resultId=q.RESULT, contractHex=contract,
                             outcome=1, startedUtc="2026-12-28T12:00:01.1Z",
                             completedUtc="2026-12-28T12:00:02Z")])


def sample(index=1, warmup=False, start="2026-12-28T12:00:01.5Z"):
    return dict(index=index, warmup=warmup, startedUtc=start, elapsedMs=80, status=200,
                semanticSha256=q.RESPONSE_HASH)


class QualificationTests(unittest.TestCase):
    def test_cookie_normalizes_only_one_prefix(self):
        self.assertEqual(q.cookie_value(" fc1.session=abc.xyz "), "abc.xyz")
        for value in ("", "fc1.session=fc1.session=abc", "a b", "ab;cd", 'ab"cd', "ab,cd", "a\né"):
            with self.subTest(value=value), self.assertRaises(q.QualificationError):
                q.cookie_value(value)

    def test_real_overlap_not_queue_warmup_or_boundary(self):
        attempt = evidence(request_id())["linked"][0]
        self.assertEqual(q.overlap(attempt, [
            sample(1, True), sample(2), sample(3, start="2026-12-28T12:00:00.5Z"),
            sample(4, start="2026-12-28T12:00:02Z"),
            sample(5, start="2026-12-28T12:00:01.998Z")]), [2])

    def test_reconcile_requires_all_exact_durable_links(self):
        key = request_id()
        before = dict(owners="same", active=0, requests=11, links=8, attempts=7040)
        after = dict(owners="same", active=0, requests=12, links=9, attempts=7041, rows=[evidence(key)])
        self.assertEqual(q.reconcile(before, after, [key], [sample()])["overlappingAttempts"], 1)
        for mutate in (
            lambda a: a.update(attempts=7042),
            lambda a: a.update(owners="different"),
            lambda a: a["rows"][0].update(linked=[]),
            lambda a: a["rows"][0]["linked"][0].update(outcome=2),
            lambda a: a["rows"][0]["linked"][0].update(resultId="F"*64),
            lambda a: a["rows"][0]["linked"][0].update(contractHex="FF"),
            lambda a: a["rows"][0]["events"][1].update(state=3),
            lambda a: a["rows"][0]["events"][1].update(utc="2026-12-28T12:00:01Z"),
            lambda a: a["rows"][0].update(requestId=request_id()),
        ):
            changed = copy.deepcopy(after)
            mutate(changed)
            with self.assertRaises(q.QualificationError):
                q.reconcile(before, changed, [key], [sample()])

    def test_baseline_recomputes_original_bodies(self):
        raw = b'{"items":[{"value":0.1234567890123456789}]}'
        body = b'{}'
        with tempfile.TemporaryDirectory() as tmp, patch.object(q, "REQUEST_HASH", bench.digest(body)), \
                patch.object(q, "RESPONSE_HASH", bench.semantic_digest(raw)):
            d = Path(tmp)
            (d/"request.json").write_bytes(body)
            samples = []
            for i in range(1, 5):
                fn = f"response-{i:03d}.json"
                (d/fn).write_bytes(raw)
                samples.append(dict(index=i, warmup=i==1, status=200, responseFile=fn,
                                    responseSha256=bench.digest(raw), semanticSha256=q.RESPONSE_HASH))
            (d/"summary.json").write_text(json.dumps(dict(requestSha256=q.REQUEST_HASH, scenario=q.SCENARIO,
                origin=q.ORIGIN, databaseLabel=q.DB, commit=q.HEAD, baselineEquivalent=True, samples=samples,
                summary=dict(measuredCount=3, stable=True, allSucceeded=True, semanticSha256=q.RESPONSE_HASH))))
            self.assertEqual(q.baseline(d), body)
            (d/"response-004.json").write_bytes(raw.replace(b"789", b"788"))
            with self.assertRaises(q.QualificationError):
                q.baseline(d)

    def test_loopback_admin_exact_contract_and_no_redirect(self):
        key = request_id()
        seen = []
        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def reply(self, status, value):
                self.send_response(status)
                self.send_header("Location", "http://127.0.0.1:1/never")
                self.end_headers()
                self.wfile.write(json.dumps(value).encode())

            def do_POST(self):
                seen.append((self.path, self.headers["Cookie"], self.headers["X-FC-Request"],
                             json.loads(self.rfile.read(int(self.headers["Content-Length"])))))
                self.reply(202, dict(requestId=key, created=True))

            def do_GET(self):
                seen.append(self.path)
                self.reply(200 if len(seen)==2 else 302, dict(requestId=key, executionState="Completed",
                            eventNumber=2, attemptRecorded=True, attemptOutcome="Verified"))

        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                with patch.object(q, "ORIGIN", f"http://127.0.0.1:{server.server_port}"):
                    q.admin("private-test-token", key, True)
                    self.assertEqual(q.admin("private-test-token", key)["attemptOutcome"], "Verified")
                    with self.assertRaisesRegex(q.QualificationError, "302"):
                        q.admin("private-test-token", key)
                self.assertEqual(seen[0], (q.ROUTE, "fc1.session=private-test-token", "request-verification",
                    dict(requestId=key, machineId=q.MACHINE, resultId=q.RESULT,
                         historicalVerificationContract=q.CONTRACT, mode="Reverify")))
                self.assertEqual(seen[1:], [q.ROUTE+"/"+key]*2)
            finally:
                server.shutdown()
                thread.join()

    def test_report_failure_stops_new_submissions_and_journals_id(self):
        before = dict(owners="same", availableMB=2000, active=0, requests=0, links=0, attempts=0)
        record = dict(samples=[], requestIds=[], acceptedIds=[], completed=[])
        with tempfile.TemporaryDirectory() as tmp, patch.object(q, "snapshot", return_value=before), \
                patch.object(q, "admin") as admin, patch.object(bench, "measure",
                    side_effect=[sample(1, True), dict(sample(2), status=401, error="non-200")]):
            root = Path(tmp)
            with self.assertRaisesRegex(q.QualificationError, "strict response mismatch"):
                q.run(root, b"{}", "private-test-token", before, record)
            self.assertEqual(admin.call_count, 1)
            saved = (root/"summary.json").read_text()
            self.assertNotIn("private-test-token", saved)
            self.assertEqual(len(json.loads(saved)["requestIds"]), 1)

    def test_full_bounded_orchestration_and_no_overlap_refusal(self):
        before = dict(owners="same", availableMB=2000, active=0, requests=0, links=0, attempts=0)
        def snap(ids):
            return dict(before, requests=len(ids), links=len(ids), attempts=len(ids),
                        rows=[evidence(key) for key in ids])
        def admin(token, key, submit=False):
            if not submit:
                return dict(requestId=key, executionState="Completed", eventNumber=2,
                            attemptRecorded=True, attemptOutcome="Verified")
        for actual_overlap in (True, False):
            record = dict(samples=[], requestIds=[], acceptedIds=[], completed=[])
            start = "2026-12-28T12:00:01.5Z" if actual_overlap else "2026-12-28T12:00:04Z"
            with tempfile.TemporaryDirectory() as tmp, patch.object(q, "snapshot", side_effect=snap), \
                    patch.object(q, "admin", side_effect=admin), patch.object(q.time, "sleep"), \
                    patch.object(bench, "measure", side_effect=lambda *args: sample(args[-2], args[-1], start)):
                if actual_overlap:
                    q.run(Path(tmp), b"{}", "token", before, record)
                    self.assertTrue(record["summary"]["latencyPassed"])
                    self.assertEqual(record["summary"]["measuredCount"], 100)
                else:
                    with self.assertRaisesRegex(q.QualificationError, "overlap"):
                        q.run(Path(tmp), b"{}", "token", before, record)
                self.assertEqual(len(record["completed"]), 10)


if __name__ == "__main__":
    unittest.main()
