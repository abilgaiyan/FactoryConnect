"""Repeatable, loopback-only FactoryConnect V1 reporting HTTP qualification."""
import argparse
import datetime
import decimal
import hashlib
import http.client
import json
import math
import os
from pathlib import Path
import secrets
import statistics
import sys
import time
from urllib.parse import urlsplit

PREFIX = "/api/reporting/v1/operational-metrics/"
TARGETS = {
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
MAX_RESPONSE = 32 * 1024 * 1024


def loopback_origin(value):
    parsed = urlsplit(value)
    if (parsed.scheme != "http" or parsed.hostname not in ("127.0.0.1", "::1")
            or parsed.port is None or not parsed.port
            or parsed.username is not None or parsed.password is not None
            or parsed.path not in ("", "/") or parsed.query or parsed.fragment):
        raise ValueError("Use an explicit HTTP loopback origin with port (127.0.0.1 or [::1]).")
    return parsed.hostname, parsed.port


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON key")
        result[key] = value
    return result


def reject_constant(_):
    raise ValueError("Non-finite JSON number")


def parse_json(raw):
    return json.loads(raw, parse_int=decimal.Decimal, parse_float=decimal.Decimal,
                      parse_constant=reject_constant, object_pairs_hook=unique_object)


def typed(value):
    """Canonical typed tree: no floating-point rounding or boolean/number conflation."""
    if isinstance(value, decimal.Decimal):
        sign, digits, exponent = value.as_tuple()
        digits = list(digits)
        if not any(digits):
            return ["number", 0, [0], 0]
        while digits[-1] == 0:
            digits.pop()
            exponent += 1
        return ["number", sign, digits, exponent]
    if isinstance(value, dict):
        return ["object", [[key, typed(value[key])] for key in sorted(value)]]
    if isinstance(value, list):
        return ["array", [typed(item) for item in value]]
    return ["scalar", value]


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def semantic_digest(raw):
    value = parse_json(raw)
    if not isinstance(value, (dict, list)):
        raise ValueError("Expected JSON report object or array")
    return digest(json.dumps(typed(value), ensure_ascii=True, separators=(",", ":")).encode())


def verification_evidence(raw):
    """Only top-level metric page items may advance; every other field stays exact."""
    page = parse_json(raw)
    if not isinstance(page, dict) or not isinstance(page.get("items"), list) or "continuationToken" not in page:
        raise ValueError("Expected operational metric page")
    states = []
    for item in page["items"]:
        if not isinstance(item, dict):
            raise ValueError("Invalid metric item")
        status = item.get("historicalVerificationStatus")
        contract = item.get("historicalVerificationContract")
        if status is None and contract is None:
            states.append(None)
            continue
        if status not in ("Pending", "Verified"):
            raise ValueError("Invalid verification status")
        revision = item.get("sourceRevision")
        def nonblank(value):
            return isinstance(value, str) and bool(value.strip())
        if (not all(nonblank(item.get(key)) for key in
                    ("processorId", "machineId", "evaluationPolicyId", "resultId", "historicalVerificationContract"))
                or not isinstance(item.get("publicationFormatVersion"), decimal.Decimal)
                or item["publicationFormatVersion"] != 2
                or not isinstance(revision, dict)
                or not all(nonblank(revision.get(key)) for key in ("processorId", "machineId", "streamKey"))
                or revision["machineId"] != item["machineId"]
                or not isinstance(revision.get("position"), decimal.Decimal)
                or not 0 <= revision["position"] <= 18446744073709551615
                or revision["position"] != revision["position"].to_integral_value()
                or "conflictWitnessId" not in item):
            raise ValueError("Incomplete verification identity")
        states.append(status)
        item["historicalVerificationStatus"] = "Pending"
    return {"sha256": digest(json.dumps(typed(page), ensure_ascii=True, separators=(",", ":")).encode()),
            "states": states}


def advances(previous, current):
    return (previous["sha256"] == current["sha256"]
            and len(previous["states"]) == len(current["states"])
            and all(a == b or (a == "Pending" and b == "Verified")
                    for a, b in zip(previous["states"], current["states"])))


def read_verification_run(record, directory):
    """Recompute evidence from original files, never trust normalized summary alone."""
    count, warmups = record["requestedSamples"], record["requestedWarmups"]
    if (type(count) is not int or not 1 <= count <= 100
            or type(warmups) is not int or not 0 <= warmups <= 10
            or not isinstance(record["samples"], list)
            or len(record["samples"]) != count + warmups):
        raise ValueError("Incomplete sample sequence")
    evidence = []
    for index, sample in enumerate(record["samples"], 1):
        name = f"response-{index:03d}.json"
        if (not isinstance(sample, dict) or sample.get("index") != index
                or sample.get("warmup") is not (index <= warmups)
                or sample.get("responseFile") != name or sample.get("error") or sample.get("status") != 200):
            raise ValueError("Incomplete verification evidence")
        with (directory / name).open("rb") as response:
            raw = response.read(MAX_RESPONSE + 1)
        if len(raw) > MAX_RESPONSE or digest(raw) != sample.get("responseSha256") or semantic_digest(raw) != sample.get("semanticSha256"):
            raise ValueError("Response fingerprint mismatch")
        current = verification_evidence(raw)
        if "verificationEvidence" in record["summary"] and sample.get("normalizedSha256") != current["sha256"]:
            raise ValueError("Normalized fingerprint mismatch")
        sample["normalizedSha256"] = current["sha256"]
        evidence.append(current)
    if not evidence or not all(advances(a, b) for a, b in zip(evidence, evidence[1:])):
        raise ValueError("Verification regression or changed response")
    return evidence[0], evidence[-1]


def percentile95(values):
    if not values:
        return None
    return sorted(values)[math.ceil(len(values) * 0.95) - 1]


def measure(host, port, endpoint, request, cookie, timeout, destination, index, warmup):
    trace_id = secrets.token_hex(16)
    headers = {"Content-Type": "application/json", "Accept": "application/json",
               "traceparent": f"00-{trace_id}-{secrets.token_hex(8)}-01"}
    if cookie:
        headers["Cookie"] = "fc1.session=" + cookie
    connection = http.client.HTTPConnection(host, port, timeout=timeout)
    sample = {"index": index, "warmup": warmup, "traceId": trace_id,
              "startedUtc": datetime.datetime.now(datetime.timezone.utc).isoformat()}
    start = time.monotonic()
    try:
        connection.request("POST", PREFIX + endpoint, body=request, headers=headers)
        with connection.getresponse() as response:
            sample["status"] = response.status
            raw = response.read(MAX_RESPONSE + 1)
            sample["elapsedMs"] = round((time.monotonic() - start) * 1000, 3)
            if len(raw) > MAX_RESPONSE:
                sample["error"] = "response-too-large"
            elif response.status != 200:
                # Never follow redirects or persist authorization/error payloads.
                sample["error"] = "non-200"
            else:
                sample["responseBytes"] = len(raw)
                sample["responseSha256"] = digest(raw)
                sample["semanticSha256"] = semantic_digest(raw)
                filename = f"response-{index:03d}.json"
                (destination / filename).write_bytes(raw)
                sample["responseFile"] = filename
    except (OSError, http.client.HTTPException, ValueError, RecursionError) as error:
        sample["error"] = type(error).__name__
    finally:
        connection.close()
        sample.setdefault("elapsedMs", round((time.monotonic() - start) * 1000, 3))
    return sample


def summarize(samples, target_ms):
    measured = [s for s in samples if not s["warmup"]]
    successful = [s for s in measured if s.get("semanticSha256") and not s.get("error")]
    all_ok = bool(measured) and all(s.get("semanticSha256") and not s.get("error") for s in samples)
    hashes = {s["semanticSha256"] for s in samples if s.get("semanticSha256") and not s.get("error")}
    stable = all_ok and len(hashes) == 1
    elapsed = [s["elapsedMs"] for s in successful]
    p95 = percentile95(elapsed) if len(elapsed) >= 20 else None
    return {"measuredCount": len(measured), "successfulCount": len(successful),
            "allSucceeded": all_ok, "stable": stable,
            "semanticSha256": next(iter(hashes)) if stable else None,
            "minMs": min(elapsed) if elapsed else None,
            "medianMs": statistics.median(elapsed) if elapsed else None,
            "maxMs": max(elapsed) if elapsed else None,
            "p95Ms": p95, "targetMs": target_ms,
            "latencyPassed": (p95 < target_ms) if stable and len(measured) >= 20 and target_ms is not None else None}


def compare_baseline(candidate, baseline):
    for key in ("scenario", "requestSha256"):
        if candidate[key] != baseline.get(key):
            raise ValueError("Baseline scenario or exact request bytes differ")
    previous = baseline.get("summary", {})
    if not previous.get("allSucceeded") or not previous.get("stable"):
        raise ValueError("Baseline must contain stable successful responses")
    return candidate["summary"]["stable"] and candidate["summary"]["semanticSha256"] == previous.get("semanticSha256")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--origin", required=True)
    parser.add_argument("--scenario", choices=TARGETS, required=True)
    parser.add_argument("--request", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True, help="New private directory outside the repo")
    parser.add_argument("--commit", required=True, help="Operator-verified running release identity")
    parser.add_argument("--database-label", required=True, help="Operator-verified disposable clone identity")
    parser.add_argument("--confirm-disposable", action="store_true", required=True)
    parser.add_argument("--samples", type=int, default=20)
    parser.add_argument("--warmups", type=int, default=1)
    parser.add_argument("--timeout", type=int, default=180, help="Socket timeout in seconds")
    parser.add_argument("--baseline", type=Path, help="Prior summary.json for fixed-state equivalence")
    parser.add_argument("--verification-aware", action="store_true", help="Allow bound Pending to Verified transitions on metric pages")
    args = parser.parse_args(argv)
    try:
        host, port = loopback_origin(args.origin)
        if not 1 <= args.samples <= 100 or not 0 <= args.warmups <= 10 or not 1 <= args.timeout <= 600:
            raise ValueError("Samples 1–100, warmups 0–10, timeout 1–600")
        request = args.request.read_bytes()
        if len(request) > 1024 * 1024 or not isinstance(parse_json(request), dict):
            raise ValueError("Request must be a JSON object, at most 1 MiB")
        cookie = os.environ.get("FC_REPORT_BENCH_SESSION", "")
        if cookie and (not cookie.isascii() or any(ord(c) < 33 or ord(c) > 126 or c in ";," for c in cookie)):
            raise ValueError("Invalid session cookie value")
        endpoint, target = TARGETS[args.scenario]
        if args.verification_aware and args.scenario not in ("machine-day", "machine-shift"):
            raise ValueError("Verification-aware comparison is unsupported for this scenario")
        record = {"scenario": args.scenario, "requestSha256": digest(request), "origin": args.origin,
                  "commit": args.commit, "databaseLabel": args.database_label, "socketTimeoutSeconds": args.timeout}
        baseline = None
        if args.baseline:
            baseline = json.loads(args.baseline.read_text(encoding="utf-8"),
                                  object_pairs_hook=unique_object, parse_constant=reject_constant)
            if (not isinstance(baseline, dict) or not isinstance(baseline.get("summary"), dict)
                    or baseline.get("baselineEquivalent", True) is not True
                    or baseline["summary"].get("stable") is not True
                    or baseline["summary"].get("allSucceeded") is not True):
                raise ValueError("Invalid or unsuccessful baseline")
        if args.verification_aware:
            record.update(comparisonMode="verification-aware", requestedSamples=args.samples,
                          requestedWarmups=args.warmups)
        prior = None
        if baseline is not None:
            if baseline.get("comparisonMode", "strict") != record.get("comparisonMode", "strict"):
                raise ValueError("Baseline comparison mode differs")
            if args.verification_aware:
                if (baseline.get("databaseLabel") != args.database_label
                        or (args.baseline.parent / "request.json").read_bytes() != request
                        or "verificationEvidence" not in baseline["summary"]):
                    raise ValueError("Baseline evidence or database differs")
                _, prior = read_verification_run(baseline, args.baseline.parent)
                if prior != baseline["summary"]["verificationEvidence"]:
                    raise ValueError("Baseline final verification evidence differs")
            # Fail before making HTTP requests when inputs or baseline are invalid.
            compare_baseline({**record, "summary": {"stable": False}}, baseline)
        args.output.mkdir(mode=0o700, parents=False, exist_ok=False)
        (args.output / "request.json").write_bytes(request)
        samples = []
        for i in range(args.warmups + args.samples):
            sample = measure(host, port, endpoint, request, cookie, args.timeout,
                             args.output, i + 1, i < args.warmups)
            samples.append(sample)
            print(f"Sample {i + 1}: {sample.get('status', 'error')} {sample['elapsedMs']} ms trace={sample['traceId']}", flush=True)
            # Stop after any failed request: never hammer a failing API.
            if sample.get("error"):
                break
        record["samples"] = samples
        record["summary"] = summarize(samples, target)
        if args.verification_aware:
            summary = record["summary"]
            summary["strictStable"] = summary["stable"]
            try:
                first, last = read_verification_run(record, args.output)
                summary["stable"] = summary["allSucceeded"] and len(samples) == args.samples + args.warmups
                summary["verificationEvidence"] = last
                if summary["stable"] and summary["p95Ms"] is not None and target is not None:
                    summary["latencyPassed"] = summary["p95Ms"] < target
                if prior is not None:
                    record["baselineEquivalent"] = summary["stable"] and advances(prior, first)
            except (ValueError, OSError, KeyError, TypeError, RecursionError):
                summary["stable"] = False
                summary["latencyPassed"] = None
                if prior is not None:
                    record["baselineEquivalent"] = False
        elif baseline is not None:
            record["baselineEquivalent"] = compare_baseline(record, baseline)
        (args.output / "summary.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(record["summary"], indent=2))
        return 0 if (record["summary"]["stable"] and len(samples) == args.samples + args.warmups
                     and record["summary"]["latencyPassed"] is not False
                     and record.get("baselineEquivalent", True)) else 1
    except (OSError, ValueError, KeyError, TypeError, RecursionError) as error:
        print(f"Benchmark refused or incomplete: {type(error).__name__}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
