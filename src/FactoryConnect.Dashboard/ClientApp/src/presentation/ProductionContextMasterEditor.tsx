import { useEffect, useState } from "react";

export default function ProductionContextMasterEditor({ machineId }: { machineId: string }) {
  const endpoint = "/api/admin/v1/machines/" + encodeURIComponent(machineId) + "/production-context-master";
  const [document, setDocument] = useState("");
  const [status, setStatus] = useState<"loading" | "missing" | "existing" | "error">("loading");
  const [message, setMessage] = useState("");
  const [saving, setSaving] = useState(false);
  const [confirmed, setConfirmed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch(endpoint, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (controller.signal.aborted) return;
        if (response.status === 404) { setStatus("missing"); return; }
        if (!response.ok) throw new Error("Unable to read production context (HTTP " + response.status + ").");
        const data: unknown = await response.json();
        if (!controller.signal.aborted) { setDocument(JSON.stringify(data, null, 2)); setStatus("existing"); }
      } catch (cause) {
        if (!controller.signal.aborted) { setStatus("error"); setMessage(cause instanceof Error ? cause.message : "Unable to load production context."); }
      }
    })();
    return () => controller.abort();
  }, [endpoint]);
  async function commission() {
    if (saving || !confirmed || status !== "missing") return;
    setSaving(true); setMessage("");
    try {
      const payload: unknown = JSON.parse(document);
      const response = await fetch(endpoint, { method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "commission-production-context-master" },
        body: JSON.stringify(payload) });
      if (!response.ok) throw new Error("Commissioning rejected (HTTP " + response.status + ").");
      const read = await fetch(endpoint, { credentials: "same-origin", cache: "no-store" });
      if (!read.ok) { setStatus("error"); throw new Error("Commissioning accepted but readback failed. Refresh before retrying."); }
      const persisted: unknown = await read.json();
      setDocument(JSON.stringify(persisted, null, 2)); setStatus("existing"); setMessage("Production context commissioned.");
    } catch (cause) { setMessage(cause instanceof Error ? cause.message : "Commissioning failed."); }
    finally { setSaving(false); }
  }
  return <section aria-label="Production context master">
    <h4>Production context master</h4>
    <p>Initial commissioning preserves existing assignment identities and effective dates. Existing commissioned data is read-only.</p>
    {status === "loading" && <p role="status">Loading…</p>}
    {(status === "missing" || status === "existing") && <>
      <label>Production context commissioning document
        <textarea rows={12} value={document} readOnly={status === "existing" || saving}
          onChange={event => { setDocument(event.currentTarget.value); setConfirmed(false); }} />
      </label>
      {status === "missing" && <>
        <p>Paste the verified version 1 commissioning document for machine {machineId}. Do not generate replacement identities for an existing machine.</p>
        <label><input type="checkbox" checked={confirmed} disabled={saving} onChange={event => setConfirmed(event.currentTarget.checked)} /> I verified the source identities and effective periods.</label>
        <button type="button" disabled={!confirmed || !document.trim() || saving} onClick={() => void commission()}>Commission production context</button>
      </>}
    </>}
    {message && <p role="status">{message}</p>}
  </section>;
}
