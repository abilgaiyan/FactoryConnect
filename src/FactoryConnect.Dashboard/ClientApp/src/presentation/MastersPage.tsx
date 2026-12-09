import { OperationMaster } from "./OperationMaster.tsx";
import { PartMaster } from "./PartMaster.tsx";
import { ScheduleMaster } from "./ScheduleMaster.tsx";
import { DowntimeReasonAdministration } from "./DowntimeReasonAdministration.tsx";
import "./supervisor-preview.css";
import "./administration.css";

export function MasterContent({ section }: { section: string }) {
  return <>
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
  </>;
}
