"""FC-PERF-03G.7C: bounded, fixed-state administrator/report overlap on the Gajra work clone."""
import argparse
from datetime import datetime, timedelta, timezone
import http.client
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid

import measure_reporting as bench

HEAD = "7bec94c5de579d4ba11ed66a47321d51f04b2743"
DB = "FactoryConnect_V1_Gajra_Work"
ORIGIN = "http://127.0.0.1:5090"
SCENARIO = "production-day-shifts"
REQUEST_HASH = "f2fb407112785dbb2ad7b75cfcdde69f74f65b1edd48717cab9c7dba09ba1577"
RESPONSE_HASH = "a97817354a4d9c952101a6519e9e8469f6de73db2bc5fb64dbd1b7571aa6dcf8"
MACHINE = "677b030b-1ede-4a67-82ae-6a494791357f"
RESULT = "9AD27607E1042926607AF604BEA808E18AAE723AA5BAAADAF9DD93E9A7155813"
CONTRACT = "historical/archive-result/1"
ROUTE = "/api/admin/v1/verification/requests"
BATCHES, PER_BATCH = 10, 10
PACE_SECONDS = 0.6
TIMEOUT = 30
MIN_RAM_MB = 1000
MIN_OVERLAPPING_ATTEMPTS = 3


class QualificationError(ValueError):
    """Controlled, credential-free refusal."""


def require(condition, message):
    if not condition:
        raise QualificationError(message)


def load_json(raw):
    return json.loads(raw, object_pairs_hook=bench.unique_object, parse_constant=bench.reject_constant)


def baseline(directory):
    request = (directory / "request.json").read_bytes()
    record = load_json((directory / "summary.json").read_bytes())
    require(bench.digest(request) == REQUEST_HASH and record.get("requestSha256") == REQUEST_HASH
            and record.get("scenario") == SCENARIO and record.get("origin") == ORIGIN
            and record.get("databaseLabel") == DB and record.get("commit") == HEAD
            and record.get("comparisonMode", "strict") == "strict"
            and record.get("baselineEquivalent") is True, "Wrong accepted baseline")
    samples = record["samples"]
    require(len(samples) == 4 and record["summary"]["measuredCount"] == 3, "Incomplete baseline")
    for i, sample in enumerate(samples, 1):
        filename = f"response-{i:03d}.json"
        require(sample["index"] == i and sample["warmup"] is (i == 1)
                and sample["status"] == 200 and not sample.get("error")
                and sample["responseFile"] == filename, "Invalid baseline sample")
        raw = (directory / filename).read_bytes()
        require(bench.digest(raw) == sample["responseSha256"]
                and bench.semantic_digest(raw) == sample["semanticSha256"] == RESPONSE_HASH,
                "Baseline response mismatch")
    require(record["summary"]["stable"] is True and record["summary"]["allSucceeded"] is True
            and record["summary"]["semanticSha256"] == RESPONSE_HASH, "Unstable baseline")
    return request


def ps(code):
    # Neither the token nor unrelated environment credentials are needed by SQL probes.
    env = os.environ.copy()
    env.pop("FC_REPORT_BENCH_SESSION", None)
    try:
        return subprocess.check_output(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
             "$ErrorActionPreference='Stop'; " + code],
            env=env, stderr=subprocess.DEVNULL, timeout=30).decode("ascii").strip()
    except (OSError, subprocess.SubprocessError, UnicodeError):
        raise QualificationError("Local PowerShell preflight or SQL snapshot failed") from None


SQL = r"""
SELECT CONVERT(varchar(27),SYSUTCDATETIME(),126)+'Z' AS capturedUtc,
 (SELECT COUNT_BIG(*) FROM dbo.HistoricalVerificationRequest) AS requests,
 (SELECT COUNT_BIG(*) FROM dbo.HistoricalVerificationRequestAttempt) AS links,
 (SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt) AS attempts,
 (SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt
   WHERE ResultId=0xRESULT_HEX AND Outcome=1
   AND VerificationContractKey=CONVERT(varbinary(512),N'historical/archive-result/1')
   AND DATALENGTH(VerificationContractKey)=DATALENGTH(N'historical/archive-result/1')) AS priorVerified,
 (SELECT COUNT_BIG(*) FROM dbo.HistoricalVerificationRequest h
   OUTER APPLY (SELECT TOP (1) ExecutionState FROM dbo.HistoricalVerificationLifecycle e
                WHERE e.RequestId=h.RequestId ORDER BY EventNumber DESC) p
   WHERE p.ExecutionState IS NULL OR p.ExecutionState IN (1,2)) AS active,
 JSON_QUERY((SELECT LOWER(CONVERT(varchar(36),h.RequestId)) AS requestId,
   h.RequestMode AS [mode],h.TargetCount AS targets,
   CONVERT(varchar(27),CAST(h.RequestedAtUtc AS datetime2(7)),126)+'Z' AS requestedUtc,
   CONVERT(varchar(1024),h.VerificationContractKey,2) AS contractHex,
   JSON_QUERY((SELECT t.TargetOrdinal AS [ordinal],t.BatchOrdinal AS [batch],
      CONVERT(varchar(64),t.ResultId,2) AS resultId FROM dbo.HistoricalVerificationTarget t
      WHERE t.RequestId=h.RequestId FOR JSON PATH)) AS targetRows,
   JSON_QUERY((SELECT e.EventNumber AS [number],e.ExecutionState AS [state],
      CONVERT(varchar(27),CAST(e.RecordedAtUtc AS datetime2(7)),126)+'Z' AS utc
      FROM dbo.HistoricalVerificationLifecycle e WHERE e.RequestId=h.RequestId
      ORDER BY e.EventNumber FOR JSON PATH)) AS events,
   JSON_QUERY((SELECT LOWER(CONVERT(varchar(36),a.AttemptId)) AS attemptId,
      l.ClaimNumber AS claim,CONVERT(varchar(64),a.ResultId,2) AS resultId,
      CONVERT(varchar(1024),a.VerificationContractKey,2) AS contractHex,a.Outcome AS outcome,
      CONVERT(varchar(27),CAST(a.StartedAtUtc AS datetime2(7)),126)+'Z' AS startedUtc,
      CONVERT(varchar(27),CAST(a.CompletedAtUtc AS datetime2(7)),126)+'Z' AS completedUtc
      FROM dbo.HistoricalVerificationRequestAttempt l JOIN dbo.OperationalMetricVerificationAttempt a
      ON a.AttemptId=l.AttemptId WHERE l.RequestId=h.RequestId FOR JSON PATH)) AS linked
    FROM dbo.HistoricalVerificationRequest h WHERE h.RequestId IN (REQUEST_IDS)
    FOR JSON PATH)) AS [rows]
 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
"""
POWERSHELL = r"""
if (Get-Process FactoryConnect.Edge -ErrorAction SilentlyContinue) {throw 'Edge must be off'}
$owners=@()
foreach ($port in 5080,5090) {
    $listeners=@(Get-NetTCPConnection -State Listen -LocalPort $port)
    if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1') {throw 'Unexpected listener'}
    $owner=$listeners[0].OwningProcess
    $process=Get-Process -Id $owner
    $expected=if ($port -eq 5080) {'FactoryConnect.Api'} else {'FactoryConnect.Dashboard'}
    if ($process.Name -ne $expected) {throw 'Unexpected service'}
    $owners+=("$owner/" + $process.StartTime.ToUniversalTime().Ticks)
    if ($port -eq 5080) {$api=$owner}
}
$c=New-Object System.Data.SqlClient.SqlConnection
$c.ConnectionString='Server=.\FCINVENTORY;Database=FactoryConnect_V1_Gajra_Work;Integrated Security=True;Encrypt=False;Application Name=FCPerfAdminOverlap'
try {
    $c.Open()
    $cmd=$c.CreateCommand()
    $cmd.CommandTimeout=10
    $cmd.CommandText="SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE host_process_id=$api AND host_name=HOST_NAME() AND database_id=DB_ID() AND DB_NAME()='FactoryConnect_V1_Gajra_Work' AND SERVERPROPERTY('InstanceName')='FCINVENTORY'"
    if ([int]$cmd.ExecuteScalar() -lt 1) {throw 'API database not confirmed'}
    $cmd.CommandText=@'
SQL_QUERY
'@
    $r=$cmd.ExecuteReader()
    $json=''
    try {while($r.Read()) {$json+=$r.GetString(0)}} finally {$r.Dispose()}
    $memory=[int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1024)
    [Console]::WriteLine(($owners -join ',') + '|' + $memory)
    [Console]::WriteLine($json)
} finally {$c.Dispose()}
"""


def snapshot(ids):
    # Canonical UUIDs only; no user-controlled SQL fragments.
    values = ",".join("'" + str(uuid.UUID(x)) + "'" for x in ids) or "'00000000-0000-0000-0000-000000000000'"
    sql = SQL.replace("RESULT_HEX", RESULT).replace("REQUEST_IDS", values)
    owners, raw = ps(POWERSHELL.replace("SQL_QUERY", sql)).splitlines()
    identity, ram = owners.split("|")
    return dict(load_json(raw), owners=identity, availableMB=int(ram))


def cookie_value(raw):
    token = raw.strip().removeprefix("fc1.session=")
    require(len(token) > 1 and "fc1.session=" not in token
            and all(33 <= ord(c) <= 126 and c not in ';,"' for c in token), "Invalid session")
    return token


def admin(token, request_id, submit=False):
    # Exact API contract, fixed loopback origin, no redirects or error body persistence.
    require(str(uuid.UUID(request_id)) == request_id, "Invalid request ID")
    host, port = bench.loopback_origin(ORIGIN)
    headers = {"Cookie": "fc1.session=" + token, "Accept": "application/json"}
    body = None
    path = ROUTE + "/" + request_id
    if submit:
        path = ROUTE
        headers.update({"Content-Type": "application/json", "X-FC-Request": "request-verification"})
        body = json.dumps(dict(requestId=request_id, machineId=MACHINE, resultId=RESULT,
                               historicalVerificationContract=CONTRACT, mode="Reverify")).encode()
    conn = http.client.HTTPConnection(host, port, timeout=TIMEOUT)
    try:
        conn.request("POST" if submit else "GET", path, body=body, headers=headers)
        with conn.getresponse() as response:
            require(response.status == (202 if submit else 200), f"Unexpected admin HTTP {response.status}")
            raw = response.read(65537)
            require(len(raw) <= 65536, "Admin response too large")
            try:
                value = load_json(raw)
            except (ValueError, UnicodeError):
                raise QualificationError("Invalid admin JSON") from None
        require(isinstance(value, dict) and value.get("requestId") == request_id, "Wrong request identity")
        if submit:
            require(value.get("created") is True, "New submission not confirmed")
            return
        state = value.get("executionState")
        number = value.get("eventNumber")
        require(type(number) is int and 0 <= number <= 2147483647
                and state in ("Queued", "Running", "Completed")
                and (number == 0) == (state == "Queued"), "Unexpected request state")
        require("attemptRecorded" in value and "attemptOutcome" in value, "Missing attempt status")
        require((value["attemptRecorded"] is True and value["attemptOutcome"] == "Verified")
                if state == "Completed" else
                (value["attemptRecorded"] is None and value["attemptOutcome"] is None),
                "Request did not produce a Verified attempt")
        return {key: value[key] for key in ("requestId", "executionState", "eventNumber",
                                           "attemptRecorded", "attemptOutcome")}
    finally:
        conn.close()


def stamp(value):
    t = datetime.fromisoformat(value.replace("Z", "+00:00"))
    require(t.utcoffset() == timedelta(0), "Non-UTC evidence")
    return t


def overlap(attempt, samples):
    start, end = stamp(attempt["startedUtc"]), stamp(attempt["completedUtc"])
    require(start <= end, "Invalid attempt interval")
    hits = []
    for sample in samples:
        if sample["warmup"] or sample.get("error") or sample.get("status") != 200:
            continue
        left = stamp(sample["startedUtc"])
        right = left + timedelta(milliseconds=sample["elapsedMs"])
        # Exclude boundary-only contact and tiny clock/rounding differences.
        if min(end, right) - max(start, left) > timedelta(milliseconds=5):
            hits.append(sample["index"])
    return hits


def reconcile(before, after, ids, samples):
    require(before["owners"] == after["owners"], "Service restarted")
    require(after["active"] == 0, "Outstanding administrator work")
    require(all(after[key] - before[key] == len(ids) for key in ("requests", "links", "attempts")),
            "Unexplained request/link/attempt count delta")
    rows = after["rows"]
    require(len(rows) == len(ids) and {r["requestId"] for r in rows} == set(ids), "Missing exact requests")
    contract = CONTRACT.encode("utf-16le").hex().upper()
    attempts, matched = set(), {}
    for row in rows:
        require(row["mode"] == 2 and row["targets"] == 1 and row["contractHex"] == contract
                and row["targetRows"] == [dict(ordinal=0, batch=0, resultId=RESULT)], "Wrong exact target")
        events = row["events"]
        require([(e["number"], e["state"]) for e in events] == [(1, 1), (2, 4)]
                and len(row["linked"]) == 1, "Unexpected lifecycle or link count")
        attempt = row["linked"][0]
        require(attempt["claim"] == 1 and attempt["outcome"] == 1 and attempt["resultId"] == RESULT
                and attempt["contractHex"] == contract and attempt["attemptId"] not in attempts,
                "Wrong durable attempt")
        require(stamp(row["requestedUtc"]) <= stamp(events[0]["utc"]) <= stamp(attempt["startedUtc"])
                <= stamp(attempt["completedUtc"]) <= stamp(events[1]["utc"]), "Invalid lifecycle times")
        attempts.add(attempt["attemptId"])
        hits = overlap(attempt, samples)
        if hits:
            matched[row["requestId"]] = hits
    return {"verifiedAttempts": len(attempts), "overlappingAttempts": len(matched),
            "overlapByRequest": matched, "overlappingSamples": sorted({i for hits in matched.values() for i in hits})}


def save(root, record):
    path = root / "summary.json"
    temp = root / "summary.tmp"
    temp.write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    temp.replace(path)


def run(root, request, token, before, record):
    samples, ids = record["samples"], record["requestIds"]
    host, port = bench.loopback_origin(ORIGIN)
    endpoint, target = bench.TARGETS[SCENARIO]

    def report(warmup=False):
        s = bench.measure(host, port, endpoint, request, token, TIMEOUT, root, len(samples)+1, warmup)
        samples.append(s)
        save(root, record)
        print(f"Report {s['index']}: {s.get('status', 'error')} {s['elapsedMs']} ms", flush=True)
        require(not s.get("error") and s.get("status") == 200
                and s.get("semanticSha256") == RESPONSE_HASH, "HTTP failure or strict response mismatch")

    report(True)
    for _ in range(BATCHES):
        current = snapshot(ids)
        require(current["owners"] == before["owners"] and current["availableMB"] >= MIN_RAM_MB
                and current["active"] == 0
                and all(current[k] - before[k] == len(ids) for k in ("requests", "links", "attempts")),
                "Service, RAM or competing verification work changed")
        record.setdefault("roundResources", []).append({k: current[k] for k in ("capturedUtc", "availableMB") if k in current})
        key = str(uuid.uuid4())
        ids.append(key)
        save(root, record)  # Persist the ID BEFORE sending; never retry with a new ID.
        admin(token, key, True)
        record["acceptedIds"].append(key)
        save(root, record)
        print(f"Submitted {key}", flush=True)
        deadline = time.monotonic() + 60
        for _ in range(PER_BATCH):
            require(time.monotonic() < deadline, "Batch deadline exceeded")
            report()
            time.sleep(PACE_SECONDS)
        while True:
            require(time.monotonic() < deadline, "Request still outstanding; stop submissions")
            progress = admin(token, key)
            if progress["executionState"] == "Completed":
                record["completed"].append(progress)
                save(root, record)
                break
            time.sleep(0.5)
    after = snapshot(ids)
    record["after"] = after
    record["summary"] = bench.summarize(samples, target)
    record["baselineEquivalent"] = record["summary"]["stable"] and record["summary"]["semanticSha256"] == RESPONSE_HASH
    record["reconciliation"] = reconcile(before, after, ids, samples)
    require(len(ids) == BATCHES and record["summary"]["measuredCount"] == BATCHES * PER_BATCH
            and record["summary"]["stable"] and record["summary"]["latencyPassed"] is True,
            "Incomplete or slow reporting qualification")
    require(record["reconciliation"]["overlappingAttempts"] >= MIN_OVERLAPPING_ATTEMPTS,
            "Insufficient actual attempt overlap; qualification inconclusive")
    overlap_indices = set(record["reconciliation"]["overlappingSamples"])
    overlaps = [s["elapsedMs"] for s in samples if s["index"] in overlap_indices]
    record["reconciliation"]["overlapMaxMs"] = max(overlaps)
    require(max(overlaps) < target, "An overlapping report exceeded the latency target")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True, help="Accepted 7bec94c5 strict evidence directory")
    parser.add_argument("--check-baseline", action="store_true", help="Offline check; no HTTP or SQL")
    args = parser.parse_args(argv)
    root = None
    record = None
    try:
        request = baseline(args.baseline)
        if args.check_baseline:
            print("Pinned baseline verified. No requests sent.")
            return 0
        require(subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() == HEAD,
                "Expected application checkpoint 7bec94c5")
        require(subprocess.run(["git", "diff", "--quiet", "HEAD", "--", "src", "scripts/dev"], check=False).returncode == 0,
                "Application or launcher has tracked modifications")
        input("Log into the isolated dashboard, then press Enter. ")
        pre = snapshot([])
        require(pre["active"] == 0 and pre["priorVerified"] > 0, "Target not verified or existing active work")
        require(input("Confirm restored disposable clone, running build 7bec94c5, reporting-only, "
                      "diagnostics OFF, automatic verification discovery OFF, administrator worker ON, "
                      "no other users or jobs. Authorize 10 Reverify requests for GG-003 OEE (2026-10-28). Type YES: ") == "YES",
                "Operator declined")
        input("Copy only fc1.session from Firefox, then press Enter. ")
        token = cookie_value(ps("try {$v=(Get-Clipboard -Raw).Trim(); Write-Output $v} finally {Set-Clipboard -Value ' '}"))
        input("Close Firefox without signing out, then press Enter. ")
        time.sleep(15)
        before = snapshot([])
        require(before["owners"] == pre["owners"] and before["active"] == 0
                and before["availableMB"] >= MIN_RAM_MB and before["priorVerified"] > 0
                and all(before[k] == pre[k] for k in ("requests", "links", "attempts")),
                "Preflight changed; stop")
        root = Path(tempfile.mkdtemp(prefix="FC-PERF-03G7C-"))
        print("Evidence directory:", root, flush=True)
        (root / "request.json").write_bytes(request)
        record = dict(commit=HEAD, databaseLabel=DB, scenario=SCENARIO, origin=ORIGIN,
                      requestSha256=REQUEST_HASH, expectedSemanticSha256=RESPONSE_HASH,
                      targetResultId=RESULT, mode="Reverify", batchCount=BATCHES, samplesPerBatch=PER_BATCH,
                      paceSeconds=PACE_SECONDS, minOverlapAttempts=MIN_OVERLAPPING_ATTEMPTS, before=before, requestIds=[], acceptedIds=[], completed=[], samples=[], passed=False)
        save(root, record)
        run(root, request, token, before, record)
        record["passed"] = True
        print(json.dumps({"summary": record["summary"], "reconciliation": record["reconciliation"]}, indent=2))
        return 0
    except (OSError, http.client.HTTPException, ValueError, KeyError, TypeError,
            subprocess.SubprocessError, EOFError, KeyboardInterrupt) as exc:
        # Avoid echoing raw server/JSON/credential exceptions.
        message = str(exc) if isinstance(exc, QualificationError) else type(exc).__name__
        print("Qualification stopped:", message, file=sys.stderr)
        if record is not None:
            record["failure"] = message
        return 1
    finally:
        if record is not None:
            record.setdefault("summary", bench.summarize(record["samples"], bench.TARGETS[SCENARIO][1]))
            save(root, record)
            print("Evidence:", root, "- do not resubmit unresolved IDs automatically.")


if __name__ == "__main__":
    sys.exit(main())
