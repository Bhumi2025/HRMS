export type CsvCell = string | number | boolean | null | undefined;

/** Excel needs this mark to read ₹, – and accented names. Without it they show as strange letters. */
const UTF8_MARK = '\uFEFF';

/** The screen shows a dash where there is nothing. In a file an empty cell is clearer. */
const EMPTY_ON_SCREEN = new Set(['—', '–', '-', '-- : --', '--:--']);

function cell(value: CsvCell): string {
  const text = String(value ?? '').trim();
  if (EMPTY_ON_SCREEN.has(text)) return '';
  // A text that starts like a formula would be run by Excel. Plain numbers such as -5 are fine.
  const safe = /^[=+\-@\t\r]/.test(text) && !/^[+-]?\d+(\.\d+)?$/.test(text) ? `'${text}` : text;
  return `"${safe.replace(/"/g, '""')}"`;
}

/** Saves a table as a CSV file that Excel opens correctly. */
export function downloadCsv(fileName: string, headers: string[], rows: CsvCell[][]): void {
  const csv = UTF8_MARK + [headers, ...rows].map((row) => row.map(cell).join(',')).join('\r\n');
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8;' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  URL.revokeObjectURL(url);
}
