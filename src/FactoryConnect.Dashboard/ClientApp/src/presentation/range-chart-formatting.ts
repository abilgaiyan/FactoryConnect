export function rangeChartLabel(name: string, version: string, unit: string): string {
    const names: Record<string, string> = { availability: 'Availability', 'utilization.elr': 'Utilization', performance: 'Performance', quality: 'Quality', oee: 'OEE' };
    return `${names[name] ?? name} · ${version} (${unit === 'ratio' ? '%' : unit})`;
}

export function rangeChartAxis(values: readonly number[], unit: string): readonly [number, number] {
    const min = Math.min(...values);
    const max = Math.max(...values);
    if (unit === 'ratio' && min >= 0) return [0, Math.max(1, max)];
    if (min === max) return [Math.min(0, min), max === 0 ? 1 : Math.max(0, max)];
    return [min, max];
}

export function rangeChartValue(value: number, unit: string): string {
    return unit === 'ratio' ? `${(value * 100).toFixed(2).replace(/\.?0+$/, '')}%` : String(value);
}
