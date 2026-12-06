export type DowntimeReport = {siteId:string;machineId:string|null;productionLineId:string|null;from:string;through:string;
  expectedOccurrences:number;qualifiedOccurrences:number;classified:{reasonCode:string;seconds:number}[]|null;
  unclassifiedSeconds:number|null;totalSeconds:number|null;unit:string;scope:string};

function cell(value:string|number|null):string {
  const raw=value===null?"":String(value);
  const safe=typeof value==="string"&&/^[\s\uFEFF]*[=+@\-]|^[\t\r\n]/.test(raw)?"'"+raw:raw;
  return '"'+safe.replace(/"/g,'""')+'"';
}

export function exportDowntimeCsv(reports:readonly DowntimeReport[],level:string,mode:string):string {
  const lines=[["Level","Mode","Site","Machine ID","Line ID","From","Through","Scope","Unit","Expected shifts","Qualified shifts","Status","Row type","Reason code","Seconds"].map(cell).join(",")];
  for(const r of reports){
    const prefix=[level,mode,r.siteId,r.machineId,r.productionLineId,r.from,r.through,r.scope,r.unit,r.expectedOccurrences,r.qualifiedOccurrences,r.totalSeconds===null?"unavailable":"qualified"];
    const add=(kind:string,reason:string,value:number|null)=>lines.push([...prefix,kind,reason,value].map(cell).join(","));
    add("total","",r.totalSeconds);
    if(r.totalSeconds===null) continue;
    add("classified-total","",r.classified!.reduce((sum,x)=>sum+x.seconds,0));
    add("unclassified","",r.unclassifiedSeconds);
    for(const reason of r.classified!) add("reason",reason.reasonCode,reason.seconds);
  }
  return "\uFEFF"+lines.join("\r\n")+"\r\n";
}
