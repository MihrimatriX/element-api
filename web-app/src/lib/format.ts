/** Turkish number formatting shared by stats, tables and the KREDI demo. */

const LOCALE = "tr-TR";

/** Formats a number with Turkish separators (`1.234,5`). Options pass straight to `Intl.NumberFormat`. */
export function formatNumber(
  value: number,
  options?: Intl.NumberFormatOptions,
): string {
  return new Intl.NumberFormat(LOCALE, options).format(value);
}

/** Formats a fixed number of decimals, e.g. `formatFixed(2.5, 2)` → `2,50`. */
export function formatFixed(value: number, digits: number): string {
  return formatNumber(value, {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
  });
}

/** Virtual KREDI amount (`1.234,50 kredi`); `—` when the value is unknown. */
export function formatKredi(
  value: number | null | undefined,
  digits = 2,
): string {
  if (value == null || Number.isNaN(value)) return "—";
  return `${formatFixed(value, digits)} kredi`;
}

/**
 * Signed KREDI change for a ledger line (`+25,00`, `−12,50`): 2 decimals, up to 4 when the
 * amount needs them, so a sale worth 0,0034 kredi does not read as zero.
 */
export function formatSigned(value: number): string {
  return formatNumber(value, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 4,
    signDisplay: "exceptZero",
  });
}

/**
 * Date and time of an ISO timestamp (`30 Kas 2026 13:00`), in the viewer's time zone unless
 * one is given; `—` when the value is not a date.
 */
export function formatDateTime(value: string, timeZone?: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "—";
  return new Intl.DateTimeFormat(LOCALE, {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone,
  }).format(date);
}

/** Mass in grams (`12,5 g`) with at most `digits` decimals. */
export function formatGrams(value: number, digits = 0): string {
  return `${formatNumber(value, { maximumFractionDigits: digits })} g`;
}
