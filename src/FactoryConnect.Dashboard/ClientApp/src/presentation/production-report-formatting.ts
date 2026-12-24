export function productionReason(reason: string): string {
  switch (reason) {
    case "TargetMissing": return "Production target not set";
    case "ProductionContextMismatch": return "Production context does not match";
    case "QuantityUnitMismatch": return "Quantity units are missing or incompatible";
    case "IncompleteEvidence": return "Incomplete production evidence";
    case "ReadFailed": return "Production evidence could not be loaded";
    default: return reason;
  }
}
export function productionPages(page: number, count: number): number[] {
  const start = Math.max(0, Math.min(page - 2, count - 5));
  return Array.from({length: Math.min(5, count)}, (_, i) => start + i);
}
