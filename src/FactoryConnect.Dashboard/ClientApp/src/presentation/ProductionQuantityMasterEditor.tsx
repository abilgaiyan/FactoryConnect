import { type FormEvent, useEffect, useState } from "react";

const supervisorStream = "supervisor-production-quantity";
interface Master { machineId: string; source: number; streamKey: string }

export default function ProductionQuantityMasterEditor({ machineId }: { machineId: string }) {
  const url = "/api/admin/v1/machines/" + encodeURIComponent(machineId) + "/quantity-master";
  const [master, setMaster] = useState<Master | null>(null);
  const [status, setStatus] = useState<"loading" | "missing" | "ready" | "error">("loading");
  const [revision, setRevision] = useState(0);
  const [source, setSource] = useState(0);
  const [stream, setStream] = useState("");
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
        if (!response.ok) throw new Error("Unable to read quantity master (HTTP " + response.status + ").");
        const value = await response.json() as Master;
        if (value.source !== 1 && value.source !== 2) throw new Error("Unknown commissioned quantity source.");
        if (!controller.signal.aborted) { setMaster(value); setStatus("ready"); }
      } catch (cause) {
        if (!controller.signal.aborted) { setStatus("error"); setError(cause instanceof Error ? cause.message : "Unable to load quantity master."); }
      }
    })();
    return () => controller.abort();
  }, [url, revision]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || status !== "missing" || (source !== 1 && source !== 2)) return;
    const streamKey = source === 2 ? supervisorStream : stream.trim();
    if (!streamKey || (source === 1 && streamKey === supervisorStream)) {
      setError("Enter the existing CNC quantity stream identity, not the reserved supervisor stream."); return;
    }
    setSaving(true); setError("");
    try {
      const response = await fetch(url, {
        method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "commission-quantity-master" },
        body: JSON.stringify({ source, streamKey }),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Commissioning rejected. Refresh to check existing configuration and active hierarchy." : "Unable to commission quantity source (HTTP " + response.status + ").");
      setStatus("loading"); setRevision(value => value + 1);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to commission quantity source."); }
    finally { setSaving(false); }
  }

  return <section aria-label="Production quantity configuration">
    <h4>Production quantity configuration</h4>
    <p>SQL commissioning master. Runtime quantity processing is not activated by this screen.</p>
    <button type="button" disabled={saving || status === "loading"} onClick={() => setRevision(value => value + 1)}>Refresh quantity configuration</button>
    {status === "loading" && <p role="status">Loading quantity configuration…</p>}
    {error && <p role="alert">{error}</p>}
    {status === "ready" && master && <>
      <dl><dt>Quantity source</dt><dd>{master.source === 1 ? "CNC Counter" : "Supervisor Entry"}</dd><dt>Quantity stream</dt><dd>{master.streamKey}</dd></dl>
      <p role="status">Commissioned. Source changes require a qualified continuity workflow.</p>
    </>}
    {status === "missing" && <form onSubmit={save}>
      <p>Select the existing production quantity authority. Do not change a retained stream identity.</p>
      <label>Production quantity source<select required value={source || ""} disabled={saving} onChange={event => setSource(Number(event.currentTarget.value))}>
        <option value="">Select source</option><option value="1">CNC Counter</option><option value="2">Supervisor Entry</option>
      </select></label>
      {source === 1 && <label>Existing CNC quantity stream<input required value={stream} disabled={saving} onChange={event => setStream(event.currentTarget.value)} /></label>}
      {source === 2 && <p>Quantity stream: {supervisorStream}</p>}
      <button type="submit" disabled={saving || source === 0 || (source === 1 && !stream.trim())}>{saving ? "Commissioning…" : "Commission quantity source"}</button>
    </form>}
  </section>;
}
