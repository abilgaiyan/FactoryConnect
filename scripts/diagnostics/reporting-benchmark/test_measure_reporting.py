import contextlib
import http.server
import io
import json
import os
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch

import measure_reporting as bench


class BenchmarkTests(unittest.TestCase):
    def test_verification_cli_replays_complete_history(self):
        machine = "6e0229e1-9fa9-439b-8b3e-09af20e028ce"
        item = {"scope": "production-day", "machineId": machine, "processorId": "projection",
                "evaluationPolicyId": "availability-scope-containment/1", "resultId": "A" * 64,
                "publicationFormatVersion": 2, "conflictWitnessId": None,
                "sourceRevision": {"processorId": "aggregation", "machineId": machine,
                                   "streamKey": "stream", "position": 18446744073709551615},
                "historicalVerificationContract": "historical/archive-result/1",
                "historicalVerificationStatus": "Pending", "value": 12345}
        pending = json.dumps({"items": [item], "continuationToken": None}).encode().replace(
            b"12345", b"0.12345678901234567891")
        verified = pending.replace(b"Pending", b"Verified")
        with tempfile.TemporaryDirectory() as folder, patch.object(bench.http.client, "HTTPConnection") as http, \
                patch.dict(os.environ, {"FC_REPORT_BENCH_SESSION": ""}), \
                contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            root = Path(folder)
            request = root / "input.json"
            request.write_bytes(b"{}")
            baseline = root / "base" / "summary.json"
            response = http.return_value.getresponse.return_value.__enter__.return_value
            response.status = 200

            def run(name, bodies, expected, prior=False, aware=True, scenario="machine-day"):
                args = ["--origin", "http://127.0.0.1:5001", "--scenario", scenario,
                        "--request", str(request), "--samples", "2", "--warmups", "1",
                        "--commit", "test", "--database-label", "clone", "--confirm-disposable",
                        "--output", str(root / name)]
                if aware:
                    args.append("--verification-aware")
                if prior:
                    args.extend(["--baseline", str(baseline)])
                before = http.call_count
                response.read.side_effect = bodies
                self.assertEqual(expected, bench.main(args), name)
                if expected == 2:
                    self.assertEqual(before, http.call_count)
                    self.assertFalse((root / name).exists())

            run("base", [pending, pending, verified], 0)
            record = json.loads(baseline.read_text())
            self.assertFalse(record["summary"]["strictStable"])
            self.assertEqual(1, len({s["normalizedSha256"] for s in record["samples"]}))
            self.assertEqual(2, len({s["responseSha256"] for s in record["samples"]}))
            run("strict", [pending, pending, verified], 1, aware=False)
            run("ok", [verified] * 3, 0, prior=True)
            run("rollback", [pending, verified, verified], 1, prior=True)
            run("warmup", [verified, pending, verified], 1)
            run("decimal", [pending, verified, verified.replace(b"7891", b"7892")], 1)
            run("missing", [pending, verified, b'{"items":[],"continuationToken":null}'], 1)
            run("aggregate", [], 2, scenario="factory-oee")
            run("mixed", [], 2, prior=True, aware=False)
            for i, invalid in enumerate([None, [], dict(record, samples=record["samples"][:-1]),
                                         dict(record, baselineEquivalent=False),
                                         dict(record, databaseLabel="other"),
                                         dict(record, samples=[dict(record["samples"][0], warmup=False),
                                                               *record["samples"][1:]])]):
                baseline.write_text(json.dumps(invalid))
                run(f"bad{i}", [], 2, prior=True)
            baseline.write_text(json.dumps(record))
            (baseline.parent / "response-003.json").write_bytes(pending)
            run("tampered", [], 2, prior=True)

    def test_verification_transitions(self):
        item = {"processorId": "projection", "machineId": "machine", "evaluationPolicyId": "policy",
                "resultId": "result", "publicationFormatVersion": 2, "conflictWitnessId": None,
                "sourceRevision": {"processorId": "aggregation", "machineId": "machine", "streamKey": "stream", "position": 18446744073709551615},
                "historicalVerificationContract": "historical/archive-result/1", "historicalVerificationStatus": "Pending"}
        def evidence(**changes):
            return bench.verification_evidence(json.dumps({"items": [{**item, **changes}], "continuationToken": None}).encode())
        pending = evidence()
        verified = evidence(historicalVerificationStatus="Verified")
        self.assertTrue(bench.advances(pending, verified))
        self.assertTrue(bench.advances(verified, verified))
        self.assertFalse(bench.advances(verified, pending))
        for changes in ({"resultId": "other"}, {"historicalVerificationContract": "other"}, {"value": 1}, {"sourceRevision": {**item["sourceRevision"], "position": 1}}):
            self.assertFalse(bench.advances(pending, evidence(**changes)))
        for changes in ({"historicalVerificationStatus": "Invalid"}, {"historicalVerificationStatus": "unknown"}, {"historicalVerificationContract": None}, {"sourceRevision": None}):
            with self.assertRaises(ValueError):
                evidence(**changes)

    def test_loopback_rejects_remote_or_ambiguous_targets(self):
        self.assertEqual(("127.0.0.1", 5001), bench.loopback_origin("http://127.0.0.1:5001"))
        self.assertEqual(("::1", 5001), bench.loopback_origin("http://[::1]:5001/"))
        for origin in ("http://example.com:5001", "https://127.0.0.1:5001",
                       "http://localhost:5001", "http://127.0.0.1:5001/api",
                       "http://user@127.0.0.1:5001", "http://127.0.0.1:5001?q=1",
                       "http://127.0.0.1", "http://127.0.0.1:0"):
            with self.subTest(origin=origin), self.assertRaises(ValueError):
                bench.loopback_origin(origin)

    def test_exact_semantic_fingerprint(self):
        first = b'{"v":123456789012345678901234567890.10,"items":[null,true,0]}'
        same = b'{"items":[null,true,0.00],"v":123456789012345678901234567890.1}'
        self.assertEqual(bench.semantic_digest(first), bench.semantic_digest(same))
        for other in (
            b'{"v":123456789012345678901234567890.11,"items":[null,true,0]}',
            b'{"v":123456789012345678901234567890.1,"items":[null,1,0]}',
            b'{"v":123456789012345678901234567890.1,"items":[true,null,0]}',
            b'{"v":123456789012345678901234567890.1,"items":[0,true,0]}',
        ):
            self.assertNotEqual(bench.semantic_digest(first), bench.semantic_digest(other))
        for invalid in (b'{"a":1,"a":2}', b'[NaN]', b'42'):
            with self.assertRaises(ValueError):
                bench.semantic_digest(invalid)

    def test_percentile_warmup_and_failure_rules(self):
        warmup = {"warmup": True, "elapsedMs": 10000, "semanticSha256": "x"}
        samples = [warmup] + [
            {"warmup": False, "elapsedMs": i, "semanticSha256": "x"} for i in range(1, 21)
        ]
        summary = bench.summarize(samples, 20)
        self.assertEqual(19, summary["p95Ms"])
        self.assertTrue(summary["latencyPassed"])
        self.assertFalse(bench.summarize(samples, 19)["latencyPassed"])
        self.assertIsNone(bench.summarize(samples[:-1], 20)["latencyPassed"])
        self.assertIsNone(bench.summarize(samples, None)["latencyPassed"])
        samples[-1]["semanticSha256"] = "different"
        self.assertFalse(bench.summarize(samples, 20)["stable"])
        samples[-1] = {"warmup": False, "error": "non-200", "elapsedMs": 1}
        self.assertFalse(bench.summarize(samples, 20)["allSucceeded"])

    def test_latency_summary_excludes_warmups_and_failures(self):
        samples = [{"warmup": True, "elapsedMs": 999, "semanticSha256": "x"},
                   {"warmup": False, "elapsedMs": 10, "semanticSha256": "x"},
                   {"warmup": False, "elapsedMs": 30, "semanticSha256": "x"},
                   {"warmup": False, "elapsedMs": 100, "error": "non-200"}]
        result = bench.summarize(samples, 50)
        self.assertEqual((10, 20, 30), (result["minMs"], result["medianMs"], result["maxMs"]))
        self.assertIsNone(result["p95Ms"])
        self.assertIsNone(result["latencyPassed"])
        empty = bench.summarize([], 50)
        for key in ("minMs", "medianMs", "maxMs", "p95Ms"):
            self.assertIsNone(empty[key])

    def test_baseline_requires_exact_payload_and_stable_responses(self):
        baseline = {"scenario": "factory-oee", "requestSha256": "req",
                    "summary": {"stable": True, "allSucceeded": True, "semanticSha256": "A"}}
        self.assertTrue(bench.compare_baseline(baseline, baseline))
        self.assertFalse(bench.compare_baseline({**baseline, "summary": {"stable": True, "semanticSha256": "B"}}, baseline))
        with self.assertRaises(ValueError):
            bench.compare_baseline({**baseline, "requestSha256": "other"}, baseline)
        with self.assertRaises(ValueError):
            bench.compare_baseline(baseline, {**baseline, "summary": {"stable": False}})

    def test_cli_stable_run_and_baseline_preflight(self):
        def fake_measure(host, port, endpoint, request, cookie, timeout, destination, index, warmup):
            return {"index": index, "warmup": warmup, "traceId": str(index),
                    "status": 200, "elapsedMs": 10, "semanticSha256": "equal"}

        with tempfile.TemporaryDirectory() as folder:
            parent = Path(folder)
            request = parent / "input.json"
            request.write_bytes(b'{"sources":[]}')
            args = [
                "--origin", "http://127.0.0.1:5001", "--scenario", "factory-oee",
                "--request", str(request), "--samples", "20", "--warmups", "1",
                "--commit", "test", "--database-label", "disposable-test", "--confirm-disposable",
            ]
            with patch.dict(os.environ, {"FC_REPORT_BENCH_SESSION": ""}), \
                    patch.object(bench, "measure", side_effect=fake_measure) as measure, \
                    contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                baseline = parent / "baseline"
                self.assertEqual(0, bench.main(args + ["--output", str(baseline)]))
                self.assertEqual(21, measure.call_count)
                record = json.loads((baseline / "summary.json").read_text())
                self.assertTrue(record["summary"]["latencyPassed"])
                candidate = parent / "candidate"
                baseline_args = ["--baseline", str(baseline / "summary.json")]
                self.assertEqual(0, bench.main(args + baseline_args + ["--output", str(candidate)]))
                self.assertTrue(json.loads((candidate / "summary.json").read_text())["baselineEquivalent"])
                request.write_bytes(b'{ "sources": [] }')
                before = measure.call_count
                refused = parent / "refused"
                self.assertEqual(2, bench.main(args + baseline_args + ["--output", str(refused)]))
                self.assertEqual(before, measure.call_count)
                self.assertFalse(refused.exists())

    def test_reporting_scenario_routes_preserve_captured_request_bytes(self):
        # Independent route/target expectations, not derived from TARGETS.
        cases = {
            "factory-oee": ("factories/query", 5000),
            "historical-production": ("historical-production/query", 5000),
            "factory-downtime": ("historical-factories-downtime/query", None),
            "machine-shift": ("shifts/query", 1000),
            "machine-day": ("production-days/query", 1000),
            "machine-downtime": ("historical-machines-downtime/query", 1000),
            "production-day-shifts": ("production-day-shifts/query", 2000),
            "historical-machines": ("historical-machines/query", 5000),
            "completion-qualified-machines": ("completion-qualified-machines/query", 5000),
            "production-line-oee": ("production-lines/query", 5000),
        }
        self.assertEqual(cases, bench.TARGETS)
        calls = []
        response = b'{"items":[],"continuationToken":null}'

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                calls.append((self.path, self.rfile.read(int(self.headers["Content-Length"]))))
                self.send_response(200)
                self.end_headers()
                self.wfile.write(response)

        with http.server.HTTPServer(("127.0.0.1", 0), Handler) as server, tempfile.TemporaryDirectory() as folder:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                parent = Path(folder)
                request = parent / "input.json"
                # Synthetic transport fixture, not a valid commissioned API request.
                raw = b'{ "sources": [], "pageSize": 17, "continuationToken": "opaque" }'
                request.write_bytes(raw)
                common = [
                    "--origin", f"http://127.0.0.1:{server.server_port}",
                    "--request", str(request), "--samples", "1", "--warmups", "0",
                    "--commit", "test", "--database-label", "disposable-test", "--confirm-disposable",
                ]
                with patch.dict(os.environ, {"FC_REPORT_BENCH_SESSION": ""}), \
                        contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    for scenario, (route, target) in cases.items():
                        with self.subTest(scenario=scenario):
                            output = parent / scenario
                            before = len(calls)
                            self.assertEqual(0, bench.main(common + [
                                "--scenario", scenario, "--output", str(output)]))
                            self.assertEqual([(bench.PREFIX + route, raw)], calls[before:])
                            record = json.loads((output / "summary.json").read_text())
                            self.assertEqual(scenario, record["scenario"])
                            self.assertEqual(bench.digest(raw), record["requestSha256"])
                            self.assertEqual(raw, (output / "request.json").read_bytes())
                            self.assertEqual(bench.digest(response), record["samples"][0]["responseSha256"])
                            self.assertEqual(bench.semantic_digest(response), record["summary"]["semanticSha256"])
                            self.assertEqual(target, record["summary"]["targetMs"])
                            self.assertIsNone(record["summary"]["latencyPassed"])
                    before = len(calls)
                    refused = parent / "refused"
                    with self.assertRaises(SystemExit) as failure:
                        bench.main(common + ["--scenario", "arbitrary/query", "--output", str(refused)])
                    self.assertEqual(2, failure.exception.code)
                    self.assertEqual(before, len(calls))
                    self.assertFalse(refused.exists())
            finally:
                server.shutdown()
                thread.join()

    def test_loopback_http_capture_and_no_redirect_or_secret_persistence(self):
        calls = []
        responses = [(200, b'[{"oee":null}]'), (302, b"cookie-sample")]
        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                calls.append((self.path, self.headers.get("Cookie"), self.headers.get("traceparent"),
                              self.rfile.read(int(self.headers["Content-Length"]))))
                status, body = responses.pop(0)
                self.send_response(status)
                if status == 302:
                    self.send_header("Location", "http://127.0.0.1:1/other")
                self.end_headers()
                self.wfile.write(body)

        with http.server.HTTPServer(("127.0.0.1", 0), Handler) as server, tempfile.TemporaryDirectory() as folder:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                parent = Path(folder)
                request = parent / "input.json"
                request.write_bytes(b'{"sources":[]}')
                output = parent / "result"
                with patch.dict(os.environ, {"FC_REPORT_BENCH_SESSION": "cookie-sample"}), contextlib.redirect_stdout(io.StringIO()):
                    result = bench.main([
                        "--origin", f"http://127.0.0.1:{server.server_port}", "--scenario", "factory-oee",
                        "--request", str(request), "--output", str(output), "--samples", "3", "--warmups", "0",
                        "--commit", "test", "--database-label", "disposable-test", "--confirm-disposable",
                    ])
                self.assertEqual(1, result)
                self.assertEqual(2, len(calls))
                self.assertEqual(bench.PREFIX + "factories/query", calls[0][0])
                self.assertEqual("fc1.session=cookie-sample", calls[0][1])
                self.assertEqual(request.read_bytes(), calls[0][3])
                evidence = (output / "summary.json").read_text()
                summary = json.loads(evidence)
                self.assertIn(summary["samples"][0]["traceId"], calls[0][2])
                self.assertFalse(summary["summary"]["allSucceeded"])
                self.assertEqual(len(b'[ {"oee":null}]'.replace(b" ", b"")), summary["samples"][0]["responseBytes"])
                self.assertEqual(302, summary["samples"][1]["status"])
                self.assertEqual(b'[{"oee":null}]', (output / "response-001.json").read_bytes())
                self.assertFalse((output / "response-002.json").exists())
                self.assertNotIn("cookie-sample", evidence)
            finally:
                server.shutdown()
                thread.join()


if __name__ == "__main__":
    unittest.main()
