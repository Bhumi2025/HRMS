import { Signal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { catchError, of, switchMap, timer } from 'rxjs';
import { ApiService } from '../core/api/api.service';

/** How many days a leave takes. Counted by the server from the employee's own week offs and holidays. */
export interface LeaveHolidaySummary {
  totalDays: number;
  holidayDays: number;
  weekOffDays: number;
  leaveDays: number;
  allHolidays: boolean;
  overlappingHolidayLabels: string[];
}

const NOTHING: LeaveHolidaySummary = { totalDays: 0, holidayDays: 0, weekOffDays: 0, leaveDays: 0, allHolidays: false, overlappingHolidayLabels: [] };

/** Follows the dates in a leave form. `open` is false while the form is closed, so nothing is asked for then. */
export function leaveDaysOf(query: Signal<{ open: boolean; from: string; to: string; employeeId: string }>): Signal<LeaveHolidaySummary> {
  const api = inject(ApiService);
  const summary = signal(NOTHING);
  toObservable(computed(() => query(), { equal: (a, b) => JSON.stringify(a) === JSON.stringify(b) }))
    .pipe(
      switchMap(({ open, from, to, employeeId }) =>
        open && from && to && to >= from
          ? timer(150).pipe(switchMap(() => api.leaveDays(from, to, employeeId)), catchError(() => of(NOTHING)))
          : of(NOTHING),
      ),
      takeUntilDestroyed(),
    )
    .subscribe((days) => summary.set(days));
  return summary.asReadonly();
}

/** Which part of a single day a leave covers. An empty value is the full day. */
export const HALF_DAY_OPTIONS = [
  { v: '', l: 'Full day' },
  { v: 'FirstHalf', l: 'First half' },
  { v: 'SecondHalf', l: 'Second half' },
];

export function halfDayLabel(session?: string | null): string {
  return session === 'FirstHalf' ? 'First half' : session === 'SecondHalf' ? 'Second half' : 'Half day';
}
