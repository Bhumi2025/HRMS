import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { ApiService } from '../../core/api/api.service';
import { BulkAttendanceChange, BulkAttendanceHistory, BulkAttendanceResult, EmployeeListItem } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { ToastService } from '../../core/services/toast.service';
import { formatDisplayDate, localIsoDate } from '../../core/utils/date.util';
import { markAfterFailedCheck } from '../../core/utils/required-fields.util';
import { extractApiError } from '../../core/utils/validation.util';
import { SelectComponent, SelectOption } from '../../shared/select.component';

/** One attendance action for many employees and dates: choose, check, confirm. Past changes are in History. */
@Component({
  selector: 'app-bulk-attendance',
  imports: [CommonModule, IconDirective, SelectComponent],
  template: `
    <div class="modal-overlay open">
      <div class="modal bulk-modal" role="dialog" aria-label="Change many days">
        <div class="modal-header">
          <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
            <div style="font-size: 1.05rem; font-weight: 700;">Change Many Days</div>
            <button type="button" class="btn btn-sm" [class.btn-primary]="view() === 'form'" [class.btn-outline]="view() !== 'form'" (click)="view.set('form')">New change</button>
            <button type="button" class="btn btn-sm" [class.btn-primary]="view() === 'history'" [class.btn-outline]="view() !== 'history'" (click)="openHistory()">History</button>
          </div>
          <button type="button" class="btn btn-ghost btn-sm" aria-label="Close" [disabled]="busy()" (click)="closed.emit()"><span [appIcon]="'x'"></span></button>
        </div>

        @if (view() === 'form') {
          <div class="modal-body">
            @if (preview(); as p) {
              <div class="bulk-summary" [class.none]="p.appliedCount === 0">
                <strong>{{ p.appliedCount }}</strong> day(s) for <strong>{{ p.employeeCount }}</strong> employee(s) will be set to <strong>{{ actionLabel(p.action) }}</strong>.
                @if (p.skippedCount > 0) {
                  <strong>{{ p.skippedCount }}</strong> day(s) will not be changed.
                }
              </div>
              <div style="font-size: 13px; margin-bottom: 12px;"><span style="color: var(--muted)">Reason:</span> {{ reason() }}</div>
              @if (p.changes.length > 0) {
                <div class="form-label">What will change</div>
                <div class="table-wrap bulk-list">
                  <table>
                    <thead><tr><th>Employee</th><th>Date</th><th>Now</th><th>After</th></tr></thead>
                    <tbody>
                      @for (c of p.changes.slice(0, 200); track c.employeeCode + c.date) {
                        <tr><td>{{ c.employeeName }}</td><td>{{ showDate(c.date) }}</td><td>{{ actionLabel(c.oldStatus) }}</td><td>{{ actionLabel(c.newStatus) }}</td></tr>
                      }
                    </tbody>
                  </table>
                </div>
                @if (p.changes.length > 200) {
                  <div class="bulk-hint">Showing the first 200 of {{ p.changes.length }}.</div>
                }
              }
              @if (skippedGroups().length > 0) {
                <div class="form-label" style="margin-top: 12px;">What stays as it is</div>
                @for (g of skippedGroups(); track g.why) {
                  <div style="font-size: 13px;">{{ g.why }}: {{ g.count }} day(s)</div>
                }
              }
            } @else {
              <div class="bulk-columns">
                <div>
                  <div class="bulk-title">
                    <span>1. Dates ({{ dates().size }} selected)</span>
                    <input class="form-control" type="month" style="width: 160px" aria-label="Month" [value]="month()" [max]="today.slice(0, 7)" (change)="changeMonth($any($event.target).value)" />
                  </div>
                  <div style="display: flex; gap: 6px; margin-bottom: 8px;">
                    <button type="button" class="btn btn-outline btn-sm" (click)="allDates()">All dates</button>
                    <button type="button" class="btn btn-outline btn-sm" (click)="dates.set(emptySet)">Clear</button>
                  </div>
                  <div class="bulk-calendar">
                    @for (w of weekdays; track $index) {
                      <div class="bulk-weekday">{{ w }}</div>
                    }
                    @for (b of blanks(); track $index) {
                      <div></div>
                    }
                    @for (d of monthDays(); track d) {
                      <button type="button" class="bulk-day" [class.on]="dates().has(d)" [disabled]="d > today" [attr.aria-pressed]="dates().has(d)" [attr.aria-label]="showDate(d)" (click)="toggleDate(d)">{{ +d.slice(8) }}</button>
                    }
                  </div>
                </div>

                <div>
                  <div class="bulk-title">
                    <span>2. Employees ({{ people().size }} selected)</span>
                    <input class="form-control" type="search" style="width: 160px" placeholder="Search..." aria-label="Search employees" autocomplete="off" [value]="search()" (input)="search.set($any($event.target).value)" />
                  </div>
                  <label class="bulk-person" style="font-weight: 700;">
                    <input type="checkbox" [checked]="allShownSelected()" (change)="toggleAllShown()" />
                    {{ search() ? 'All in this search' : 'All employees' }} ({{ shown().length }})
                  </label>
                  <div class="bulk-people">
                    @for (e of shown(); track e.id) {
                      <label class="bulk-person">
                        <input type="checkbox" [checked]="people().has(e.id)" (change)="togglePerson(e.id)" />
                        <span>{{ e.fullName }} <span style="color: var(--muted)">({{ e.employeeCode }})</span></span>
                      </label>
                    } @empty {
                      <div class="bulk-hint">No employee found.</div>
                    }
                  </div>
                </div>
              </div>

              <div class="form-group" style="margin-top: 14px;">
                <label class="form-label">3. Set to <span style="color: var(--danger)">*</span></label>
                <app-select [options]="actions" [value]="action()" (valueChange)="action.set($event)" width="100%" />
                @if (action() === 'FirstHalf' || action() === 'SecondHalf') {
                  <div class="bulk-hint">The employee worked the {{ action() === 'FirstHalf' ? 'first' : 'second' }} half. The times come from each employee's own shift.</div>
                }
              </div>
              @if (action() !== 'Weekend') {
                <label class="bulk-person" style="margin-bottom: 12px;">
                  <input type="checkbox" [checked]="includeDaysOff()" (change)="includeDaysOff.set($any($event.target).checked)" />
                  Also change holidays and week offs
                </label>
              }
              <div class="form-group">
                <label class="form-label">4. Reason <span style="color: var(--danger)">*</span></label>
                <textarea class="form-control" rows="2" maxlength="500" placeholder="Why are you changing these days?" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
              </div>
              <div class="bulk-hint">Approved leave, future dates and days before joining are never changed. A month with finalized payroll cannot be changed.</div>
            }
            @if (error()) {
              <div class="bulk-error" role="alert">{{ error() }}</div>
            }
          </div>
          <div class="modal-footer">
            @if (preview(); as p) {
              <button type="button" class="btn btn-outline" [disabled]="busy()" (click)="preview.set(null); error.set('')">Back</button>
              <button type="button" class="btn btn-primary" [disabled]="busy() || p.appliedCount === 0" (click)="send(false)">{{ busy() ? 'Saving…' : 'Confirm ' + p.appliedCount + ' change(s)' }}</button>
            } @else {
              <button type="button" class="btn btn-outline" (click)="closed.emit()">Cancel</button>
              <button type="button" class="btn btn-primary" [disabled]="busy()" (click)="send(true)">{{ busy() ? 'Checking…' : 'Review changes' }}</button>
            }
          </div>
        } @else {
          <div class="modal-body">
            <div class="table-wrap bulk-list" style="max-height: 60vh;">
              <table>
                <thead><tr><th>When</th><th>By</th><th>Set to</th><th>Dates</th><th>Days</th><th>Reason</th><th></th></tr></thead>
                <tbody>
                  @for (h of history(); track h.id) {
                    <tr>
                      <td>{{ h.createdAtUtc | date: 'd MMM y, h:mm a' }}</td>
                      <td>{{ h.doneBy }}</td>
                      <td>{{ actionLabel(h.action) }}</td>
                      <td>{{ showDate(h.fromDate) }} – {{ showDate(h.toDate) }}</td>
                      <td>{{ h.appliedCount }} for {{ h.employeeCount }} employee(s)</td>
                      <td style="white-space: normal; min-width: 160px;">{{ h.reason }}</td>
                      <td><button type="button" class="btn btn-ghost btn-sm" (click)="toggleDetails(h.id)">{{ openId() === h.id ? 'Hide' : 'Details' }}</button></td>
                    </tr>
                    @if (openId() === h.id) {
                      <tr>
                        <td colspan="7" style="background: var(--bg); white-space: normal; text-align: left;">
                          @for (c of details(); track c.employeeCode + c.date) {
                            <div style="font-size: 12.5px; padding: 2px 0;">{{ c.employeeName }}, {{ showDate(c.date) }}: {{ actionLabel(c.oldStatus) }} → {{ actionLabel(c.newStatus) }}</div>
                          }
                        </td>
                      </tr>
                    }
                  } @empty {
                    <tr><td colspan="7" style="text-align: center; padding: 24px; color: var(--muted);">{{ busy() ? 'Loading…' : 'No bulk changes yet.' }}</td></tr>
                  }
                </tbody>
              </table>
            </div>
          </div>
        }
      </div>
    </div>
  `,
  styles: [
    `
      .bulk-modal { max-width: 860px; width: 100%; }
      .bulk-columns { display: grid; grid-template-columns: 1fr 1fr; gap: 20px; }
      .bulk-columns > div { min-width: 0; }
      .bulk-title { display: flex; justify-content: space-between; align-items: center; gap: 8px; flex-wrap: wrap; font-weight: 700; font-size: 13px; margin-bottom: 8px; }
      .bulk-calendar { display: grid; grid-template-columns: repeat(7, 1fr); gap: 4px; }
      .bulk-weekday { text-align: center; font-size: 11px; font-weight: 700; color: var(--muted); }
      .bulk-day { height: 32px; border: 1px solid var(--border); border-radius: 6px; background: var(--surface); color: var(--text); font-size: 13px; cursor: pointer; }
      .bulk-day.on { background: var(--p); border-color: var(--p); color: #fff; font-weight: 700; }
      .bulk-day:disabled { opacity: 0.4; cursor: default; }
      .bulk-people { max-height: 200px; overflow-y: auto; border: 1px solid var(--border); border-radius: 8px; padding: 4px 8px; margin-top: 4px; }
      .bulk-person { display: flex; align-items: center; gap: 8px; padding: 5px 0; font-size: 13px; cursor: pointer; }
      .bulk-hint { font-size: 12px; color: var(--muted); padding: 4px 0; }
      .bulk-summary { background: var(--p-soft); border-radius: 8px; padding: 12px; font-size: 13.5px; margin-bottom: 12px; }
      .bulk-summary.none { background: var(--warning-soft); }
      .bulk-list { max-height: 260px; overflow: auto; border: 1px solid var(--border); }
      .bulk-list thead th { position: sticky; top: 0; background: var(--surface); z-index: 1; }
      .bulk-list td { font-size: 13px; }
      .bulk-error { background: var(--danger-soft); color: var(--danger-text); border-radius: 8px; padding: 10px 12px; font-size: 13px; font-weight: 600; margin-top: 10px; }
      @media (max-width: 700px) {
        .bulk-columns { grid-template-columns: 1fr; }
      }
    `,
  ],
})
export class BulkAttendanceComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  readonly employees = input<EmployeeListItem[]>([]);
  readonly startMonth = input<string>('');
  readonly startEmployeeId = input<string>('');
  readonly closed = output<void>();
  readonly applied = output<void>();

  protected readonly today = localIsoDate();
  protected readonly showDate = formatDisplayDate;
  protected readonly weekdays = ['S', 'M', 'T', 'W', 'T', 'F', 'S'];
  protected readonly emptySet: ReadonlySet<string> = new Set<string>();
  protected readonly actions: SelectOption[] = [
    { v: '', l: 'Choose an action' },
    { v: 'Present', l: 'Present' },
    { v: 'FirstHalf', l: 'Half Day: First Half' },
    { v: 'SecondHalf', l: 'Half Day: Second Half' },
    { v: 'Absent', l: 'Absent' },
    { v: 'Weekend', l: 'Week Off' },
  ];

  protected readonly view = signal<'form' | 'history'>('form');
  protected readonly month = signal(this.today.slice(0, 7));
  protected readonly dates = signal<ReadonlySet<string>>(this.emptySet);
  protected readonly people = signal<ReadonlySet<string>>(this.emptySet);
  protected readonly search = signal('');
  protected readonly action = signal('');
  protected readonly includeDaysOff = signal(false);
  protected readonly reason = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly preview = signal<BulkAttendanceResult | null>(null);
  protected readonly history = signal<BulkAttendanceHistory[]>([]);
  protected readonly openId = signal('');
  protected readonly details = signal<BulkAttendanceChange[]>([]);

  protected readonly monthDays = computed(() => {
    const [year, month] = this.month().split('-').map(Number);
    return Array.from({ length: new Date(year, month, 0).getDate() }, (_, i) => `${this.month()}-${String(i + 1).padStart(2, '0')}`);
  });
  protected readonly blanks = computed(() => {
    const [year, month] = this.month().split('-').map(Number);
    return Array.from({ length: new Date(year, month - 1, 1).getDay() });
  });
  protected readonly shown = computed(() => {
    const q = this.search().trim().toLowerCase();
    return this.employees().filter((e) => !q || `${e.fullName} ${e.employeeCode} ${e.department ?? ''}`.toLowerCase().includes(q));
  });
  protected readonly allShownSelected = computed(() => this.shown().length > 0 && this.shown().every((e) => this.people().has(e.id)));
  protected readonly skippedGroups = computed(() => {
    const groups = new Map<string, number>();
    for (const s of this.preview()?.skipped ?? []) groups.set(s.why, (groups.get(s.why) ?? 0) + 1);
    return [...groups].map(([why, count]) => ({ why, count }));
  });

  ngOnInit(): void {
    const start = this.startMonth();
    if (/^\d{4}-\d{2}$/.test(start) && start <= this.month()) this.month.set(start);
    if (this.startEmployeeId()) this.people.set(new Set([this.startEmployeeId()]));
  }

  protected actionLabel(status: string): string {
    return { HalfDay: 'Half Day', FirstHalf: 'Half Day (First Half)', SecondHalf: 'Half Day (Second Half)', Weekend: 'Week Off', OnLeave: 'On Leave' }[status] ?? status;
  }

  protected changeMonth(value: string): void {
    if (!/^\d{4}-\d{2}$/.test(value)) return;
    this.month.set(value);
    this.dates.set(this.emptySet);
  }

  protected allDates(): void {
    this.dates.set(new Set(this.monthDays().filter((d) => d <= this.today)));
  }

  protected toggleDate(date: string): void {
    this.dates.set(this.toggled(this.dates(), date));
  }

  protected togglePerson(id: string): void {
    this.people.set(this.toggled(this.people(), id));
  }

  protected toggleAllShown(): void {
    const next = new Set(this.people());
    const remove = this.allShownSelected();
    for (const e of this.shown()) remove ? next.delete(e.id) : next.add(e.id);
    this.people.set(next);
  }

  private toggled(set: ReadonlySet<string>, value: string): ReadonlySet<string> {
    const next = new Set(set);
    if (!next.delete(value)) next.add(value);
    return next;
  }

  protected send(preview: boolean): void {
    const missing =
      this.dates().size === 0 ? 'Choose at least one date.'
      : this.people().size === 0 ? 'Choose at least one employee.'
      : !this.action() ? 'Choose what to set the days to.'
      : this.reason().trim().length < 3 ? 'Write a reason.'
      : '';
    this.error.set(missing);
    if (missing) {
      markAfterFailedCheck();
      return;
    }

    this.busy.set(true);
    this.api
      .bulkAttendance({
        employeeIds: [...this.people()],
        dates: [...this.dates()].sort(),
        action: this.action(),
        reason: this.reason().trim(),
        includeDaysOff: this.includeDaysOff(),
        preview,
      })
      .subscribe({
        next: (result) => {
          this.busy.set(false);
          if (preview) {
            this.preview.set(result);
            return;
          }
          this.toast.show(`${result.appliedCount} day(s) changed.`, 'success');
          this.applied.emit();
          this.closed.emit();
        },
        error: (err) => {
          this.busy.set(false);
          this.error.set(extractApiError(err, 'Could not change the attendance.'));
        },
      });
  }

  protected openHistory(): void {
    this.view.set('history');
    this.busy.set(true);
    this.api.bulkAttendanceHistory().subscribe({
      next: (list) => {
        this.busy.set(false);
        this.history.set(list);
      },
      error: (err) => {
        this.busy.set(false);
        this.toast.show(extractApiError(err, 'Could not load the history.'), 'danger');
      },
    });
  }

  protected toggleDetails(id: string): void {
    if (this.openId() === id) {
      this.openId.set('');
      return;
    }
    this.details.set([]);
    this.openId.set(id);
    this.api.bulkAttendanceDetails(id).subscribe({
      next: (list) => this.openId() === id && this.details.set(list),
      error: (err) => this.toast.show(extractApiError(err, 'Could not load the details.'), 'danger'),
    });
  }
}
