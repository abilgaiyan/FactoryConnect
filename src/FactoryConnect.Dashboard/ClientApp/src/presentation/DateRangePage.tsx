import { ReportPagination } from "./ReportPagination.tsx";
import { rangeChartLabel, rangeChartAxis, rangeChartValue } from "./range-chart-formatting.ts";
import { HistoricalDowntimePanel } from "./HistoricalDowntimePanel.tsx";
import { HistoricalAvailabilityLossPanel } from "./HistoricalAvailabilityLossPanel.tsx";
import { HistoricalQualityPanel } from "./HistoricalQualityPanel.tsx";
import { HistoricalOeeComparison } from "./HistoricalOeeComparison.tsx";
import { HistoricalProductionPanel } from "./HistoricalProductionPanel.tsx";
import { HistoricalOeePanel } from "./HistoricalOeePanel.tsx";
import { reportPeriod } from '../application/report-period-presets.ts';
import { exportRangeCsv } from '../application/range-csv-export.ts';
import { formatRatioAsPercentage } from '../application/production-day-metric-formatting.ts';
import { formatReportDate } from "./date-formatting.ts";
import { useEffect, useRef, useState } from 'react';
import type { DashboardRuntimeOrganization } from '../application/runtime-configuration.ts';
import type { DashboardApplicationRuntime } from '../application/application-runtime.ts';
import { loadRange, trendSegments, reportingIdentity, plottedValue, rangeMetrics, maximumRangeDays, maximumSourceDays, type RangeRow } from '../application/date-range-reporting.ts';
export function DateRangePage({ runtime }: {
    runtime: DashboardApplicationRuntime;
}) {
    // A local civil date is a selection default, not production-calendar authority.
    const [defaultDate] = useState(() => {
        const now = new Date();
        return `${String(now.getFullYear()).padStart(4, '0')}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    });
    const initialQuery = new URLSearchParams(window.location.search);
    const [from, setFrom] = useState(initialQuery.get('from') ?? defaultDate);
    const [through, setThrough] = useState(initialQuery.get('through') ?? defaultDate);
    const [machines, setMachines] = useState<string[]>(initialQuery.has('machine') ? [initialQuery.get('machine')!.toLowerCase()] : [...new Set(runtime.configuration.sources.map(s => s.machineId.toLowerCase()))]);
    const levels = [
        ['Company', 'companyId', 'companyName'],
        ['Plant', 'siteId', 'siteName'],
        ['Department', 'departmentId', 'departmentName'],
        ['Production line', 'productionLineId', 'lineName'],
    ] as const;
    const [scope, setScope] = useState<string[]>(['', '', '', '']);
    function scopedSources(selection: readonly string[]) {
        return runtime.configuration.sources.filter(source => levels.every((level, index) =>
            !selection[index] || source.organization?.[level[1]] === selection[index]));
    }
    const visibleSources = scopedSources(scope);
    function changeScope(index: number, value: string) {
        const next = scope.map((old, i) => i < index ? old : i === index ? value : '');
        invalidate();
        setScope(next);
        setMachines([...new Set(scopedSources(next).map(source => source.machineId.toLowerCase()))]);
    }
    const sections = ['Overview', 'OEE', 'Production', 'Quality', 'Downtime', 'Evidence'] as const;
    const [section, setSection] = useState<(typeof sections)[number]>('Overview');
    type AutoTask = 'combined' | 'weighted' | 'production' | 'quality' | 'loss' | 'downtime';
    const [auto, setAuto] = useState<{running: AutoTask | null; done: AutoTask[]}>({running:null,done:[]});
    const [evidenceSource, setEvidenceSource] = useState('');
    const [evidenceMetric, setEvidenceMetric] = useState('');
    const [evidencePage, setEvidencePage] = useState(0);
    const [trendFocus, setTrendFocus] = useState<'oee' | 'all'>('oee');
    const [state, setState] = useState<{
        kind: 'idle' | 'loading' | 'success' | 'failure';
        rows?: RangeRow[];
        error?: string;
    }>({ kind: 'idle' });
    useEffect(() => {
        if (state.kind !== 'success' || auto.running) return;
        const tasks: AutoTask[] = section === 'OEE' ? ['combined','weighted'] : section === 'Production' ? ['production'] : section === 'Quality' ? ['quality'] : section === 'Downtime' ? ['loss','downtime'] : [];
        const next = tasks.find(task => !auto.done.includes(task));
        if (next) setAuto(old => old.running ? old : {...old,running:next});
    }, [state.kind, section, auto]);
    function autoProps(task: AutoTask) {
        return {autoStart:auto.running === task,onAutoSettled:() => setAuto(old => old.running === task ? {running:null,done:[...old.done,task]} : old)};
    }
    const active = useRef<AbortController | undefined>(undefined);
    const generation = useRef(0);
    useEffect(() => () => { ++generation.current; active.current?.abort(); }, []);
    function invalidate() { ++generation.current; active.current?.abort(); setState({ kind: 'idle' }); setAuto({running:null,done:[]}); setSection('Overview'); setEvidenceSource(''); setEvidenceMetric(''); setEvidencePage(0); }
    function selectPeriod(period: "week" | "month") {
        const range = reportPeriod(defaultDate, period);
        invalidate(); setFrom(range.from); setThrough(range.through);
    }
    async function submit() {
        active.current?.abort();
        const controller = new AbortController();
        active.current = controller;
        const own = ++generation.current;
        setSection('Overview'); setEvidenceSource(''); setEvidenceMetric(''); setEvidencePage(0);
        setAuto({running:null,done:[]});
        setState({ kind: 'loading' });
        try {
            const sources = visibleSources.filter(s => machines.includes(s.machineId.toLowerCase()));
            if (!sources.length)
                throw new Error('Select at least one machine.');
            const rows = await loadRange(from, through, sources, runtime.reportingClient, controller.signal);
            if (own === generation.current && !controller.signal.aborted)
                setState({ kind: 'success', rows });
        }
        catch (error) {
            if (own === generation.current && !controller.signal.aborted)
                setState({ kind: 'failure', error: error instanceof Error ? error.message : 'Request failed' });
        }
    }
    function downloadCsv() {
        if (state.kind !== 'success' || !state.rows) return;
        const blob = new Blob([exportRangeCsv(state.rows)], { type: 'text/csv;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        try {
            const link = document.createElement('a');
            link.href = url;
            link.download = `factoryconnect-oee-${from}-to-${through}.csv`;
            document.body.appendChild(link);
            link.click();
            link.remove();
        } finally {
            URL.revokeObjectURL(url);
        }
    }
    const rows = state.rows ?? [];
    const series = new Map<string, RangeRow[]>();
    for (const row of rows) {
        const key = JSON.stringify([row.source.machineId, row.source.processorId]);
        const values = series.get(key) ?? [];
        values.push(row);
        series.set(key, values);
    }
    const evidenceMetrics = [...new Set<string>([...rangeMetrics, ...rows.flatMap(row => row.items.map(item => item.metricKey))])];
    const evidenceRows = [...series].filter(([key]) => !evidenceSource || key === evidenceSource).flatMap(([sourceKey, values]) => values.flatMap(row => {
        const entries: {row: RangeRow; item: RangeRow['items'][number] | null; metric: string; key: string}[] = row.items.map(item => ({row, item, metric: item.metricKey, key: reportingIdentity(item)}));
        if (!row.items.length) entries.push({row, item: null, metric: '', key: JSON.stringify([sourceKey, row.day, 'empty'])});
        else for (const metric of rangeMetrics) if (!row.items.some(item => item.metricKey === metric && item.definitionVersion === '1.0')) entries.push({row, item: null, metric, key: JSON.stringify([sourceKey, row.day, metric])});
        return entries;
    })).filter(entry => !evidenceMetric || !entry.metric || entry.metric === evidenceMetric).sort((a,b) => a.row.day.localeCompare(b.row.day));
    return <section className="fleet-range date-range-dashboard"><h1>Date-range results and trends</h1><p>Ongoing day: Undetermined — calendar provenance unavailable. Weighted period totals are available separately for qualified shift evidence.</p>
    <p>Selection limit: {maximumRangeDays} inclusive days and {maximumSourceDays} reporting-source/day combinations. Each configured processor counts as a reporting source.</p>
    <div aria-label="Reporting period presets"><button type="button" onClick={() => selectPeriod("week")}>This calendar week</button> <button type="button" onClick={() => selectPeriod("month")}>This calendar month</button><p>Presets select civil dates only (Monday–Sunday for weeks). Edit dates for a custom period; existing source/day limits apply.</p></div>
    <form onSubmit={e => { e.preventDefault(); void submit(); }}><label>From <input type="date" required value={from} onChange={e => { invalidate(); setFrom(e.target.value); }}/></label>
    <label>Through (inclusive) <input type="date" required value={through} onChange={e => { invalidate(); setThrough(e.target.value); }}/></label>
    {runtime.configuration.sources.some(source => source.organization) && <fieldset className="range-organization-filters"><legend>Organization</legend>{levels.map(([label, idKey, nameKey], index) => {
        const options = new Map<string, string>();
        for (const source of scopedSources(scope.slice(0, index))) {
            const organization: DashboardRuntimeOrganization | null | undefined = source.organization;
            if (organization) options.set(organization[idKey], organization[nameKey]);
        }
        return <label key={idKey}>{label} <select value={scope[index]} onChange={e => changeScope(index, e.target.value)}>
            <option value="">All</option>{[...options].map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </select></label>;
    })}</fieldset>}
    <fieldset><legend>Machines</legend>{[...new Set(visibleSources.map(s => s.machineId.toLowerCase()))].map(id => <label key={id}><input type="checkbox" checked={machines.includes(id)} onChange={e => { invalidate(); setMachines(old => e.target.checked ? [...old, id] : old.filter(x => x !== id)); }}/>{visibleSources.find(s => s.machineId.toLowerCase() === id)?.displayName ?? id}</label>)}</fieldset>
    <button type="submit">Load range</button></form>
    {state.kind === 'loading' && <p role="status">Loading all selected reporting pages…</p>}{state.kind === 'failure' && <p role="alert">Request failed: {state.error}. Presence or absence has not been established for this selection.</p>}
    {state.kind === 'success' && <>
      <nav className="report-section-nav" aria-label="Date-range report sections">{sections.map(name => <button key={name} type="button" aria-pressed={section === name} onClick={() => setSection(name)}>{name}</button>)}</nav>
      <section className="report-section-panel" aria-label="Range overview" hidden={section !== 'Overview'}>
        <div className="range-summary"><div><span>Machines</span><strong>{new Set(rows.map(row => row.source.machineId.toLowerCase())).size}</strong></div><div><span>Reporting sources</span><strong>{series.size}</strong></div><div><span>Source/day results</span><strong>{rows.length}</strong></div><div><span>Days with plotted OEE (source/day)</span><strong>{rows.filter(row => row.items.some(item => item.metricKey === 'oee' && item.definitionVersion === '1.0' && plottedValue(item) !== null)).length} / {rows.length}</strong></div></div>
        <p className="report-scope-note">Coverage counts are not aggregate OEE or production totals.</p>
        <HistoricalOeeComparison rows={rows} from={from} through={through}/>
      </section>
      <section className="report-section-panel" aria-label="Range OEE" hidden={section !== 'OEE'}><HistoricalOeePanel combinedAuto={autoProps('combined')} weightedAuto={autoProps('weighted')} rows={rows} from={from} through={through}/></section>
      <section className="report-section-panel" aria-label="Range production" hidden={section !== 'Production'}><HistoricalProductionPanel {...autoProps('production')} rows={rows} from={from} through={through} client={runtime.reportingClient}/></section>
      <section className="report-section-panel" aria-label="Range quality" hidden={section !== 'Quality'}><HistoricalQualityPanel {...autoProps('quality')} rows={rows} from={from} through={through}/></section>
      <section className="report-section-panel" aria-label="Range downtime" hidden={section !== 'Downtime'}><HistoricalAvailabilityLossPanel {...autoProps('loss')} rows={rows} from={from} through={through}/><HistoricalDowntimePanel {...autoProps('downtime')} rows={rows} from={from} through={through}/></section>
    </>}
    <div className="report-section-panel" hidden={section !== 'Overview'}>
    {series.size > 0 && <label>Trend charts <select aria-label="Trend chart focus" value={trendFocus} onChange={e => setTrendFocus(e.target.value as 'oee' | 'all')}><option value="oee">OEE only</option><option value="all">All metrics</option></select></label>}
    {[...series].map(([key, values]) => <section key={key} className="range-trend-source"><h2>{values[0]!.source.displayName}</h2><details className="range-source-details"><summary>Reporting source identifiers</summary><p>processor {values[0]!.source.processorId}; machine {values[0]!.source.machineId}; site {values[0]!.source.siteId}</p></details><p aria-label="Historical OEE reporting coverage">{(() => {
        const calculated = values.filter(row => row.items.some(item =>
            item.metricKey === 'oee' && item.definitionVersion === '1.0' &&
            item.status === 'calculated' && plottedValue(item) !== null)).length;
        return `OEE trend coverage: ${calculated} of ${values.length} production days with plottable calculated OEE; ${values.length - calculated} days without a qualified plotted value.`;
      })()}</p>
      <div className="range-chart-grid">{[...new Set([...rangeMetrics.map(name => JSON.stringify([name, '1.0', 'ratio'])), ...values.flatMap(row => row.items.map(i => JSON.stringify([i.metricKey, i.definitionVersion, i.unit])))])].filter(metric => trendFocus === 'all' || (JSON.parse(metric) as string[])[0] === 'oee').map(metric => {
                const [name, version, unit] = JSON.parse(metric) as string[];
                const points = values.map(row => { const item = row.items.find(i => i.metricKey === name && i.definitionVersion === version && i.unit === unit); return plottedValue(item); });
                const real = points.filter((p): p is number => p !== null);
                const label = rangeChartLabel(name!, version!, unit!);
                if (real.length === 0) return <figure key={metric} className="range-trend-empty"><figcaption>{label}</figcaption><p>No calculated values available for this selection.</p></figure>;
                if (values.length === 1) {
                    const item = values[0]!.items.find(i => i.metricKey === name && i.definitionVersion === version && i.unit === unit)!;
                    const value = real[0]!;
                    const display = unit === 'ratio' ? rangeChartValue(value, unit) : `${item.value} ${unit}`;
                    return <figure key={metric} className="range-single-day"><figcaption>{label} · {formatReportDate(values[0]!.day)}</figcaption><strong title={`${item.value} ${unit}`}>{display}</strong>{unit === 'ratio' && value >= 0 && value <= 1 && <progress aria-label={`${name} daily ratio`} value={value} max={1}/>}</figure>;
                }
                const [min, max] = rangeChartAxis(real, unit!);
                const scale = max - min || 1;
                const x = (i: number) => 65 + i * 505 / Math.max(1, values.length - 1);
                const y = (v: number) => 150 - (v - min) * 120 / scale;
                return <figure key={metric} className="range-chart-card"><figcaption>{label}</figcaption><p className="range-chart-note">Gaps indicate unavailable values. Exact values in Evidence.</p><svg style={{ maxWidth: '60rem', width: '100%' }} role="img" aria-label={`${name} trend with gaps; exact values in table`} viewBox="0 0 600 210">
          <text x="65" y="200">{formatReportDate(values[0]!.day)}</text><text x="570" y="200" textAnchor="end">{formatReportDate(values[values.length - 1]!.day)}</text>
          {[30, 90, 150].map(y => <line key={y} x1="65" x2="570" y1={y} y2={y} stroke="#d9e2ec"/>)}<text x="0" y="34">{rangeChartValue(max, unit!)}</text><text x="0" y="154">{rangeChartValue(min, unit!)}</text>
          {trendSegments(points).map((segment, n) => <g key={n}><polyline fill="none" stroke="currentColor" strokeWidth="2.5" points={segment.map(p => `${x(p.x)},${y(p.y)}`).join(' ')}/>{segment.map(p => <circle key={p.x} cx={x(p.x)} cy={y(p.y)} r="3"><title>{formatReportDate(values[p.x]!.day)}: {values[p.x]!.items.find(i => i.metricKey === name && i.definitionVersion === version && i.unit === unit)?.value} {unit}</title></circle>)}</g>)}
          </svg></figure>;
            })}</div>
    </section>)}</div>
    {state.kind === 'success' && <section className="report-section-panel" aria-label="Range evidence" hidden={section !== 'Evidence'}><button type="button" onClick={downloadCsv}>Export exact reporting CSV</button>
    <div className="report-pagination-actions"><label>Reporting source <select aria-label="Evidence reporting source" value={evidenceSource} onChange={e => { setEvidenceSource(e.target.value); setEvidencePage(0); }}><option value="">All sources</option>{[...series].map(([key, values]) => <option key={key} value={key}>{values[0]!.source.displayName} — {values[0]!.source.processorId}</option>)}</select></label>
    <label>Metric <select aria-label="Evidence metric" value={evidenceMetric} onChange={e => { setEvidenceMetric(e.target.value); setEvidencePage(0); }}><option value="">All metrics</option>{evidenceMetrics.map(metric => <option key={metric} value={metric}>{metric}</option>)}</select></label></div>
    <div className="report-table-scroll" role="region" aria-label="Daily reporting results" tabIndex={0}><table><caption>Exact daily reporting results</caption><thead><tr><th>Day</th><th>Machine</th><th>Metric / definition</th><th>Status / value / unit</th><th>Evidence reasons</th><th>Source revision</th></tr></thead><tbody>{evidenceRows.slice(evidencePage * 25, (evidencePage + 1) * 25).map(({row, item, metric, key}) => <tr key={key}><td>{formatReportDate(row.day)}</td><td>{row.source.displayName}<details><summary>Source identifiers</summary>{row.source.machineId} / {row.source.processorId} / {row.source.siteId}</details></td><td>{item ? `${item.metricKey} / ${item.definitionVersion}` : metric ? `${metric} / 1.0` : '—'}</td>{item ? <><td>{item.status}: {item.status === 'calculated' && item.value !== null && item.unit === 'ratio' ? `${formatRatioAsPercentage(item.value)}%` : `${item.value ?? '—'} ${item.unit}`}<br/><small>API value: {item.value ?? '—'} {item.unit}</small></td><td>{item.reasonCode ?? '—'}; operand {item.reasonOperandName ?? '—'}</td><td><details><summary>Revision details</summary>{item.sourceRevision.processorId} / {item.sourceRevision.machineId} / {item.sourceRevision.streamKey} / {String(item.sourceRevision.position)}</details></td></> : <td colSpan={3}>No reporting result</td>}</tr>)}</tbody></table></div>
    <ReportPagination page={evidencePage} pageSize={25} total={evidenceRows.length} name="evidence" onPage={setEvidencePage}/>
    </section>}</section>;
}
