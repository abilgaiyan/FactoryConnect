import { useState } from "react";
import { OperationMaster } from "./OperationMaster.tsx";
import { PartMaster } from "./PartMaster.tsx";
import { ScheduleMaster } from "./ScheduleMaster.tsx";
import { DowntimeReasonAdministration } from "./DowntimeReasonAdministration.tsx";
import "./supervisor-preview.css";
import "./administration.css";

export default function MastersPage() {
  const [section, setSection] = useState("parts");
  const sections = [["parts", "Parts"], ["operations", "Operations"], ["schedule", "Shifts & breaks"], ["downtime", "Downtime reasons"], ["general", "General configuration"]] as const;
  return <section className="supervisor-preview administration-workspace" aria-label="Masters workspace">
    <h1>Masters</h1>
    <div className="administration-layout">
      <nav className="administration-navigation" aria-label="Masters sections">{sections.map(([id,label]) => <button key={id} type="button" aria-current={section === id ? "page" : undefined} onClick={() => setSection(id)}>{label}</button>)}</nav>
      <div className="administration-content">
    {section === "general" && <section aria-label="General configuration">
      <h2>General configuration</h2>
      <dl><dt>Current dashboard display time zone</dt><dd>Indian Standard Time (IST) — Asia/Kolkata (UTC+05:30)</dd>
      <dt>Storage and audit time</dt><dd>UTC</dd></dl>
      <p>Display setting only. Site schedule authority and historical shift boundaries are unchanged. Editable site configuration is not yet available.</p>
    </section>}
    {section === "schedule" && <ScheduleMaster />}
    {section === "parts" && <PartMaster />}
    {section === "operations" && <OperationMaster />}
    {section === "downtime" && <DowntimeReasonAdministration />}
      </div>
    </div>
  </section>;
}
