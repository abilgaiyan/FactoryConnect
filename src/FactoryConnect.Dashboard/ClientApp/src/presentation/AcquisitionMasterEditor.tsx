import { type FormEvent, useEffect, useState } from "react";

interface Master { machineId: string; baseUri: string; deviceKey: string; fromSequence: string }

export default function AcquisitionMasterEditor({ machineId, active }: { machineId: string; active: boolean }) {
  const url = "/api/admin/v1/machines/" + encodeURIComponent(machineId) + "/acquisition-master";
  const [master, setMaster] = useState<Master | null>(null);
  const [status, setStatus] = useState<"loading" | "missing" | "ready" | "error">("loading");
  const [revision, setRevision] = useState(0);
  const [baseUri, setBaseUri] = useState("");
  const [deviceKey, setDeviceKey] = useState("");
  const [fromSequence, setFromSequence] = useState("1");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    setStatus("loading"); setMaster(null); setError("");
    void (async () => {
      try {
        const response = await fetch(url, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (controller.signal.aborted) return;
        if (response.status === 404) { setStatus("missing"); return; }
        if (!response.ok) throw new Error("Unable to read acquisition master (HTTP " + response.status + ").");
        const value = await response.json() as Master;
        if (!controller.signal.aborted) { setMaster(value); setStatus("ready"); }
      } catch (cause) {
        if (!controller.signal.aborted) { setStatus("error"); setError(cause instanceof Error ? cause.message : "Unable to load acquisition master."); }
      }
    })();
    return () => controller.abort();
  }, [url, revision]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || status !== "missing" || !active) return;
    setSaving(true); setError("");
    try {
      const response = await fetch(url, {
        method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "commission-acquisition-master" },
        body: JSON.stringify({ baseUri: baseUri.trim(), deviceKey: deviceKey.trim(), fromSequence: fromSequence.trim() }),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Commissioning rejected. Refresh to check existing configuration and active hierarchy." : "Unable to commission (HTTP " + response.status + ").");
      setStatus("loading"); setRevision(value => value + 1);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to commission."); }
    finally { setSaving(false); }
  }

  return <section aria-label="Acquisition configuration">
    <h4>Acquisition configuration</h4>
    <p>SQL commissioning master. Edge runtime activation is not changed by this screen.</p>
    <button type="button" disabled={saving || status === "loading"} onClick={() => setRevision(value => value + 1)}>Refresh acquisition configuration</button>
    {status === "loading" && <p role="status">Loading acquisition configuration…</p>}
    {error && <p role="alert">{error}</p>}
    {status === "ready" && master && <>
      <dl><dt>MTConnect endpoint</dt><dd>{master.baseUri}</dd><dt>Device identity</dt><dd>{master.deviceKey}</dd><dt>Initial sequence</dt><dd>{master.fromSequence}</dd></dl>
      <p role="status">Commissioned. Changes require a qualified recommissioning workflow.</p>
    </>}
    {status === "missing" && (active ? <form onSubmit={save}>
      <p>No SQL acquisition configuration has been commissioned.</p>
      <label>MTConnect endpoint<input type="url" required value={baseUri} disabled={saving} onChange={event => setBaseUri(event.currentTarget.value)} /></label>
      <label>Device identity<input required value={deviceKey} disabled={saving} onChange={event => setDeviceKey(event.currentTarget.value)} /></label>
      <label>Initial sequence<input required inputMode="numeric" pattern="[0-9]+" value={fromSequence} disabled={saving} onChange={event => setFromSequence(event.currentTarget.value)} /></label>
      <button type="submit" disabled={saving}>{saving ? "Commissioning…" : "Commission machine"}</button>
    </form> : <p>Activate the machine and its organization hierarchy before commissioning.</p>)}
  </section>;
}
