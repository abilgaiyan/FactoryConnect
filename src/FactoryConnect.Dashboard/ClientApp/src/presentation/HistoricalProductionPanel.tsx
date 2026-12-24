import { useReportAutoLoad, type ReportAutoLoad } from "./use-report-auto-load.ts";
import { useEffect, useState } from "react";
import { readHistoricalProduction } from "../application/historical-production-reader.ts";
import type { HistoricalProductionDisplayResult } from "../application/historical-production-presentation.ts";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";
import type { ReportingClient } from "../api/reporting/index.ts";
import { readOrganizationProduction } from "../application/historical-production-organization.ts";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { formatReportDate } from "./date-formatting.ts";

type Report = Awaited<ReturnType<typeof readHistoricalProduction>>;

function productionStatusText(
  result: Exclude<HistoricalProductionDisplayResult,
    {state:"calculated"}>,
): string {
  return result.state === "unscheduled"
    ? "Unscheduled"
    : "Unavailable: " + result.reason;
}
export function exportProductionCsv(rows:readonly {id:string;label:string;result:Report["total"]}[],level:string,from:string,through:string):string {
  const cell=(value:string|number|null)=>{
    const raw=value===null?"":String(value);
    const safe=typeof value==="string"&&/^[\s\uFEFF]*[=+@\-]|^[\t\r\n]/.test(raw)?"'"+raw:raw;
    return '"'+safe.replace(/"/g,'""')+'"';
  };
  const lines=[["Level","ID","Label","From","Through","Scope","Status","Reason","Unit","Planned","Accepted","Shortfall","Achievement percent"].map(cell).join(",")];
  for(const {id,label,result} of rows) lines.push([level,id,label,from,through,"selected-machines",result.state,...(result.state==="calculated"?[null,result.quantityUnit,result.planned,result.accepted,result.shortfall,result.percent]:[result.reason,null,null,null,null,null])].map(cell).join(","));
  return "\uFEFF"+lines.join("\r\n")+"\r\n";
}
function downloadProductionCsv(csv:string,name:string) {
  const url=URL.createObjectURL(new Blob([csv],{type:"text/csv;charset=utf-8"}));
  const link=document.createElement("a");
  link.href=url;link.download=name;
  document.body.appendChild(link);
  try{link.click();}finally{link.remove();setTimeout(()=>URL.revokeObjectURL(url),0);}
}
export function HistoricalProductionPanel({rows,from,through,client,autoStart,onAutoSettled}: {
  rows:readonly RangeRow[]; from:string; through:string; client:ReportingClient;
} & ReportAutoLoad) {
  const sources = [...new Map(rows.map(r=>[JSON.stringify([r.source.machineId,r.source.processorId,r.source.siteId]),r.source])).values()];
  const eligible = sources.length > 0 && sources.length <= 100 && selectedDays(from,through).length <= 31 && sources.length * selectedDays(from,through).length <= 300 &&
    new Set(sources.map(s=>s.machineId.toLowerCase())).size === sources.length;
  const key = JSON.stringify([from,through,sources]);
  const [attempt,setAttempt] = useState(0);
  const [state,setState] = useState<{attempt:number;key:string;report?:Report;error?:string}>();
  useEffect(()=>{
    if (!attempt || !eligible) return;
    const controller = new AbortController();
    void readHistoricalProduction(from,through,sources,client,controller.signal)
      .then(report=>{if(!controller.signal.aborted) setState({attempt,key,report});})
      .catch(error=>{if(!controller.signal.aborted) setState({attempt,key,error:error instanceof Error?error.message:"Request failed"});});
    return ()=>controller.abort();
  },[attempt,key,client,eligible]);
  const current = eligible && state?.attempt===attempt && state.key===key?state:undefined;
  useReportAutoLoad(autoStart, eligible, attempt, !!current, () => setAttempt(n => n + 1), onAutoSettled);
  const report = current?.report;
  const calculated = report?.daily.flatMap(d=>d.result.state==="calculated"?[d.result]:[])??[];
  const comparable = calculated.length>0 && new Set(calculated.map(d=>d.quantityUnit)).size===1;
  const safeQuantityBars = calculated.every(d=>
    d.acceptedChartValue !== null &&
    d.planned <= Number.MAX_SAFE_INTEGER &&
    d.shortfall <= Number.MAX_SAFE_INTEGER);
  const scale = Math.max(1,...calculated.flatMap(d=>[
    d.planned,d.acceptedChartValue ?? 0,d.shortfall]));
  return <section aria-label="Historical production report">
    <h2>Historical production — selected machines</h2>
    <p>Planned versus accepted production, not good quantity or OEE Performance. Missing evidence is not zero.</p>
    {!eligible && <p>Select at most 100 machines, 31 days, 300 machine/day combinations and one reporting source per machine.</p>}
    <button className="report-secondary-action" type="button" disabled={!eligible || (!!attempt&&!current)} onClick={()=>setAttempt(n=>n+1)}>
      {attempt?"Refresh historical production":"Load historical production"}</button>
    {eligible&&!!attempt&&!current&&<p role="status">Loading historical production…</p>}
    {current?.error&&<p role="alert">Historical production unavailable: {current.error}</p>}
    {report&&<>
      <p>Roster coverage: {report.coveredDays} of {report.expectedDays} days; qualified production: {report.qualifiedDays} days.</p>
      <p>Machine-day roster coverage: {report.coveredMachineDays} of {report.expectedMachineDays}; unscheduled machine-days: {report.unscheduledMachineDays}.</p>
      <HistoricalProductionSummary total={report.total}/>
      <button className="report-secondary-action" type="button" onClick={()=>downloadProductionCsv(exportProductionCsv(report.daily.map(({day,result})=>({id:day,label:day,result})),"daily",from,through),"production-daily-"+from+"-"+through+".csv")}>Export daily production (CSV)</button>
      <HistoricalProductionQuantityChart daily={report.daily}/>
      <HistoricalProductionAchievementChart daily={report.daily}/>
      <HistoricalOrganizationProduction sources={sources} report={report} from={from} through={through}/>
      {calculated.length>0&&!comparable&&<p>Quantity bars unavailable: daily quantity units differ.</p>}
      {calculated.length>0&&!safeQuantityBars&&<p>Quantity bars unavailable: numeric precision limit. Exact accepted quantities remain visible.</p>}
      <table><caption>Daily planned versus accepted production</caption><thead><tr><th>Day</th><th>Planned</th><th>Accepted</th><th>Shortfall</th><th>Achievement</th></tr></thead>
      <tbody>{report.daily.map(({day,result})=><tr key={day}><td>{formatReportDate(day)}</td>
        {result.state==="calculated"?<>
          <td>{result.planned} {result.quantityUnit}{comparable&&safeQuantityBars&&<meter min={0} max={scale} value={result.planned} aria-label={day+" planned"}/>}</td>
          <td>{result.accepted} {result.quantityUnit}{comparable&&safeQuantityBars&&result.acceptedChartValue!==null&&<meter min={0} max={scale} value={result.acceptedChartValue} aria-label={day+" accepted"}/>}</td>
          <td>{result.shortfall} {result.quantityUnit}{comparable&&safeQuantityBars&&<meter min={0} max={scale} value={result.shortfall} aria-label={day+" shortfall"}/>}</td><td>{result.percent.toFixed(2)}%</td>
        </>:<td colSpan={4}>{productionStatusText(result)}</td>}</tr>)}</tbody></table>
    </>}
  </section>;
}

export function HistoricalProductionSummary({total}:{total:Report["total"]}) {
  const cards = total.state === "calculated" ? [
    ["Planned production", `${total.planned} ${total.quantityUnit}`],
    ["Accepted production", `${total.accepted} ${total.quantityUnit}`],
    ["Production shortfall", `${total.shortfall} ${total.quantityUnit}`],
    ["Target achievement", `${total.percent.toFixed(2)}%`],
  ] : ["Planned production", "Accepted production", "Production shortfall", "Target achievement"]
    .map(label => [label, productionStatusText(total)]);
  return <section aria-label="Production period summary">
    <h3>Period production summary</h3>
    {total.state !== "calculated" && <p>Period totals: {productionStatusText(total)}</p>}
    <div className="range-chart-grid">{cards.map(([label,value]) =>
      <figure key={label} className="range-single-day"><figcaption>{label}</figcaption><strong>{value}</strong></figure>)}</div>
  </section>;
}

export function HistoricalProductionQuantityChart({daily}:{daily:Report["daily"]}) {
  const calculated = daily.flatMap(({result}) => result.state === "calculated" ? [result] : []);
  const comparable = calculated.length > 0 && new Set(calculated.map(r => r.quantityUnit)).size === 1;
  const safe = calculated.every(r => r.acceptedChartValue !== null && r.planned <= Number.MAX_SAFE_INTEGER);
  const scale = Math.max(1, ...calculated.flatMap(r => [r.planned, r.acceptedChartValue ?? 0]));
  return <section aria-label="Daily production quantity chart">
    <h3>Daily planned versus accepted quantities</h3>
    {!calculated.length ? <p>No qualified daily quantities available.</p> : !comparable ?
      <p>Quantity chart unavailable: daily quantity units differ.</p> : !safe ?
      <p>Quantity chart unavailable: numeric precision limit.</p> :
      <div className="range-chart-grid">{daily.map(({day,result}) =>
        <figure key={day} className="range-single-day"><figcaption>{formatReportDate(day)}</figcaption>
          {result.state === "calculated" && result.acceptedChartValue !== null ? <>
            <div>Planned: {result.planned} {result.quantityUnit}</div>
            <progress max={scale} value={result.planned} aria-label={day+" chart planned"}/>
            <div>Accepted: {result.accepted} {result.quantityUnit}</div>
            <progress max={scale} value={result.acceptedChartValue} aria-label={day+" chart accepted"}/>
          </> : result.state !== "calculated" ? <p>{productionStatusText(result)}</p> : null}
        </figure>)}</div>}
  </section>;
}

export function HistoricalProductionAchievementChart({daily}:{daily:Report["daily"]}) {
  const calculated = daily.flatMap(d=>d.result.state==="calculated"?[d.result]:[]);
  return <section aria-label="Historical production achievement chart">
        <h3>Daily production achievement</h3>
        <p>Accepted quantity divided by planned quantity. 100% represents target attainment; over-target results are not capped.</p>
        <ul>{daily.map(({day,result})=><li key={day}>
          <span>{formatReportDate(day)}: {result.state==="calculated"?result.percent.toFixed(2)+"%":productionStatusText(result)}</span>
          {result.state==="calculated"&&<div><meter min={0} max={Math.max(100,...calculated.map(d=>d.percent))} value={result.percent} aria-label={day+" achievement"}/></div>}
        </li>)}</ul>
      </section>;
}

const organizationLevels = {productionLineId:"lineName",departmentId:"departmentName",siteId:"siteName",companyId:"companyName"} as const;
type GroupLevel = "machine" | keyof typeof organizationLevels;
export function HistoricalOrganizationProduction({sources,report,from,through}:{
  sources:readonly DashboardRuntimeSource[]; report:Report; from:string; through:string;
}) {
  const [level,setLevel] = useState<GroupLevel>("machine");
  const groups = new Map<string,{label:string;machines:string[]}>();
  const eligible = level==="machine" || sources.every(s=>!!s.organization);
  if(eligible) for(const source of sources) {
    const id = level==="machine"?source.machineId.toLowerCase():source.organization![level];
    const label = level==="machine"?source.displayName:source.organization![organizationLevels[level]];
    const group = groups.get(id) ?? {label,machines:[]};
    group.machines.push(source.machineId.toLowerCase());
    groups.set(id,group);
  }
  const results = [...groups].map(([id,group])=>({id,label:group.label,
    result:readOrganizationProduction(
      report,group.machines,selectedDays(from,through))}));
  const scale = Math.max(100,...results.flatMap(r=>r.result.state==="calculated"?[r.result.percent]:[]));
  const qualified = results.flatMap(r=>r.result.state==="calculated"?[r.result]:[]);
  const comparable = qualified.length>0 && new Set(qualified.map(r=>r.quantityUnit)).size===1;
  const safeShortfallBars = qualified.every(r=>
    r.shortfall <= Number.MAX_SAFE_INTEGER);
  const shortfallScale = Math.max(1,...qualified.map(r=>r.shortfall));
  return <section aria-label="Historical organization production comparison">
    <h3>Production achievement by equipment and organization</h3>
    <p>Selected machines grouped by current assignments, not historical membership or complete organization inventory.</p>
    <label>Production comparison level <select value={level} onChange={e=>setLevel(e.target.value as GroupLevel)}>
      <option value="machine">Machines</option><option value="productionLineId">Current production lines</option>
      <option value="departmentId">Current departments</option><option value="siteId">Current plants</option><option value="companyId">Current companies</option>
    </select></label>
    {!eligible&&<p>Organization metadata is required for every selected machine.</p>}
    {results.length>0&&<button className="report-secondary-action" type="button" onClick={()=>downloadProductionCsv(exportProductionCsv(results,level,from,through),"production-"+level+"-"+from+"-"+through+".csv")}>Export selected production comparison (CSV)</button>}
    <section aria-label="Production shortfall comparison">
      <h4>Production target shortfall</h4>
      <p>Accepted quantity shortfall against planned quantity; not scrap or downtime. Missing evidence is not zero.</p>
      {qualified.length>0&&!comparable&&<p>Shortfall bars unavailable: quantity units differ.</p>}
        {qualified.length>0&&!safeShortfallBars&&<p>Shortfall bars unavailable: numeric precision limit.</p>}
      <ul>{results.map(({id,label,result})=><li key={id}>
        <span>{label} · {id}: {result.state==="calculated"?result.shortfall+" "+result.quantityUnit:productionStatusText(result)}</span>
        {comparable&&safeShortfallBars&&result.state==="calculated"&&<div><meter min={0} max={shortfallScale} value={result.shortfall} aria-label={label+" shortfall"}/></div>}
      </li>)}</ul>
    </section>
    <table><caption>Selected production achievement</caption><thead><tr><th>Equipment</th><th>Planned</th><th>Accepted</th><th>Shortfall</th><th>Achievement</th></tr></thead>
      <tbody>{results.map(({id,label,result})=><tr key={id}><td>{label} · {id}</td>{result.state==="calculated"?<>
        <td>{result.planned} {result.quantityUnit}</td><td>{result.accepted} {result.quantityUnit}</td><td>{result.shortfall} {result.quantityUnit}</td>
        <td>{result.percent.toFixed(2)}%<meter min={0} max={scale} value={result.percent} aria-label={label+" achievement"}/></td>
      </>:<td colSpan={4}>{productionStatusText(result)}</td>}</tr>)}</tbody>
    </table>
  </section>;
}
