import { ReportPagination } from "./ReportPagination.tsx";
import { useReportAutoLoad, type ReportAutoLoad } from "./use-report-auto-load.ts";
import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Report = {siteId:string; machineId:string; from:string; through:string;
  expectedOccurrences:number; qualifiedOccurrences:number; quantityUnit:string; scope:string;
  totalQuantity:number|null; goodQuantity:number|null; rejectedQuantity:number|null;
  quality:number|null; rejectionRate:number|null};
export function exportQualityCsv(reports:readonly Report[]):string {
  const cell=(value:string|number|null)=>{
    const raw=value===null?"":String(value);
    const safe=typeof value==="string"&&/^[\s\uFEFF]*[=+@\-]|^[\t\r\n]/.test(raw)?"'"+raw:raw;
    return '"'+safe.replace(/"/g,'""')+'"';
  };
  const lines=[["Site","Machine ID","From","Through","Scope","Unit","Expected shifts","Qualified shifts","Status","Total operations","Good operations","Non-good operations","Quality ratio","Rejection ratio"].map(cell).join(",")];
  for(const r of reports) lines.push([r.siteId,r.machineId,r.from,r.through,r.scope,r.quantityUnit,r.expectedOccurrences,r.qualifiedOccurrences,r.totalQuantity===null?"unavailable":"qualified",r.totalQuantity,r.goodQuantity,r.rejectedQuantity,r.quality,r.rejectionRate].map(cell).join(","));
  return "\uFEFF"+lines.join("\r\n")+"\r\n";
}
const identity = (site:string,machine:string) => JSON.stringify([site,machine.toLowerCase()]);
const fields = ["totalQuantity","goodQuantity","rejectedQuantity","quality","rejectionRate"] as const;
export function HistoricalQualityPanel({rows,from,through,autoStart,onAutoSettled}: {rows:readonly RangeRow[];from:string;through:string} & ReportAutoLoad) {
  const [attempt,setAttempt] = useState(0);
  const [page,setPage] = useState(0);
  const [metric,setMetric] = useState<"quality"|"rejectionRate"|"rejectedQuantity">("rejectionRate");
  const [state,setState] = useState<{attempt:number;rows:readonly RangeRow[];from:string;through:string;reports?:Report[];error?:string}>();
  const machines = new Map(rows.map(r=>[identity(r.source.siteId,r.source.machineId),r.source.displayName]));
  const eligible = rows.length>0 && rows.length<=3100 && selectedDays(from,through).length<=31 &&
    machines.size<=100;
  useEffect(()=>{
    if(!attempt||!eligible) return;
    const controller=new AbortController();
    void (async()=>{
      try {
        const response=await fetch("/api/reporting/v1/operational-metrics/historical-machine-quality/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:rows.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        const reports:Report[]=await response.json();
        if(!Array.isArray(reports)||reports.length!==machines.size||
          new Set(reports.map(r=>identity(r.siteId,r.machineId))).size!==machines.size||
          reports.some(r=>{
            if(!machines.has(identity(r.siteId,r.machineId))||r.from!==from||r.through!==through||
              r.scope!=="machine-operation-counts"||r.quantityUnit!=="count"||
              !Number.isSafeInteger(r.expectedOccurrences)||r.expectedOccurrences<=0||
              !Number.isSafeInteger(r.qualifiedOccurrences)||r.qualifiedOccurrences<0||r.qualifiedOccurrences>r.expectedOccurrences||
              fields.some(f=>r[f]!==null&&(typeof r[f]!=="number"||!Number.isFinite(r[f])||r[f]!<0))) return true;
            if(r.qualifiedOccurrences!==r.expectedOccurrences) return fields.some(f=>r[f]!==null);
            const {totalQuantity:t,goodQuantity:g,rejectedQuantity:b,quality:q,rejectionRate:j}=r;
            if(t===null||g===null||b===null||Math.abs(t-g-b)>1e-8) return true;
            if(t===0) return g!==0||b!==0||q!==null||j!==null;
            return q===null||j===null||q>1||j>1||Math.abs(q-g/t)>1e-8||Math.abs(j-b/t)>1e-8;
          })) throw new Error("Quality response does not match selection or qualified quantities");
        if(!controller.signal.aborted) setState({attempt,rows,from,through,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({attempt,rows,from,through,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[attempt,eligible,rows,from,through]);
  const current=eligible&&state?.attempt===attempt&&state.rows===rows&&state.from===from&&state.through===through?state:undefined;
  useReportAutoLoad(autoStart, eligible, attempt, !!current, () => setAttempt(n => n + 1), onAutoSettled);
  const reports=current?.reports??[];
  const currentPage=Math.min(page,Math.max(0,Math.ceil(reports.length/10)-1));
  const count=(v:number|null)=>v===null?"Unavailable":v.toLocaleString(undefined,{maximumFractionDigits:8});
  const ratio=(v:number|null)=>v===null?"Unavailable":(v*100).toFixed(2)+"%";
  const qualified=reports.filter(r=>r.qualifiedOccurrences===r.expectedOccurrences).length;
  const rateAvailable=reports.filter(r=>r.quality!==null).length;
  const scale=metric==="rejectedQuantity"?Math.max(1,...reports.map(r=>r.rejectedQuantity??0)):1;
  return <section aria-label="Historical machine quality">
    <h2>Quality and rejection — machine operation counts</h2>
    <p>Non-good quantity is total minus good quantity, not necessarily scrap. Counts are not unique finished parts and are not summed across machines.</p>
    {!eligible&&<p>Select at most 31 days and 100 machines.</p>}
    <button className="report-secondary-action" type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh quality report":"Load quality report"}</button>
    {eligible&&!!attempt&&!current&&<p role="status">Loading quality report…</p>}
    {current?.error&&<p role="alert">Quality report unavailable: {current.error}</p>}
    {reports.length>0&&<button className="report-secondary-action" type="button" onClick={()=>{
      const url=URL.createObjectURL(new Blob([exportQualityCsv(reports)],{type:"text/csv;charset=utf-8"}));
      const link=document.createElement("a");
      link.href=url;link.download="quality-"+from+"-"+through+".csv";
      document.body.appendChild(link);
      try{link.click();}finally{link.remove();setTimeout(()=>URL.revokeObjectURL(url),0);}
    }}>Export all quality rows (CSV)</button>}
    {reports.length>0&&<>
      <div className="range-chart-grid" aria-label="Quality reporting coverage">
        {([ ["Machine/site results",reports.length], ["Fully qualified results",qualified], ["Results with quality rate",rateAvailable], ["Incomplete evidence",reports.length-qualified] ] as const).map(([label,value])=>
          <figure key={label} className="range-single-day"><figcaption>{label}</figcaption><strong>{value}</strong></figure>)}
      </div>
      <section aria-label="Historical quality comparison chart">
        <h3>Comparative quality and rejection</h3>
        <label>Quality comparison metric <select value={metric} onChange={e=>setMetric(e.target.value as typeof metric)}>
          <option value="rejectionRate">Rejection rate</option><option value="quality">Quality rate</option><option value="rejectedQuantity">Non-good operation count</option>
        </select></label>
        <p>Shared scale: {metric==="rejectedQuantity"?count(scale)+" operations":"100%"}. Missing evidence is not zero. Non-good operations are not necessarily scrap.</p>
        <div className="range-chart-grid">{reports.slice(currentPage*10,(currentPage+1)*10).map(r=>{
          const value=r[metric];
          const label=machines.get(identity(r.siteId,r.machineId))+" · "+r.siteId;
          return <figure className="range-single-day" key={identity(r.siteId,r.machineId)}>
            <figcaption>{label}</figcaption><strong>{metric==="rejectedQuantity"?count(value):ratio(value)}</strong>
            {value!==null&&<div><meter min={0} max={scale} value={value} aria-label={label+" "+metric}/></div>}
            <small>Qualified shifts: {r.qualifiedOccurrences}/{r.expectedOccurrences}</small>
          </figure>;
        })}</div>
      </section>
      <div className="report-table-scroll"><table><caption>Machine quality comparison</caption>
      <thead><tr><th>Machine</th><th>Coverage</th><th>Total</th><th>Good</th><th>Non-good</th><th>Quality</th><th>Rejection</th></tr></thead>
      <tbody>{reports.slice(currentPage*10,(currentPage+1)*10).map(r=><tr key={identity(r.siteId,r.machineId)}>
        <td>{machines.get(identity(r.siteId,r.machineId))} · {r.siteId}</td><td>{r.qualifiedOccurrences}/{r.expectedOccurrences}</td>
        <td>{count(r.totalQuantity)}</td><td>{count(r.goodQuantity)}</td><td>{count(r.rejectedQuantity)}</td>
        <td>{ratio(r.quality)}{r.quality!==null&&<meter min={0} max={1} value={r.quality} aria-label="Quality"/>}</td>
        <td>{ratio(r.rejectionRate)}{r.rejectionRate!==null&&<meter min={0} max={1} value={r.rejectionRate} aria-label="Rejection rate"/>}</td>
      </tr>)}</tbody></table></div>
      <ReportPagination page={currentPage} pageSize={10} total={reports.length} name="quality" onPage={setPage}/>
    </>}
  </section>;
}
