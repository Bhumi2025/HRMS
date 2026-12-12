import { HolidayDto } from '../core/api/api.models';

export interface LeaveHolidaySummary {
  totalDays: number;
  holidayDays: number;
  leaveDays: number;
  allHolidays: boolean;
  overlappingHolidayLabels: string[];
}

function toUtcDayNumber(iso: string): number | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec((iso || '').slice(0, 10));
  if (!m) return null;
  const year = Number(m[1]);
  const month = Number(m[2]) - 1;
  const day = Number(m[3]);
  return Math.floor(Date.UTC(year, month, day) / 86400000);
}

function formatIsoShort(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec((iso || '').slice(0, 10));
  if (!m) return iso;
  const d = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  return d.toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
}

export function summarizeLeaveHolidays(
  fromIso: string,
  toIso: string,
  holidays: readonly HolidayDto[],
): LeaveHolidaySummary {
  const fromDay = toUtcDayNumber(fromIso);
  const toDay = toUtcDayNumber(toIso);
  if (fromDay === null || toDay === null || toDay < fromDay) {
    return { totalDays: 0, holidayDays: 0, leaveDays: 0, allHolidays: false, overlappingHolidayLabels: [] };
  }

  const totalDays = toDay - fromDay + 1;
  if (!holidays || holidays.length === 0) {
    return { totalDays, holidayDays: 0, leaveDays: totalDays, allHolidays: false, overlappingHolidayLabels: [] };
  }

  const holidayDaySet = new Set<number>();
  const matchedLabels = new Map<string, string>();

  for (const h of holidays) {
    const hStart = toUtcDayNumber(h.date);
    const hEndRaw = h.endDate ? toUtcDayNumber(h.endDate) : hStart;
    if (hStart === null || hEndRaw === null) continue;
    const hEnd = hEndRaw >= hStart ? hEndRaw : hStart;

    if (hStart <= toDay && hEnd >= fromDay) {
      const overlapStart = Math.max(fromDay, hStart);
      const overlapEnd = Math.min(toDay, hEnd);
      for (let d = overlapStart; d <= overlapEnd; d++) {
        holidayDaySet.add(d);
      }

      const key = h.id || `${h.name}_${h.date}`;
      if (!matchedLabels.has(key)) {
        const range = h.endDate && h.endDate > h.date
          ? `${formatIsoShort(h.date)} – ${formatIsoShort(h.endDate)}`
          : formatIsoShort(h.date);
        matchedLabels.set(key, `${h.name} (${range})`);
      }
    }
  }

  const holidayDays = holidayDaySet.size;
  const leaveDays = Math.max(0, totalDays - holidayDays);
  return {
    totalDays,
    holidayDays,
    leaveDays,
    allHolidays: totalDays > 0 && leaveDays === 0,
    overlappingHolidayLabels: Array.from(matchedLabels.values()),
  };
}
