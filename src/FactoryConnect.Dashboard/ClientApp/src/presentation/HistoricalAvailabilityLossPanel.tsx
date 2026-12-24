import { useReportAutoLoad, type ReportAutoLoad } from "./use-report-auto-load.ts";
import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Level = "machines" | "lines" | "factories";
type Report = {siteId:string; machineId:string|null; productionLineId:string|null; from:string; through:string;
  expectedOccurrences:number; qualifiedOccurrences:number; plannedSeconds:number|null;
  runningSeconds:number|null; nonRunningPlannedSeconds:number|null; lossRatio:number|null;
  durationUnit:string; scope:string};
const key = (site:string,id:string|null) => JSON.stringify([site,id]);
const fields = ["plannedSeconds","runningSeconds","nonRunningPlannedSeconds","lossRatio"] as const;
export function HistoricalAvailabilityLossPanel({rows,from,through,autoStart,onAutoSettled}: {rows:readonly RangeRow[];from:string;through:string} & ReportAutoLoad) {
  const [level,setLevel] = useState<Level>("machines");
  const [attempt,setAttempt] = useState(0);
  const [page,setPage] = useState(0);
  const [state,setState] = useState<{attempt:number;level:Level;reports?:Report[];error?:string}>();
  const machines = new Map(rows.map(r=>[key(r.source.siteId,r.source.machineId.toLowerCase()),r.source.displayName]));
  const sites = new Set(rows.map(r=>r.source.siteId));
  const eligible = rows.length>0 && rows.length<=3100 && selectedDays(from,through).length<=31 && machines.size<=100;
  const identity = (r:Report)=>key(r.siteId,level==="machines"?r.machineId?.toLowerCase()??null:level==="lines"?r.productionLineId:null);
  useEffect(()=>{
    if(!attempt||!eligible) return;
    const controller=new AbortController();
    void (async()=>{
      try {
        const response=await fetch("/api/reporting/v1/operational-metrics/historical-"+level+"-availability-loss/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:rows.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        const reports:Report[]=await response.json();
        if(!Array.isArray(reports)||!reports.length||new Set(reports.map(identity)).size!==reports.length||
          (level==="machines"&&reports.length!==machines.size)||(level==="factories"&&reports.length!==sites.size)||
          reports.some(r=>{
            if(!sites.has(r.siteId)||r.scope!=="selected-machines"||r.durationUnit!=="machine-seconds"||
              (level==="machines"?typeof r.machineId!=="string"||!machines.has(identity(r))||r.productionLineId!==null:
                level==="lines"?r.machineId!==null||typeof r.productionLineId!=="string"||!r.productionLineId:
                r.machineId!==null||r.productionLineId!==null)||
              (level==="lines"?r.from<from||r.through>through||r.from>r.through:r.from!==from||r.through!==through)||
              !Number.isSafeInteger(r.expectedOccurrences)||r.expectedOccurrences<=0||
              !Number.isSafeInteger(r.qualifiedOccurrences)||r.qualifiedOccurrences<0||r.qualifiedOccurrences>r.expectedOccurrences||
              fields.some(f=>r[f]!==null&&(typeof r[f]!=="number"||!Number.isFinite(r[f])||r[f]!<0))) return true;
            if(r.qualifiedOccurrences!==r.expectedOccurrences) return fields.some(f=>r[f]!==null);
            const {plannedSeconds:p,runningSeconds:a,nonRunningPlannedSeconds:l,lossRatio:q}=r;
            if(p===null||a===null||l===null||a>p||Math.abs(p-a-l)>1e-6) return true;
            return p===0?q!==null:q===null||q>1||Math.abs(q-l/p)>1e-8;
          })) throw new Error("Availability loss response does not match selection or evidence");
        if(!controller.signal.aborted) setState({attempt,level,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({attempt,level,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[attempt,level,eligible,rows,from,through]);
  const current=state?.attempt===attempt&&state.level===level?state:undefined;
  useReportAutoLoad(autoStart, eligible, attempt, !!current, () => setAttempt(n => n + 1), onAutoSettled);
  const reports=current?.reports??[];
  const hours=(v:number|null)=>v===null?"Unavailable":(v/3600).toFixed(2);
  const ratio=(v:number|null)=>v===null?"Unavailable":(v*100).toFixed(2)+"%";
  return <section aria-label="Historical availability loss">
    <h2>Availability loss — selected machine-hours</h2>
    <p>Non-running planned time is not classified downtime. Factory totals cover selected machines only. Line dates reflect roster membership.</p>
    <label>Loss reporting level <select disabled={!!autoStart && !!attempt && !current} value={level} onChange={e=>{setLevel(e.target.value as Level);setAttempt(0);setState(undefined);setPage(0);}}>
      <option value="machines">Machine</option><option value="lines">Production line</option><option value="factories">Factory</option>
    </select></label>
    {!eligible&&<p>Select at most 31 days and 100 machines.</p>}
    <button type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh availability loss":"Load availability loss"}</button>
    {!!attempt&&!current&&<p role="status">Loading availability loss…</p>}
    {current?.error&&<p role="alert">Availability loss unavailable: {current.error}</p>}
    {reports.length>0&&<>
      <div className="report-table-scroll"><table><caption>Availability loss comparison (machine-hours)</caption>
      <thead><tr><th>Group</th><th>Period</th><th>Coverage</th><th>Planned</th><th>Running</th><th>Non-running planned</th><th>Loss %</th></tr></thead>
      <tbody>{reports.slice(page*10,(page+1)*10).map(r=><tr key={identity(r)}>
        <td>{level==="machines"?machines.get(identity(r)):level==="lines"?r.productionLineId:"Selected factory machines"} · {r.siteId}</td>
        <td>{r.from} – {r.through}</td><td>{r.qualifiedOccurrences}/{r.expectedOccurrences}</td>
        <td>{hours(r.plannedSeconds)}</td><td>{hours(r.runningSeconds)}</td><td>{hours(r.nonRunningPlannedSeconds)}</td>
        <td>{ratio(r.lossRatio)}{r.lossRatio!==null&&<meter min={0} max={1} value={r.lossRatio} aria-label="Availability loss ratio"/>}</td>
      </tr>)}</tbody></table></div>
      <p>Page {page+1} of {Math.ceil(reports.length/10)}</p>
      <button type="button" disabled={page===0} onClick={()=>setPage(n=>n-1)}>Previous loss page</button>
      <button type="button" disabled={(page+1)*10>=reports.length} onClick={()=>setPage(n=>n+1)}>Next loss page</button>
    </>}
  </section>;
}
