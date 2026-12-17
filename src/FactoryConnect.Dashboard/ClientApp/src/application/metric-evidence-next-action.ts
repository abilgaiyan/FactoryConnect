/** Guidance for the exact reason codes serialized by OperationalMetricHttpContracts.
 * A reason explains a reporting gap, not a diagnosis of an absent declaration,
 * failed acquisition or missing approval. Keep the original reason and operand visible.
 */
export function metricEvidenceNextAction(reasonCode: string | null, operandName: string | null): string {
  switch (reasonCode) {
    case "MissingOperand":
      switch (operandName) {
        case "GoodQuantity":
        case "TotalQuantity":
          return "Review production quantity evidence, declarations and approval status for this period; confirm the accepted quantities cover the same production.";
        case "ActualProductionTime":
          return "Review machine activity coverage and processing progress for this period.";
        case "PlannedOperatingTime":
          return "Review the effective shift schedule, planned production windows and breaks for this period.";
        case "AvailableDuration":
          return "Review the machine power-on evidence and its processing coverage for this period.";
        case "IdealProductionDuration":
          return "Review qualified production quantities and applicable ideal cycle or reference-time evidence.";
        default:
          return "Review the reported operand and its source evidence for this period.";
      }
    case "MissingReferenceTime":
      return "Review qualified production quantities and applicable ideal cycle or reference-time evidence.";
    case "ZeroDenominator":
      return "Review the reported denominator and schedule or production context. A confirmed zero denominator does not establish a numeric OEE.";
    case "DependencyUnavailable":
    case "DependencyInsufficientEvidence":
      return "Review the reported component and resolve its evidence gap before checking OEE again.";
    case "RunningOutsidePlannedProduction":
      return "Review activity intervals against the effective planned production windows and breaks. Investigate the conflict before requesting a correction.";
    case "ResultOutsideDomain":
      return "Review the reported calculation inputs and evidence consistency with an administrator; do not clamp or replace the result.";
    case "UnsupportedScope":
      return "Review the reporting scope and select a supported machine, shift or production-day report.";
    default:
      return "Review the reporting evidence with an authorized user; the available reason does not establish a specific corrective action.";
  }
}

/** Only existing Supervisor tabs; this does not grant edit or approval authority. */
export function supervisorEvidenceReviewTab(reasonCode: string | null, operandName: string | null):
  "production" | "cycle" | "activity" | null {
  if (reasonCode === "MissingReferenceTime") return "cycle";
  if (reasonCode === "RunningOutsidePlannedProduction") return "activity";
  if (reasonCode !== "MissingOperand") return null;
  switch (operandName) {
    case "GoodQuantity":
    case "TotalQuantity":
      return "production";
    case "IdealProductionDuration":
      return "cycle";
    case "ActualProductionTime":
    case "AvailableDuration":
      return "activity";
    default:
      return null;
  }
}
