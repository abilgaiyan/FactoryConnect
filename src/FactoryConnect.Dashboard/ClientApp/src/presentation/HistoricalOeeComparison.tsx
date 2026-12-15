import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Level = "machines" | "lines";
type Report = {siteId:string; machineId?:string; productionLineId?:string; from:string; through:string;
  expectedOccurrences:number; qualifiedOccurrences:number; scope:string;
  availability:number|null; performance:number|null; quality:number|null; oee:number|null};
const metrics = ["availability","performance","quality","oee"] as const;
export function HistoricalOeeComparison({rows,from,through}: {rows:readonly RangeRow[];from:string;through:string}) {
  const [level,setLevel] = useState<Level>("machines");
  const [attempt,setAttempt] = useState(0);
  const [page,setPage] = useState(0);
  const [chartMetric,setChartMetric] = useState<(typeof metrics)[number]>("oee");
  const [state,setState] = useState<{key:string;reports?:Report[];error?:string}>();
  const key = JSON.stringify([level,attempt,from,through,rows.map(r=>[r.source.machineId,r.source.processorId,r.source.siteId,r.day])]);
  const machines = new Map(rows.map(r=>[JSON.stringify([r.source.siteId,r.source.machineId.toLowerCase()]),r.source.displayName]));
  const eligible = rows.length>0 && rows.length<=3100 && selectedDays(from,through).length<=31 &&
    new Set(rows.map(r=>r.source.machineId.toLowerCase())).size<=100;
  useEffect(()=>{
    if (!attempt || !eligible) return;
    const controller = new AbortController();
    void (async()=>{
      try {
        const response = await fetch("/api/reporting/v1/operational-metrics/historical-"+level+"/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:rows.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        const reports:Report[] = await response.json();
        const sites = new Set(rows.map(r=>r.source.siteId));
        const id = (r:Report)=>JSON.stringify([r.siteId,level==="machines"?r.machineId?.toLowerCase():r.productionLineId]);
        if(!Array.isArray(reports)||!reports.length||new Set(reports.map(id)).size!==reports.length||
          (level==="machines"&&reports.length!==machines.size)||
          reports.some(r=>!sites.has(r.siteId)||r.scope!=="selected-machines"||
            (level==="machines"?(!machines.has(id(r))||r.from!==from||r.through!==through):
              (typeof r.productionLineId!=="string"||!r.productionLineId.trim()||!selectedDays(from,through).includes(r.from)||!selectedDays(from,through).includes(r.through)||r.from>r.through))||
            !Number.isSafeInteger(r.expectedOccurrences)||r.expectedOccurrences<=0||
            !Number.isSafeInteger(r.qualifiedOccurrences)||r.qualifiedOccurrences<0||r.qualifiedOccurrences>r.expectedOccurrences||
            metrics.some(m=>r[m]!==null&&(typeof r[m]!=="number"||!Number.isFinite(r[m])||r[m]!<0||(m!=="performance"&&r[m]!>1)))||
            (r.qualifiedOccurrences!==r.expectedOccurrences&&metrics.some(m=>r[m]!==null))))
          throw new Error("Historical comparison does not match selection or coverage");
        if(!controller.signal.aborted) setState({key,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({key,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[key,eligible]);
  const current=state?.key===key?state:undefined;
  const reports=current?.reports??[];
  const size=10;
  const visible = reports.slice(page*size,(page+1)*size);
  const chartMax = Math.max(1,...visible.map(r=>r[chartMetric]??0));
  const equipmentLabel = (r:Report) => (level==="machines"?machines.get(JSON.stringify([r.siteId,r.machineId?.toLowerCase()])):r.productionLineId) + " · " + r.siteId;
  return <section aria-label="Historical OEE comparison">
    <h2>Historical OEE comparison — selected machines</h2>
    <p>Weighted shift evidence. Line dates reflect historical membership, not current machine assignments.</p>
    <label>Comparison level <select value={level} onChange={e=>{setLevel(e.target.value as Level);setAttempt(0);setState(undefined);setPage(0);}}>
      <option value="machines">Machines</option><option value="lines">Production lines</option></select></label>
    {!eligible&&<p>Select at most 31 days and 100 machines.</p>}
    <button type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh comparison":"Load OEE comparison"}</button>
    {!!attempt&&!current&&<p role="status">Loading OEE comparison…</p>}
    {current?.error&&<p role="alert">Comparison unavailable: {current.error}</p>}
    {reports.length>0&&<>
      <section aria-label="Weighted OEE comparison chart">
        <h3>Weighted metric comparison</h3>
        <label>Chart metric <select value={chartMetric} onChange={e=>setChartMetric(e.target.value as (typeof metrics)[number])}>
          <option value="oee">OEE</option><option value="availability">Availability</option>
          <option value="performance">Performance</option><option value="quality">Quality</option>
        </select></label>
        <p>Shared scale: 0% to {(chartMax*100).toFixed(2)}%. Missing evidence is not zero.</p>
        <ul>{visible.map(r=>{
          const value=r[chartMetric];
          const label=equipmentLabel(r);
          return <li key={JSON.stringify([r.siteId,level==="machines"?r.machineId:r.productionLineId])}>
            <span>{label}: {value===null?"Unavailable":(value*100).toFixed(2)+"%"}</span>
            {value!==null&&<div><meter min={0} max={chartMax} value={value} aria-label={label+" "+chartMetric}/></div>}
            <small>Qualified shifts: {r.qualifiedOccurrences}/{r.expectedOccurrences}</small>
          </li>;
        })}</ul>
      </section>
      <table><caption>Weighted OEE comparison</caption><thead><tr><th>Equipment</th><th>Period</th><th>Coverage</th>{metrics.map(m=><th key={m}>{m==="oee"?"OEE":m}</th>)}</tr></thead>
      <tbody>{visible.map(r=>{
        const id=JSON.stringify([r.siteId,level==="machines"?r.machineId?.toLowerCase():r.productionLineId]);
        return <tr key={id}><td>{level==="machines"?machines.get(id):r.productionLineId} · {r.siteId}</td><td>{r.from} — {r.through}</td><td>{r.qualifiedOccurrences}/{r.expectedOccurrences}</td>
          {metrics.map(m=><td key={m}>{r[m]===null?"Unavailable":(r[m]!*100).toFixed(2)+"%"}{r[m]!==null&&<meter min={0} max={Math.max(100,r[m]!*100)} value={r[m]!*100} aria-label={m}/>}</td>)}</tr>;
      })}</tbody></table>
      <p>Page {page+1} of {Math.ceil(reports.length/size)}</p>
      <button type="button" disabled={page===0} onClick={()=>setPage(n=>n-1)}>Previous comparison page</button>
      <button type="button" disabled={(page+1)*size>=reports.length} onClick={()=>setPage(n=>n+1)}>Next comparison page</button>
    </>}
  </section>;
}
