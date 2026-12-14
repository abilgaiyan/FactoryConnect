import { type FormEvent, useEffect, useState } from "react";

interface Mapping { source: string; address: string; signalKey: string; type: number; invert: boolean }
interface Binding { acquisitionStreamKey: string; source: string; address: string; signalKey: string }
interface Signals { streamKey: string; mappings: Mapping[] }

export default function CncCounterBindingEditor({ machineId }: { machineId: string }) {
  const base = "/api/admin/v1/machines/" + encodeURIComponent(machineId);
  const [revision, setRevision] = useState(0);
  const [status, setStatus] = useState<"loading" | "uncommissioned" | "supervisor" | "missing" | "ready" | "error">("loading");
  const [binding, setBinding] = useState<Binding | null>(null);
  const [choices, setChoices] = useState<Binding[]>([]);
  const [selected, setSelected] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    const options = { credentials: "same-origin" as const, cache: "no-store" as const, signal: controller.signal };
    setStatus("loading"); setError(""); setBinding(null); setChoices([]); setSelected("");
    void (async () => {
      try {
        const existing = await fetch(base + "/cnc-counter-binding", options);
        if (controller.signal.aborted) return;
        if (existing.ok) {
          const value = await existing.json() as Binding;
          if (!controller.signal.aborted) { setBinding(value); setStatus("ready"); }
          return;
        }
        if (existing.status !== 404) throw new Error("Unable to read counter binding (HTTP " + existing.status + ").");
        const quantity = await fetch(base + "/quantity-master", options);
        if (controller.signal.aborted) return;
        if (quantity.status === 404) { setStatus("uncommissioned"); return; }
        if (!quantity.ok) throw new Error("Unable to read quantity master.");
        const authority = await quantity.json() as { source: number };
        if (controller.signal.aborted) return;
        if (authority.source === 2) { setStatus("supervisor"); return; }
        if (authority.source !== 1) throw new Error("Unknown quantity authority.");
        const response = await fetch(base + "/signal-master", options);
        if (controller.signal.aborted) return;
        if (response.status === 404) { setStatus("uncommissioned"); return; }
        if (!response.ok) throw new Error("Unable to read signal master.");
        const signals = await response.json() as Signals;
        const eligible = signals.mappings.filter(row => row.type === 2 && !row.invert &&
          signals.mappings.filter(other => other.source.toUpperCase() === row.source.toUpperCase() &&
            other.address.toUpperCase() === row.address.toUpperCase()).length === 1 &&
          signals.mappings.filter(other => other.signalKey.toUpperCase() === row.signalKey.toUpperCase()).length === 1)
          .map(row => ({ acquisitionStreamKey: signals.streamKey, source: row.source, address: row.address, signalKey: row.signalKey }));
        if (!controller.signal.aborted) { setChoices(eligible); setStatus("missing"); }
      } catch (cause) {
        if (!controller.signal.aborted) { setStatus("error"); setError(cause instanceof Error ? cause.message : "Unable to load counter binding."); }
      }
    })();
    return () => controller.abort();
  }, [base, revision]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || status !== "missing" || selected === "") return;
    const choice = choices[Number(selected)];
    if (!choice) return;
    setSaving(true); setError("");
    try {
      const response = await fetch(base + "/cnc-counter-binding", {
        method: "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "commission-cnc-counter-binding" },
        body: JSON.stringify(choice),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Commissioning rejected. Refresh and verify the existing masters." : "Unable to commission counter binding (HTTP " + response.status + ").");
      setStatus("loading"); setRevision(value => value + 1);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to commission counter binding."); }
    finally { setSaving(false); }
  }

  return <section aria-label="CNC counter binding">
    <h4>CNC counter binding</h4>
    <p>Initial SQL commissioning only. This does not activate CNC quantity processing.</p>
    <button type="button" disabled={saving || status === "loading"} onClick={() => setRevision(value => value + 1)}>Refresh counter binding</button>
    {error && <p role="alert">{error}</p>}
    {status === "loading" && <p role="status">Loading counter binding…</p>}
    {status === "uncommissioned" && <p>Commission acquisition, signal mappings and CNC quantity authority first, then refresh.</p>}
    {status === "supervisor" && <p>Not required for supervisor quantity authority.</p>}
    {status === "ready" && binding && <>
      <dl><dt>Acquisition stream</dt><dd>{binding.acquisitionStreamKey}</dd><dt>Source</dt><dd>{binding.source}</dd><dt>Address</dt><dd>{binding.address}</dd><dt>Signal</dt><dd>{binding.signalKey}</dd></dl>
      <p>Commissioned. Counter identity changes require a qualified continuity workflow.</p>
    </>}
    {status === "missing" && (choices.length === 0 ? <p>No eligible non-inverted, unique counter mapping is commissioned.</p> :
      <form onSubmit={save}>
        <label>Commissioned counter<select required value={selected} disabled={saving} onChange={event => setSelected(event.currentTarget.value)}>
          <option value="">Select counter</option>
          {choices.map((choice, index) => <option key={index} value={index}>{choice.source}: {choice.address} — {choice.signalKey}</option>)}
        </select></label>
        <button type="submit" disabled={saving || selected === ""}>{saving ? "Commissioning…" : "Commission counter binding"}</button>
      </form>)}
  </section>;
}
