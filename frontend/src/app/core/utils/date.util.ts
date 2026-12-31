/** The one date format used across the app: "Dec 26, 2026". Values that are not dates are returned as they are. */
export function formatDisplayDate(value: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  if (!m) return value || '—';
  return new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
}

/** Local calendar date as yyyy-mm-dd: today, today shifted by a number of days, or the given date. */
export function localIsoDate(day: number | Date = 0): string {
  const d = typeof day === 'number' ? new Date() : day;
  if (typeof day === 'number') d.setDate(d.getDate() + day);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}
