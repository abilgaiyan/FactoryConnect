import { formatRatioAsPercentage } from "../application/production-day-metric-formatting.ts";
import type { PresentedMetric } from "./shift-performance-model.ts";

export interface PresentedMetricText {
  readonly primary: string;
  readonly evidence: string | null;
}

export function formatPresentedMetric(metric: PresentedMetric): PresentedMetricText {
  switch (metric.state) {
    case "calculated":
      return {
        primary: metric.unit.toLowerCase() === "ratio"
          ? `${compactPercentage(formatRatioAsPercentage(metric.value))}%`
          : `${String(metric.value)} ${metric.unit}`,
        evidence: null,
      };
    case "unavailable":
      return {
        primary: "Unavailable",
        evidence: formatReasonEvidence(metric.reasonCode, metric.reasonOperandName),
      };
    case "insufficient-evidence":
      return {
        primary: "Insufficient evidence",
        evidence: formatReasonEvidence(metric.reasonCode, metric.reasonOperandName),
      };
    case "missing":
      return { primary: "—", evidence: null };
  }
}

function formatReasonEvidence(reasonCode: string | null, reasonOperandName: string | null): string | null {
  const evidence = [reasonCode, reasonOperandName].filter((value): value is string => value !== null);
  return evidence.length === 0 ? null : evidence.join(" / ");
}

// Round display text only; avoid binary floating-point conversion of decimal evidence.
function compactPercentage(value: string): string {
  const match = /^(-?)(\d+)\.(\d{3,})$/.exec(value);
  if (!match) return value;
  const fraction = match[3]!;
  const rounded = BigInt(match[2]! + fraction.slice(0, 2)) + (fraction[2]! >= "5" ? 1n : 0n);
  const digits = rounded.toString().padStart(3, "0");
  const result = `${digits.slice(0, -2)}.${digits.slice(-2)}`.replace(/\.?0+$/, "");
  return `${rounded === 0n ? "" : match[1]}${result}`;
}
