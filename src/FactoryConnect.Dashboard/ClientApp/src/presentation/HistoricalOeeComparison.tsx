import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type OrganizationLevel = "productionLineId" | "departmentId" | "siteId" | "companyId";
type Level = "machines" | "lines" | "days" | OrganizationLevel;
const organizationNames = {productionLineId:"lineName",departmentId:"departmentName",siteId:"siteName",companyId:"companyName"} as const;
const isOrganization = (level:Level): level is OrganizationLevel => level !== "machines" && level !== "lines" && level !== "days";
type Report = {organizationLabel?:string;siteId:string; machineId?:string; productionLineId?:string; from:string; through:string;
  expectedOccurrences:number; qualifiedOccurrences:number; scope:string;
  availability:number|null; performance:number|null; quality:number|null; oee:number|null};
const metrics = ["availability","performance","quality","oee"] as const;
export function exportOeeCsv(reports:readonly Report[],level:Level,label:(r:Report)=>string):string {
  const cell=(value:string|number|null)=>{
    const raw=value===null?"":String(value);
    const safe=typeof value==="string"&&/^[\s\uFEFF]*[=+@\-]|^[\t\r\n]/.test(raw)?"'"+raw:raw;
    return '"'+safe.replace(/"/g,'""')+'"';
  };
  const lines=[["Level","Group ID","Site ID","Label","From","Through","Scope","Expected shifts","Qualified shifts","Coverage status","Availability ratio","Performance ratio","Quality ratio","OEE ratio"].map(cell).join(",")];
  for(const r of reports) lines.push([level,(level==="machines"?r.machineId:r.productionLineId)??null,level==="machines"||level==="lines"?r.siteId:null,label(r),r.from,r.through,r.scope,r.expectedOccurrences,r.qualifiedOccurrences,r.expectedOccurrences===0?"not-scheduled":r.expectedOccurrences===r.qualifiedOccurrences?"complete":"incomplete",...metrics.map(m=>r[m])].map(cell).join(","));
  return "\uFEFF"+lines.join("\r\n")+"\r\n";
}
export function HistoricalOeeComparison({rows,from,through}: {rows:readonly RangeRow[];from:string;through:string}) {
  const [level,setLevel] = useState<Level>("machines");
  const [attempt,setAttempt] = useState(0);
  const [page,setPage] = useState(0);
  const [chartMetric,setChartMetric] = useState<(typeof metrics)[number]>("oee");
  const [state,setState] = useState<{key:string;reports?:Report[];error?:string}>();
  const key = JSON.stringify([level,attempt,from,through,rows.map(r=>[r.source.machineId,r.source.processorId,r.source.siteId,r.day,r.source.organization])]);
  const machines = new Map(rows.map(r=>[JSON.stringify([r.source.siteId,r.source.machineId.toLowerCase()]),r.source.displayName]));
  const organization = isOrganization(level) ? level : undefined;
  const eligible = (!organization || rows.every(r=>!!r.source.organization)) && rows.length>0 && rows.length<=3100 && selectedDays(from,through).length<=31 &&
    new Set(rows.map(r=>r.source.machineId.toLowerCase())).size<=100;
  useEffect(()=>{
    if (!attempt || !eligible) return;
    const controller = new AbortController();
    void (async()=>{
      try {
        const request = async (endpoint:string, selected:readonly RangeRow[]) => {
        const response = await fetch("/api/reporting/v1/operational-metrics/historical-"+endpoint+"/query",{
          method:"POST",headers:{"Content-Type":"application/json"},signal:controller.signal,
          body:JSON.stringify({sources:selected.map(r=>({machineId:r.source.machineId,processorId:r.source.processorId,siteId:r.source.siteId,businessDate:r.day}))})
        });
        if(!response.ok) throw new Error(response.status===409?"Required shift roster coverage unavailable":"Request failed ("+response.status+")");
        return await response.json();
        };
        let reports:Report[];
        if(organization) {
          const groups = new Map<string,{label:string;rows:RangeRow[]}>();
          for(const row of rows) {
            const org = row.source.organization!;
            const id = org[organization];
            const label = org[organizationNames[organization]];
            const group = groups.get(id) ?? {label,rows:[]};
            if(group.label!==label) throw new Error("Conflicting organization names");
            group.rows.push(row);
            groups.set(id,group);
          }
          reports = [];
          for(const [id,group] of groups) {
            if(controller.signal.aborted) return;
            const report = await request("selected",group.rows);
            if(!report || Array.isArray(report) || report.from!==from || report.through!==through)
              throw new Error("Organization comparison does not match selection");
            reports.push({...report,siteId:id,organizationLabel:group.label,productionLineId:id});
          }
         } else if(level==="days") {
          reports=[];
          for(const day of selectedDays(from,through)) {
            if(controller.signal.aborted) return;
            const selected=rows.filter(r=>r.day===day);
            if(!selected.length) throw new Error("Missing daily roster coverage");
            const report=await request("selected",selected);
            if(!report || Array.isArray(report) || report.from!==day || report.through!==day)
              throw new Error("Daily comparison does not match selection");
            reports.push({...report,siteId:day,productionLineId:day,organizationLabel:day});
          }
        } else reports = await request(level,rows);
        const sites = new Set(rows.map(r=>r.source.siteId));
        const id = (r:Report)=>JSON.stringify([r.siteId,level==="machines"?r.machineId?.toLowerCase():r.productionLineId]);
        if(!Array.isArray(reports)||!reports.length||new Set(reports.map(id)).size!==reports.length||
          (level==="machines"&&reports.length!==machines.size)||
          reports.some(r=>(!organization&&level!=="days"&&!sites.has(r.siteId))||r.scope!=="selected-machines"||
            (level==="machines"?(!machines.has(id(r))||r.from!==from||r.through!==through):
              (typeof r.productionLineId!=="string"||!r.productionLineId.trim()||!selectedDays(from,through).includes(r.from)||!selectedDays(from,through).includes(r.through)||r.from>r.through))||
            !Number.isSafeInteger(r.expectedOccurrences)||r.expectedOccurrences<0||
            !Number.isSafeInteger(r.qualifiedOccurrences)||r.qualifiedOccurrences<0||r.qualifiedOccurrences>r.expectedOccurrences||
            metrics.some(m=>r[m]!==null&&(typeof r[m]!=="number"||!Number.isFinite(r[m])||r[m]!<0||(m!=="performance"&&r[m]!>1)))||
            ((r.expectedOccurrences===0||r.qualifiedOccurrences!==r.expectedOccurrences)&&metrics.some(m=>r[m]!==null))))
          throw new Error("Historical comparison does not match selection or coverage");
        if(!controller.signal.aborted) setState({key,reports});
      } catch(error) {
        if(!controller.signal.aborted) setState({key,error:error instanceof Error?error.message:"Request failed"});
      }
    })();
    return ()=>controller.abort();
  },[key,eligible]);
  const current=eligible&&state?.key===key?state:undefined;
  const reports=current?.reports??[];
  const size=10;
  const currentPage = Math.min(page,Math.max(0,Math.ceil(reports.length/size)-1));
  const visible = reports.slice(currentPage*size,(currentPage+1)*size);
  const chartMax = Math.max(1,...reports.map(r=>r[chartMetric]??0));
  const equipmentLabel = (r:Report) => r.organizationLabel ?? (level==="machines"?machines.get(JSON.stringify([r.siteId,r.machineId?.toLowerCase()])):r.productionLineId) + " · " + r.siteId;
  return <section aria-label="Historical OEE comparison">
    <h2>Historical OEE comparison — selected machines</h2>
    <p>Weighted shift evidence. Historical line dates reflect historical membership. Current organization comparisons group selected machines by current assignments, not historical membership or complete organization inventory.</p>
    <label>Comparison level <select value={level} onChange={e=>{setLevel(e.target.value as Level);setAttempt(0);setState(undefined);setPage(0);}}>
      <option value="days">Daily trend</option><option value="machines">Machines</option><option value="lines">Production lines</option><option value="productionLineId">Current production lines</option><option value="departmentId">Current departments</option><option value="siteId">Current plants</option><option value="companyId">Current companies</option></select></label>
    {!eligible&&<p>Select at most 31 days and 100 machines. Current organization comparisons require organization metadata for every selected source.</p>}
    <button type="button" disabled={!eligible||!!attempt&&!current} onClick={()=>{setPage(0);setAttempt(n=>n+1);}}>{attempt?"Refresh comparison":"Load OEE comparison"}</button>
    {eligible&&!!attempt&&!current&&<p role="status">Loading OEE comparison…</p>}
    {current?.error&&<p role="alert">Comparison unavailable: {current.error}</p>}
    {reports.length>0&&<button type="button" onClick={()=>{
      const url=URL.createObjectURL(new Blob([exportOeeCsv(reports,level,equipmentLabel)],{type:"text/csv;charset=utf-8"}));
      const link=document.createElement("a");
      link.href=url;link.download="oee-"+level+"-"+from+"-"+through+".csv";
      document.body.appendChild(link);
      try{link.click();}finally{link.remove();setTimeout(()=>URL.revokeObjectURL(url),0);}
    }}>Export all OEE comparison rows (CSV)</button>}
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
            <span>{label}: {value===null?(r.expectedOccurrences===0?"Not scheduled":"Unavailable"):(value*100).toFixed(2)+"%"}</span>
            {value!==null&&<div><meter min={0} max={chartMax} value={value} aria-label={label+" "+chartMetric}/></div>}
            <small>Qualified shifts: {r.qualifiedOccurrences}/{r.expectedOccurrences}</small>
          </li>;
        })}</ul>
      </section>
      <table><caption>Weighted OEE comparison</caption><thead><tr><th>Equipment</th><th>Period</th><th>Coverage</th>{metrics.map(m=><th key={m}>{m==="oee"?"OEE":m}</th>)}</tr></thead>
      <tbody>{visible.map(r=>{
        const id=JSON.stringify([r.siteId,level==="machines"?r.machineId?.toLowerCase():r.productionLineId]);
        return <tr key={id}><td>{equipmentLabel(r)}</td><td>{r.from} — {r.through}</td><td>{r.qualifiedOccurrences}/{r.expectedOccurrences}</td>
          {metrics.map(m=><td key={m}>{r[m]===null?(r.expectedOccurrences===0?"Not scheduled":"Unavailable"):(r[m]!*100).toFixed(2)+"%"}{r[m]!==null&&<meter min={0} max={Math.max(100,r[m]!*100)} value={r[m]!*100} aria-label={m}/>}</td>)}</tr>;
      })}</tbody></table>
      <p>Page {currentPage+1} of {Math.ceil(reports.length/size)}</p>
      <button type="button" disabled={currentPage===0} onClick={()=>setPage(currentPage-1)}>Previous comparison page</button>
      <button type="button" disabled={(currentPage+1)*size>=reports.length} onClick={()=>setPage(currentPage+1)}>Next comparison page</button>
    </>}
  </section>;
}
