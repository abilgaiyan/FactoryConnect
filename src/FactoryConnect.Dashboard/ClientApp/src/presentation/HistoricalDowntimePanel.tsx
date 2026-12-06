import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Level = "machines" | "lines" | "factories";
type Reason = {reasonCode:string;seconds:number};
type Report = {siteId:string;machineId:string|null;productionLineId:string|null;from:string;through:string;
  expectedOccurrences:number;qualifiedOccurrences:number;classified:Reason[]|null;
  unclassifiedSeconds:number|null;totalSeconds:number|null;unit:string;scope:string};
const key = (site:string,id:string|null) => JSON.stringify([site,id]);
export function HistoricalDowntimePanel({rows,from,through}: {rows:readonly RangeRow[];from:string;through:string}) {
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
        const response=await fetch("/api/reporting/v1/operational-metrics/historical-"+level+"-downtime/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:rows.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        const reports:Report[]=await response.json();
        if(!Array.isArray(reports)||!reports.length||new Set(reports.map(identity)).size!==reports.length||
          (level==="machines"&&reports.length!==machines.size)||(level==="factories"&&reports.length!==sites.size)||
          reports.some(r=>{
            if(!sites.has(r.siteId)||r.scope!=="selected-machines"||r.unit!=="machine-seconds"||
              (level==="machines"?typeof r.machineId!=="string"||!machines.has(identity(r))||r.productionLineId!==null:
                level==="lines"?r.machineId!==null||typeof r.productionLineId!=="string"||!r.productionLineId:
                r.machineId!==null||r.productionLineId!==null)||
              (level==="lines"?r.from<from||r.through>through||r.from>r.through:r.from!==from||r.through!==through)||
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
        if(!controller.signal.aborted) setState({attempt,level,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({attempt,level,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[attempt,level,eligible,rows,from,through]);
  const current=state?.attempt===attempt&&state.level===level?state:undefined;
  const reports=current?.reports??[];
  const hours=(v:number|null)=>v===null?"Unavailable":(v/3600).toFixed(2);
  return <section aria-label="Historical downtime Pareto">
    <h2>Downtime Pareto — selected machine-hours</h2>
    <p>Approved reasons are current; historical loss durations follow published evidence. Unclassified loss is shown separately. Factory totals cover selected machines only.</p>
    <label>Downtime reporting level <select value={level} onChange={e=>{setLevel(e.target.value as Level);setAttempt(0);setState(undefined);setPage(0);}}>
      <option value="machines">Machine</option><option value="lines">Production line</option><option value="factories">Factory</option>
    </select></label>
    {!eligible&&<p>Select at most 31 days and 100 machines.</p>}
    <button type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh downtime":"Load downtime"}</button>
    {!!attempt&&!current&&<p role="status">Loading downtime…</p>}
    {current?.error&&<p role="alert">Downtime unavailable: {current.error}</p>}
    {reports.slice(page*10,(page+1)*10).map(r=>{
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
    {reports.length>0&&<><p>Page {page+1} of {Math.ceil(reports.length/10)}</p>
      <button type="button" disabled={page===0} onClick={()=>setPage(n=>n-1)}>Previous downtime page</button>
      <button type="button" disabled={(page+1)*10>=reports.length} onClick={()=>setPage(n=>n+1)}>Next downtime page</button></>}
  </section>;
}
