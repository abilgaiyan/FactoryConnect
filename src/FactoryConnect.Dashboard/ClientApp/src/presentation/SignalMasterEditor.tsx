import { type FormEvent, useEffect, useState } from "react";

const types = ["Digital", "Analog", "Counter", "WholeNumber", "Numeric", "Text", "Enumeration", "Timestamp"];
interface Mapping { source: string; address: string; signalKey: string; type: number; invert: boolean }
interface Normalization { source: string; address: string }
interface Master { streamKey: string; mappings: Mapping[]; executionNormalization: Normalization | null; moxaStatusNormalization: Normalization | null }
const blank = (): Mapping => ({ source: "mtconnect", address: "", signalKey: "", type: 0, invert: false });

export default function SignalMasterEditor({ machineId }: { machineId: string }) {
  const base = "/api/admin/v1/machines/" + encodeURIComponent(machineId);
  const [revision, setRevision] = useState(0);
  const [status, setStatus] = useState<"loading" | "uncommissioned" | "missing" | "ready" | "error">("loading");
  const [master, setMaster] = useState<Master | null>(null);
  const [streamKey, setStreamKey] = useState("");
  const [mappings, setMappings] = useState<Mapping[]>([blank()]);
  const [mode, setMode] = useState("none");
  const [normalizationIndex, setNormalizationIndex] = useState(0);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    const options = { credentials: "same-origin" as const, cache: "no-store" as const, signal: controller.signal };
    setStatus("loading"); setError(""); setMaster(null); setStreamKey("");
    void (async () => {
      try {
        const acquisition = await fetch(base + "/acquisition-master", options);
        if (controller.signal.aborted) return;
        if (acquisition.status === 404) { setStatus("uncommissioned"); return; }
        if (!acquisition.ok) throw new Error("Unable to load acquisition master (HTTP " + acquisition.status + ").");
        const device = await acquisition.json() as { deviceKey: string };
        const response = await fetch(base + "/signal-master", options);
        if (controller.signal.aborted) return;
        setStreamKey("mtconnect:" + device.deviceKey.trim().toUpperCase());
        if (response.status === 404) { setStatus("missing"); return; }
        if (!response.ok) throw new Error("Unable to load signal master (HTTP " + response.status + ").");
        const value = await response.json() as Master;
        if (!controller.signal.aborted) { setMaster(value); setStatus("ready"); }
      } catch (cause) {
        if (!controller.signal.aborted) { setStatus("error"); setError(cause instanceof Error ? cause.message : "Unable to load signal master."); }
      }
    })();
    return () => controller.abort();
  }, [base, revision]);

  function update(index: number, patch: Partial<Mapping>) {
    setMappings(rows => rows.map((row, i) => i === index ? { ...row, ...patch } : row));
  }
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || status !== "missing" || !streamKey) return;
    const rows = mappings.map(row => ({ ...row, source: row.source.trim(), address: row.address.trim(), signalKey: row.signalKey.trim() }));
    const selected = rows[normalizationIndex];
    if (rows.some(row => !row.source || !row.address || !row.signalKey) || (mode !== "none" && !selected)) return;
    const normalization = selected ? { source: selected.source, address: selected.address } : null;
    setSaving(true); setError("");
    try {
      const response = await fetch(base + "/signal-master", {
        method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "commission-signal-master" },
        body: JSON.stringify({ streamKey, mappings: rows, executionNormalization: mode === "execution" ? normalization : null, moxaStatusNormalization: mode === "moxa" ? normalization : null }),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Commissioning rejected. Refresh and check the acquisition identity and existing mappings." : "Unable to commission signals (HTTP " + response.status + ").");
      setStatus("loading"); setRevision(value => value + 1);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to commission signals."); }
    finally { setSaving(false); }
  }
  return <section aria-label="Signal mapping master">
    <h4>Signal mapping master</h4>
    <p>Initial SQL commissioning only. Runtime activation is unchanged.</p>
    <button type="button" disabled={saving || status === "loading"} onClick={() => setRevision(value => value + 1)}>Refresh signal mappings</button>
    {error && <p role="alert">{error}</p>}
    {status === "loading" && <p role="status">Loading signal mappings…</p>}
    {status === "uncommissioned" && <p>Commission acquisition first, then refresh signal mappings.</p>}
    {status === "ready" && master && <>
      <p>Stream: {master.streamKey}</p>
      <p>Normalization: {master.executionNormalization ? "CNC execution" : master.moxaStatusNormalization ? "MOXA status" : "None"}</p>
      <table><thead><tr><th>Source</th><th>Address</th><th>Canonical signal</th><th>Type</th><th>Invert</th></tr></thead>
        <tbody>{master.mappings.map((row, i) => <tr key={i}><td>{row.source}</td><td>{row.address}</td><td>{row.signalKey}</td><td>{types[row.type] ?? row.type}</td><td>{row.invert ? "Yes" : "No"}</td></tr>)}</tbody></table>
      <p>Commissioned mappings are read-only until a qualified change workflow is available.</p>
    </>}
    {status === "missing" && <form onSubmit={save}>
      <p>Stream: {streamKey}</p>
      {mappings.map((row, i) => <fieldset key={i} disabled={saving}>
        <legend>Mapping {i + 1}</legend>
        <label>Source<input required value={row.source} onChange={event => update(i, { source: event.currentTarget.value })} /></label>
        <label>Address<input required value={row.address} onChange={event => update(i, { address: event.currentTarget.value })} /></label>
        <label>Canonical signal<input required value={row.signalKey} onChange={event => update(i, { signalKey: event.currentTarget.value })} /></label>
        <label>Type<select value={row.type} onChange={event => update(i, { type: Number(event.currentTarget.value) })}>{types.map((type, index) => <option key={type} value={index}>{type}</option>)}</select></label>
        <label><input type="checkbox" checked={row.invert} onChange={event => update(i, { invert: event.currentTarget.checked })} /> Invert</label>
        <button type="button" disabled={mappings.length === 1} onClick={() => { setMappings(rows => rows.filter((_, index) => index !== i)); setNormalizationIndex(0); }}>Remove mapping</button>
      </fieldset>)}
      <button type="button" disabled={saving} onClick={() => setMappings(rows => [...rows, blank()])}>Add signal mapping</button>
      <label>Normalization<select disabled={saving} value={mode} onChange={event => setMode(event.currentTarget.value)}><option value="none">None</option><option value="execution">CNC execution</option><option value="moxa">MOXA status</option></select></label>
      {mode !== "none" && <label>Normalization mapping<select disabled={saving} value={normalizationIndex} onChange={event => setNormalizationIndex(Number(event.currentTarget.value))}>{mappings.map((row, i) => <option key={i} value={i}>{i + 1}: {row.address} — {row.signalKey}</option>)}</select></label>}
      <button type="submit" disabled={saving}>{saving ? "Commissioning…" : "Commission signal master"}</button>
    </form>}
  </section>;
}
