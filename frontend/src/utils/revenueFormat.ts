/** Formats minor units. Null stays "Unknown" so missing data is never shown as zero. */
export function formatMoney(minor: number | null | undefined, currency = "USD"): string {
  if (minor === null || minor === undefined) return "Unknown";
  return new Intl.NumberFormat(undefined, { style: "currency", currency }).format(minor / 100);
}

export function formatCount(value: number | null | undefined): string {
  return value === null || value === undefined ? "Unknown" : String(value);
}
