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
export function compactPercentage(value: string): string {
  const match = /^(-?)(\d+)\.(\d{3,})$/.exec(value);
  if (!match) return value;
  const fraction = match[3]!;
  const rounded = BigInt(match[2]! + fraction.slice(0, 2)) + (fraction[2]! >= "5" ? 1n : 0n);
  const digits = rounded.toString().padStart(3, "0");
  const result = `${digits.slice(0, -2)}.${digits.slice(-2)}`.replace(/\.?0+$/, "");
  return `${rounded === 0n ? "" : match[1]}${result}`;
}

// Translate only known reason/operand combinations; unknown evidence stays verbatim.
export function operationalEvidenceMessage(reason: string | null, operand: string | null): string | null {
  if (reason === "MissingReferenceTime" && operand === "IdealProductionDuration") return "Ideal production time unavailable";
  if (reason === "MissingOperand" && operand === "GoodQuantity") return "Good quantity unavailable";
  if (reason === "MissingOperand" && operand === "TotalQuantity") return "Total quantity unavailable";
  if ((reason === "DependencyInsufficientEvidence" || reason === "DependencyUnavailable") && operand === "Performance") return "Performance unavailable";
  if ((reason === "DependencyInsufficientEvidence" || reason === "DependencyUnavailable") && operand === "Quality") return "Quality unavailable";
  if (reason === "ResultOutsideDomain" && operand === null) return "Result outside valid range";
  return null;
}
