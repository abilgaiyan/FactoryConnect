import { ReportPagination } from "./ReportPagination.tsx";
import { useReportAutoLoad, type ReportAutoLoad } from "./use-report-auto-load.ts";
import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Level = "machines" | "lines" | "factories";
import { exportDowntimeCsv, type DowntimeReport as Report } from "../application/downtime-csv-export.ts";
const key = (site:string,id:string|null) => JSON.stringify([site,id]);
export function HistoricalDowntimePanel({rows,from,through,autoStart,onAutoSettled}: {rows:readonly RangeRow[];from:string;through:string} & ReportAutoLoad) {
  const [level,setLevel] = useState<Level>("machines");
  const [daily,setDaily] = useState(false);
  const [attempt,setAttempt] = useState(0);
  const [page,setPage] = useState(0);
  const [state,setState] = useState<{attempt:number;level:Level;rows:readonly RangeRow[];from:string;through:string;daily:boolean;reports?:Report[];error?:string}>();
  const machines = new Map(rows.map(r=>[key(r.source.siteId,r.source.machineId.toLowerCase()),r.source.displayName]));
  const sites = new Set(rows.map(r=>r.source.siteId));
  const eligible = rows.length>0 && rows.length<=3100 && selectedDays(from,through).length<=31 && machines.size<=100;
  const identity = (r:Report)=>key(r.siteId,level==="machines"?r.machineId?.toLowerCase()??null:level==="lines"?r.productionLineId:null);
  useEffect(()=>{
    if(!attempt||!eligible) return;
    setPage(0);
    const controller=new AbortController();
    void (async()=>{
      try {
        const reports:Report[]=[];
        const batches=daily?selectedDays(from,through).map(day=>rows.filter(r=>r.day===day)):[rows];
        for(const batch of batches){
        if(controller.signal.aborted) return;
        const start=daily?batch[0]?.day??"":from;
        const end=daily?start:through;
        if(!batch.length) throw new Error("Missing daily selection");
        const response=await fetch("/api/reporting/v1/operational-metrics/historical-"+level+"-downtime/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:batch.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        const received:Report[]=await response.json();
        if(!Array.isArray(received)||!received.length||new Set(received.map(identity)).size!==received.length||
          (level==="machines"&&received.length!==machines.size)||(level==="factories"&&received.length!==sites.size)||
          received.some(r=>{
            if(!sites.has(r.siteId)||r.scope!=="selected-machines"||r.unit!=="machine-seconds"||
              (level==="machines"?typeof r.machineId!=="string"||!machines.has(identity(r))||r.productionLineId!==null:
                level==="lines"?r.machineId!==null||typeof r.productionLineId!=="string"||!r.productionLineId:
                r.machineId!==null||r.productionLineId!==null)||
              (level==="lines"?r.from<start||r.through>end||r.from>r.through:r.from!==start||r.through!==end)||
              !Number.isSafeInteger(r.expectedOccurrences)||r.expectedOccurrences<=0||
              !Number.isSafeInteger(r.qualifiedOccurrences)||r.qualifiedOccurrences<0||r.qualifiedOccurrences>r.expectedOccurrences) return true;
            if(r.qualifiedOccurrences!==r.expectedOccurrences)
              return r.classified!==null||r.unclassifiedSeconds!==null||r.totalSeconds!==null;
            const valid=(v:unknown):v is number=>typeof v==="number"&&Number.isFinite(v)&&v>=0;
            if(!Array.isArray(r.classified)||!valid(r.unclassifiedSeconds)||!valid(r.totalSeconds)||
              r.classified.some(x=>!x||typeof x.reasonCode!=="string"||!x.reasonCode.trim()||!valid(x.seconds))||
              new Set(r.classified.map(x=>x.reasonCode)).size!==r.classified.length) return true;
            return Math.abs(r.classified.reduce((sum,x)=>sum+x.seconds,0)+r.unclassifiedSeconds-r.totalSeconds)>1e-6;
          })) throw new Error("Downtime response does not match selection or evidence");
        reports.push(...received);
        }
        if(!controller.signal.aborted) setState({attempt,level,rows,from,through,daily,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({attempt,level,rows,from,through,daily,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[attempt,level,eligible,rows,from,through,daily]);
  const current=eligible&&state?.attempt===attempt&&state.level===level&&state.rows===rows&&state.from===from&&state.through===through&&state.daily===daily?state:undefined;
  useReportAutoLoad(autoStart, eligible, attempt, !!current, () => setAttempt(n => n + 1), onAutoSettled);
  const reports=current?.reports??[];
  const lossScale=Math.max(1,...reports.map(r=>r.totalSeconds??0));
  const hours=(v:number|null)=>v===null?"Unavailable":(v/3600).toFixed(2);
  return <section aria-label="Historical downtime Pareto">
    <h2>Downtime Pareto — selected machine-hours</h2>
    <p>Approved reasons are current; historical loss durations follow published evidence. Unclassified loss is shown separately. Factory totals cover selected machines only.</p>
    <label>Downtime reporting level <select disabled={!!autoStart && !!attempt && !current} value={level} onChange={e=>{setLevel(e.target.value as Level);setAttempt(0);setState(undefined);setPage(0);}}>
      <option value="machines">Machine</option><option value="lines">Production line</option><option value="factories">Factory</option>
    </select></label>
    <label>Period detail <select disabled={!!autoStart && !!attempt && !current} value={daily?"daily":"total"} onChange={e=>{setDaily(e.target.value==="daily");setAttempt(0);setState(undefined);setPage(0);}}><option value="total">Selected period</option><option value="daily">Daily trend</option></select></label>
    {!eligible&&<p>Select at most 31 days and 100 machines.</p>}
    <button className="report-secondary-action" type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh downtime":"Load downtime"}</button>
    {reports.length>0&&<button className="report-secondary-action" type="button" onClick={()=>{
      const url=URL.createObjectURL(new Blob([exportDowntimeCsv(reports,level,daily?"daily":"period")],{type:"text/csv;charset=utf-8"}));
      const link=document.createElement("a");
      link.href=url;link.download="downtime-"+level+"-"+from+"-"+through+".csv";
      document.body.appendChild(link);
      try{link.click();}finally{link.remove();setTimeout(()=>URL.revokeObjectURL(url),0);}
    }}>Export all downtime rows (CSV)</button>}
    {!!attempt&&eligible&&!current&&<p role="status">Loading downtime…</p>}
    {current?.error&&<p role="alert">Downtime unavailable: {current.error}</p>}
    {reports.length>0&&<div className="range-chart-grid" aria-label="Downtime reporting coverage">
      {([["Group/period results",reports.length],["Results with downtime",reports.filter(r=>r.totalSeconds!==null).length],["Unavailable results",reports.filter(r=>r.totalSeconds===null).length]] as const).map(([label,value])=><figure key={label} className="range-single-day"><figcaption>{label}</figcaption><strong>{value}</strong></figure>)}
    </div>}
    {daily&&reports.length>0&&<div className="report-table-scroll"><table>
      <caption>Daily downtime trend (machine-hours; missing evidence is not zero)</caption>
      <thead><tr><th>Day</th><th>Group</th><th>Coverage</th><th>Total</th><th>Classified</th><th>Unclassified</th></tr></thead>
      <tbody>{reports.slice(page*10,(page+1)*10).map(r=><tr key={JSON.stringify([identity(r),r.from])}>
        <td>{r.from}</td><td>{level==="machines"?machines.get(identity(r)):level==="lines"?r.productionLineId:"Selected factory machines"} · {r.siteId}</td>
        <td>{r.qualifiedOccurrences}/{r.expectedOccurrences}</td>
        <td>{hours(r.totalSeconds)}{r.totalSeconds!==null&&<meter min={0} max={Math.max(1,...reports.map(x=>x.totalSeconds??0))} value={r.totalSeconds} aria-label="Daily downtime relative to maximum"/>}</td>
        <td>{hours(r.classified===null?null:r.classified.reduce((sum,x)=>sum+x.seconds,0))}</td><td>{hours(r.unclassifiedSeconds)}</td>
      </tr>)}</tbody></table></div>}
    {!daily&&reports.length>0&&<section aria-label="Downtime loss comparison">
      <h3>Total downtime comparison</h3>
      <p>Shared scale: 0 to {hours(lossScale)} machine-hours. Missing evidence is not zero.</p>
      <ul className="range-chart-grid">{reports.slice(page*10,(page+1)*10).map(r=><li className="range-single-day" key={identity(r)}>
        <span>{level==="machines"?machines.get(identity(r)):level==="lines"?r.productionLineId:"Selected factory machines"} · {r.siteId}: {hours(r.totalSeconds)}{r.totalSeconds!==null?" h":""}</span>
        {r.totalSeconds!==null&&<div><meter min={0} max={lossScale} value={r.totalSeconds} aria-label="Total downtime on shared scale"/></div>}
        <small> Qualified shifts: {r.qualifiedOccurrences}/{r.expectedOccurrences}</small>
      </li>)}</ul>
    </section>}
    {!daily&&reports.slice(page*10,(page+1)*10).map(r=>{
      const reasons=[...(r.classified??[])].sort((a,b)=>b.seconds-a.seconds||a.reasonCode.localeCompare(b.reasonCode));
      const classified=reasons.reduce((sum,x)=>sum+x.seconds,0);
      let cumulative=0;
      return <section key={identity(r)}>
        <h3>{level==="machines"?machines.get(identity(r)):level==="lines"?r.productionLineId:"Selected factory machines"} · {r.siteId}</h3>
        <p>{r.from} – {r.through}; qualified shifts {r.qualifiedOccurrences}/{r.expectedOccurrences}</p>
        {r.totalSeconds===null?<p>Downtime unavailable — incomplete evidence.</p>:<>
          <p>Total: {hours(r.totalSeconds)} h · Classified: {hours(classified)} h · Unclassified: {hours(r.unclassifiedSeconds)} h</p>
          {r.totalSeconds===0?<p>No planned downtime loss.</p>:<div className="report-table-scroll"><table>
            <caption>Reason Pareto — cumulative share of total downtime</caption>
            <thead><tr><th>Reason</th><th>Machine-hours</th><th>Share</th><th>Cumulative share</th></tr></thead>
            <tbody>{reasons.map(x=>{
              cumulative+=x.seconds;
              const share=x.seconds/r.totalSeconds!;
              return <tr key={x.reasonCode}><td>{x.reasonCode}</td><td>{hours(x.seconds)}</td>
                <td>{(share*100).toFixed(2)}% <meter min={0} max={1} value={share} aria-label="Reason share"/></td>
                <td>{(cumulative/r.totalSeconds!*100).toFixed(2)}%</td></tr>;
            })}<tr><td>Unclassified</td><td>{hours(r.unclassifiedSeconds)}</td><td>{((r.unclassifiedSeconds??0)/r.totalSeconds*100).toFixed(2)}%</td><td>100%</td></tr></tbody>
          </table></div>}
        </>}
      </section>;
    })}
    {reports.length>0&&<><ReportPagination page={page} pageSize={10} total={reports.length} name="downtime" onPage={setPage}/></>}
  </section>;
}
