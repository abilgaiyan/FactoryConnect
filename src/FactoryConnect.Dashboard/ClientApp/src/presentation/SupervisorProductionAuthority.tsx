import { useEffect, useState } from "react";

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function ProductionAuthorityActions({ machineId, entryId }: { readonly machineId: string; readonly entryId: string }) {
  const entry = entryId;
  const [revision, setRevision] = useState("");
  const [inspection, setInspection] = useState("Inspect current approved revision before qualification.");
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setConfirmed(false); setRevision(""); setReceipt(""); setVerification(""); setCoverage(false); setReconciled(false);
    void fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machineId)}/production-entries/${encodeURIComponent(entryId)}/qualification-readiness`, { signal: controller.signal, cache: "no-store" }).then(async response => {
      if (!response.ok) throw new Error("Readiness unavailable");
      const d = await response.json();
      if (controller.signal.aborted) return;
      if (d.classification !== "SupervisorQualificationReadinessDiagnosticOnly" || d.machineId !== machineId || d.entryId !== entryId || d.publicationAuthorized !== false) throw new Error("Readiness identity mismatch");
      if (d.sourceKind === "SupervisorRevision" && d.localReviewDecision === "Approved" && d.readinessStatus === "QualificationReceiptMissing" && typeof d.currentEvidenceId === "string" && guid.test(d.currentEvidenceId)) setRevision(d.currentEvidenceId);
      if (d.sourceKind === "SupervisorRevision" && d.localReviewDecision === "Approved" &&
          ["IndependentVerificationMissing", "CoverageAndPopulationReconciliationNotEstablished"].includes(d.readinessStatus) &&
          typeof d.receiptId === "string" && guid.test(d.receiptId)) {
        setReceipt(d.receiptId);
        if (d.readinessStatus === "CoverageAndPopulationReconciliationNotEstablished" &&
            typeof d.verificationId === "string" && guid.test(d.verificationId)) setVerification(d.verificationId);
      }
      setInspection(String(d.readinessStatus));
    }).catch(() => { if (!controller.signal.aborted) setInspection("Readiness unavailable"); });
    return () => controller.abort();
  }, [machineId, entryId, refresh]);
  const [receipt, setReceipt] = useState("");
  const [verification, setVerification] = useState("");
  const [population, setPopulation] = useState("");
  const [quantity, setQuantity] = useState("");
  const [reconciled, setReconciled] = useState(false);
  const [coverage, setCoverage] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const validQuantity = quantity.trim() !== "" && Number.isSafeInteger(Number(quantity)) && Number(quantity) >= 0;
  async function submit(action: "qualify" | "verify" | "publish") {
    if (busy || !guid.test(machineId)) return;
    const id = crypto.randomUUID();
    const base = "/api/supervisor/v1/machines/" + encodeURIComponent(machineId);
    const path = action === "qualify" ? base + "/entries/" + encodeURIComponent(entry) + "/qualify"
      : base + "/qualification-receipts/" + encodeURIComponent(receipt) + "/" + action;
    const body = action === "qualify" ? { revisionId: revision, receiptId: id, populationKey: population, populationReconciled: reconciled }
      : action === "verify" ? { verificationId: id, verifiedQuantity: Number(quantity), populationKey: population, completeCoverageConfirmed: coverage, populationReconciled: reconciled }
      : { verificationId: verification, publicationId: id, publicationConfirmed: confirmed };
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json", "X-FC-Request": action + "-production" }, body: JSON.stringify(body) });
      if (!response.ok) throw new Error("Request rejected (HTTP " + response.status + ")");
      const result = await response.json();
      const returned = action === "qualify" ? result.receiptId : action === "verify" ? result.verificationId : result.publicationId;
      if (returned !== id) throw new Error("Unexpected response identity; inspect persisted evidence before retrying");
      if (action === "qualify") { setReceipt(id); setVerification(""); }
      if (action === "verify") setVerification(id);
      setMessage(action + " succeeded: " + id);
      setRefresh(n => n + 1);
    } catch (error) {
      setMessage(String(error) + ". Inspect persisted evidence before retrying.");
    } finally {
      setBusy(false);
      setConfirmed(false);
      setReconciled(false);
      setCoverage(false);
    }
  }
  return <details className="supervisor-detail">
    <summary>Administrator production evidence actions (opt-in)</summary>
    <p>Machine: {machineId}. Use exact persisted evidence IDs. Separate authorized identities must qualify and verify. These actions do not publish canonical OEE.</p>
    <fieldset disabled={busy}>
      <p>Selected entry: {entry}</p>
      <button type="button" onClick={() => { setRevision(""); setReconciled(false); setRefresh(n => n + 1); }}>Refresh approved revision</button>
      <p role="status">{inspection}</p>
      <p>Eligible revision: {revision || "Unavailable"}</p>
      <label>Population reference <input value={population} onChange={e => { setPopulation(e.target.value); setReconciled(false); setCoverage(false); }} /></label>
      <label><input type="checkbox" checked={reconciled} onChange={e => setReconciled(e.target.checked)} /> Population reconciliation independently established</label>
      <button type="button" disabled={!guid.test(entry) || !guid.test(revision) || !population.trim() || !reconciled} onClick={() => void submit("qualify")}>Qualify revision</button>
      <p>Qualification receipt: {receipt || "Unavailable"}</p>
      <label>Independently verified quantity <input type="number" min="0" step="1" value={quantity} onChange={e => { setQuantity(e.target.value); setCoverage(false); }} /></label>
      <label><input type="checkbox" checked={coverage} onChange={e => setCoverage(e.target.checked)} /> Complete coverage independently established</label>
      <button type="button" disabled={!guid.test(receipt) || Boolean(verification) || !validQuantity || !population.trim() || !coverage || !reconciled} onClick={() => void submit("verify")}>Verify receipt</button>
      <p>Verification receipt: {verification || "Unavailable"}</p>
      <label><input type="checkbox" checked={confirmed} disabled={!guid.test(verification)} onChange={e => setConfirmed(e.target.checked)} /> Confirm publication of this verified production</label>
      <button type="button" disabled={!guid.test(receipt) || !guid.test(verification) || !confirmed} onClick={() => void submit("publish")}>Publish verified production</button>
    </fieldset>
    <p role="status">{message}</p>
  </details>;
}

export function SupervisorProductionAuthority({ machineId, entryId }: { readonly machineId: string; readonly entryId: string }) {
  const [allowed, setAllowed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    setAllowed(false);
    void fetch("/api/auth/v1/me", { signal: controller.signal, cache: "no-store" })
      .then(async response => {
        if (!response.ok) return;
        const user = await response.json();
        if (!controller.signal.aborted) setAllowed(user?.role === "Administrator");
      }).catch(() => {});
    return () => controller.abort();
  }, [machineId]);
  return allowed ? <ProductionAuthorityActions key={entryId} machineId={machineId} entryId={entryId} /> : null;
}
