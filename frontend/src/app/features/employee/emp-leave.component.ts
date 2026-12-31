import { UnchangedDirective } from '../../shared/unchanged.directive';
import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { localIsoDate } from '../../core/utils/date.util';
import { ApiService } from '../../core/api/api.service';
import { EmployeeDashboard, LeaveRequest, LeaveType, MonthlyMusterDay } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { ToastService } from '../../core/services/toast.service';
import { UiService } from '../../core/services/ui.service';
import { extractApiError } from '../../core/utils/validation.util';
import { SavedForm } from '../../core/utils/form-changes.util';
import { HALF_DAY_OPTIONS, halfDayLabel, leaveDaysOf } from '../../shared/leave-holiday.util';
import { serverPage } from '../../core/server-page';
import { TablePaginationComponent } from '../../shared/table-pagination.component';
import { SelectComponent, SelectOption } from '../../shared/select.component';

interface LeaveBalance {
  t: string;
  fullName: string;
  bal: number;
  total: number;
  used: number;
  c: string;
  isUnlimited: boolean;
  exhausted: boolean;
  year: number;
  nextYear: number;
}

interface LeaveHistory {
  t: string;
  f: string;
  to: string;
  d: number;
  r: string;
  s: string;
  decisionNote?: string | null;
  half: string;
  api: LeaveRequest;
}

/** My Leave — ported from pages/emp-leave.html. */
@Component({
  selector: 'app-emp-leave',
  imports: [CommonModule, IconDirective, SelectComponent, UnchangedDirective, TablePaginationComponent],
  styles: [
    `
      @media (max-width: 768px) {
        .grid-4 {
          grid-template-columns: repeat(2, 1fr) !important;
          gap: 8px !important;
        }
        .grid-2 {
          grid-template-columns: 1fr !important;
          gap: 12px !important;
        }
      }
    `,
  ],
  template: `
    <div class="flex justify-end items-center" style="margin-bottom: 24px">
      <button class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px" (click)="openApplyModal()">
        <span [appIcon]="'plus'"></span> Apply Leave
      </button>
    </div>

    <div class="grid-4" style="margin-bottom: 15px">
      @for (l of balances(); track l.t) {
        <div
          class="kpi-card"
          [style.background]="l.exhausted ? 'var(--danger-soft)' : 'var(--success-soft)'"
          [style.border-color]="l.exhausted ? 'rgba(239, 68, 68, 0.35)' : 'rgba(16, 185, 129, 0.35)'"
        >
          <div class="flex items-center gap-3" style="margin-bottom: 10px">
            <div
              class="kpi-icon"
              [style.background]="l.exhausted ? 'rgba(239, 68, 68, 0.16)' : 'rgba(16, 185, 129, 0.16)'"
              [style.color]="l.exhausted ? 'var(--danger)' : 'var(--success)'"
              style="margin-bottom: 0"
            >
              <span [appIcon]="'leave'"></span>
            </div>
            <div>
              <div class="kpi-value" [style.color]="l.exhausted ? 'var(--danger-text)' : 'var(--success-text)'" [style.font-size]="l.isUnlimited ? '1.35rem' : null">
                {{ l.isUnlimited ? 'Unlimited' : l.bal }}
              </div>
              <div class="kpi-label">{{ l.fullName }}</div>
            </div>
          </div>
          <div style="font-size: 0.84rem; margin-top: 4px; font-weight: 600;" [style.color]="l.exhausted ? '#b91c1c' : '#166534'">
            @if (l.isUnlimited) {
              No limit · {{ l.used }} used (salary cut/day)
            } @else if (l.exhausted) {
              Exhausted ({{ l.used }} used of {{ l.total }})
            } @else {
              {{ l.used }} used of {{ l.total }}
            }
            @if (l.nextYear) {
              <div>{{ l.nextYear }} day(s) taken from {{ l.year + 1 }}</div>
            }
          </div>
          <div class="progress" style="margin-top: 8px; background: rgba(0, 0, 0, 0.08);">
            <div
              class="progress-bar"
              [style.width.%]="l.isUnlimited ? 100 : (l.total ? Math.min(100, (l.used / l.total) * 100) : 0)"
              [style.background]="l.exhausted ? '#dc2626' : '#16a34a'"
            ></div>
          </div>
        </div>
      }
    </div>

    <div class="grid-2" style="margin-bottom: 15px">
      <div class="card">
        <div class="card-header" style="margin-bottom: 12px; display: flex; justify-content: space-between; align-items: center; gap: 8px;">
          <div class="card-title">Leave Calendar · {{ monthLabel() }}</div>
          <div style="display: flex; align-items: center; gap: 8px;">
            <div style="display: inline-flex; align-items: center; border: 1px solid var(--border); border-radius: 8px; overflow: hidden;">
              <button type="button" class="btn btn-ghost btn-sm" style="border-radius: 0; border-right: 1px solid var(--border);" aria-label="Previous month" (click)="moveMonth(-1)">‹</button>
              <span style="padding: 0 10px; font-size: 12.5px; font-weight: 600; color: var(--text);">{{ monthLabel() }}</span>
              <button type="button" class="btn btn-ghost btn-sm" style="border-radius: 0; border-left: 1px solid var(--border);" aria-label="Next month" (click)="moveMonth(1)">›</button>
            </div>
            <button type="button" class="btn btn-outline btn-sm" (click)="month.set(thisMonth)">Today</button>
          </div>
        </div>
        <div class="card-body" style="padding-top: 0">
          <div style="display: grid; grid-template-columns: repeat(7, 1fr); gap: 4px; text-align: center">
            @for (d of weekDays; track $index) {
              <div style="font-size: 0.86rem; font-weight: 700; color: var(--muted); padding: 6px 0">{{ d }}</div>
            }
            @for (blank of blanks(); track $index) {
              <div></div>
            }
            @for (day of calendar(); track day.d) {
              <div
                style="padding: 6px 4px; border-radius: 8px; font-size: 0.8rem; font-weight: 500"
                [style.background]="dayBg(day)"
                [style.color]="dayColor(day)"
                [title]="day.title"
              >
                {{ day.d }}
              </div>
            }
          </div>
          <div style="display: flex; gap: 14px; margin-top: 12px; font-size: 0.75rem">
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(37,99,235,.4); display: inline-block"></span>On Leave</span>
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(239,68,68,.4); display: inline-block"></span>Holiday</span>
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: var(--border-strong); display: inline-block"></span>Week Off</span>
          </div>
        </div>
      </div>

      <div class="card">
        <div class="card-header" style="margin-bottom: 12px"><div class="card-title">Leave History</div></div>
        <div class="card-body" style="padding-top: 0">
          @for (r of history(); track r.api.id) {
            <div style="padding: 11px 0; border-bottom: 1px solid var(--border)">
              <div style="display: flex; justify-content: space-between; margin-bottom: 3px">
                <div style="font-size: 13px; font-weight: 700">{{ r.t }}</div>
                <span class="badge" [class]="historyClass(r.s)">{{ r.s }}</span>
              </div>
              <div style="display: flex; justify-content: space-between; align-items: center; gap: 8px">
                <div style="font-size: 13px; color: var(--muted)">{{ r.f }} – {{ r.to }} · {{ r.d }}d{{ r.half }} · {{ r.r }}</div>
                @if (canEdit(r.api)) {
                  <button type="button" class="btn btn-ghost btn-sm" aria-label="Edit leave" title="Edit leave" (click)="openEdit(r.api)"><span [appIcon]="'edit'"></span></button>
                }
              </div>
              @if (r.s === 'Rejected' && r.decisionNote) {
                <div style="margin-top: 5px; font-size: 12px; color: var(--danger); background: rgba(239, 68, 68, 0.08); border: 1px solid rgba(239, 68, 68, 0.2); border-radius: 6px; padding: 6px 10px;">
                  <strong style="display: block; margin-bottom: 2px;">Rejection Reason:</strong>
                  {{ r.decisionNote }}
                </div>
              }
            </div>
          } @empty {
            <div style="padding: 20px 0; text-align: center; font-size: 13px; color: var(--muted)">No leave requests yet.</div>
          }
          <app-table-pagination [total]="requests.total()" [page]="historyPage()" (pageChange)="historyPage.set($event)" />
        </div>
      </div>
    </div>

    @if (ui.isOpen('applyModal')) {
      <div class="modal-overlay open" (click)="ui.onOverlayClick($event, 'applyModal')">
        <div class="modal" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700">{{ editing() ? 'Edit Leave' : 'Apply for Leave' }}</div>
            <button class="btn btn-ghost btn-sm" (click)="ui.close('applyModal')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            @if (balances().length > 0) {
              <div style="display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 12px;">
                @for (b of balances(); track b.t) {
                  <span
                    class="badge"
                    [style.background]="b.exhausted ? 'var(--danger-soft)' : 'var(--success-soft)'"
                    [style.color]="b.exhausted ? 'var(--danger-text)' : 'var(--success-text)'"
                    [style.border]="b.exhausted ? '1px solid rgba(239, 68, 68, 0.35)' : '1px solid rgba(16, 185, 129, 0.35)'"
                    style="font-size: 11px; padding: 3px 8px; border-radius: 999px; font-weight: 600;"
                  >
                    {{ b.fullName }}: {{ b.isUnlimited ? 'Unlimited' : (b.exhausted ? '0 left (Exhausted)' : b.bal + ' left') }}
                  </span>
                }
              </div>
            }
            <div class="form-group">
              <label class="form-label">Leave Type</label>
              <app-select [options]="typeOptions()" [value]="type()" (valueChange)="type.set($event)" width="100%" />
              @if (typeOptions().length === 0) {
                <div style="font-size: 11.5px; color: var(--danger); margin-top: 4px; font-weight: 600;">
                  All paid leave quotas are exhausted.
                </div>
              }
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">From Date</label>
                <input 
                  class="form-control" 
                  type="date" 
                  [value]="from()" 
                  [min]="todayIso"
                  (input)="onFromDateChange($any($event.target).value)" 
                />
              </div>
              <div class="form-group">
                <label class="form-label">To Date</label>
                <input class="form-control" type="date" [value]="to()" [min]="from() || todayIso" (input)="to.set($any($event.target).value)" />
              </div>
            </div>
            @if (from() === to() && holidaySummary().leaveDays > 0) {
              <div class="form-group">
                <label class="form-label">Duration</label>
                <app-select [options]="halfDayOptions" [value]="half()" (valueChange)="half.set($event)" width="100%" />
              </div>
            }
            @if (holidaySummary().allHolidays) {
              <div style="background: rgba(239,68,68,0.08); border: 1px solid rgba(239,68,68,0.35); border-radius: 8px; padding: 10px 12px; margin-bottom: 12px; font-size: 12px; color: var(--danger-text, #b91c1c); font-weight: 600;">
                Cannot apply: All selected dates are already company holiday(s) ({{ holidaySummary().overlappingHolidayLabels.join(', ') }}).
              </div>
            } @else if (holidaySummary().leaveDays > 0) {
              <div style="font-size: 12px; color: var(--p); font-weight: 600; margin-bottom: 12px; display: flex; align-items: center; gap: 6px; flex-wrap: wrap;">
                <span [appIcon]="'clock'"></span>
                <span>Duration: {{ requestDays() }} working day(s)</span>
                @if (holidaySummary().weekOffDays > 0) {
                  <span style="color: var(--muted); font-weight: 500;">({{ holidaySummary().weekOffDays }} weekly off(s) not counted)</span>
                }
                @if (holidaySummary().holidayDays > 0) {
                  <span style="color: var(--muted); font-weight: 500;">({{ holidaySummary().holidayDays }} holiday day(s) excluded: {{ holidaySummary().overlappingHolidayLabels.join(', ') }})</span>
                }
              </div>
            }
            <div class="form-group">
              <label class="form-label">Reason</label>
              <textarea class="form-control" rows="3" placeholder="Reason for leave..." [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button class="btn btn-outline" (click)="ui.close('applyModal')">Cancel</button>
            <button class="btn btn-primary" [unchanged]="!!editing() && !savedRequest.changed(requestValues())" (click)="submit()">{{ editing() ? 'Save Changes' : 'Submit' }}</button>
          </div>
        </div>
      </div>
    }
  `,
})
export class EmpLeaveComponent implements OnInit {
  protected readonly Math = Math;
  protected readonly ui = inject(UiService);
  private readonly toast = inject(ToastService);
  private readonly api = inject(ApiService);
  private readonly confirmDialog = inject(ConfirmDialogService);

  protected readonly weekDays = ['S', 'M', 'T', 'W', 'T', 'F', 'S'];

  protected readonly types = signal<LeaveType[]>([]);
  protected readonly dashboard = signal<EmployeeDashboard | null>(null);
  private readonly employeeId = computed(() => this.dashboard()?.employeeId ?? '');
  protected readonly historyPage = signal(1);
  /** Leave history, newest first, a page at a time. */
  protected readonly requests = serverPage({
    page: this.historyPage,
    active: computed(() => !!this.employeeId()),
    query: computed(() => ({ employeeId: this.employeeId() })),
    fetch: ({ employeeId }, page, pageSize) => this.api.page<LeaveRequest>(`/leave/requests/employee/${employeeId}`, { page, pageSize }),
  });
  protected readonly half = signal('');
  protected readonly halfDayOptions: SelectOption[] = HALF_DAY_OPTIONS;
  protected readonly editing = signal<LeaveRequest | null>(null);
  protected readonly isHalfDay = computed(() => !!this.half() && this.from() === this.to());
  protected readonly requestDays = computed(() => (this.isHalfDay() ? 0.5 : this.holidaySummary().leaveDays));

  protected readonly balances = computed<LeaveBalance[]>(() =>
    (this.dashboard()?.leaveBalances ?? []).map((b) => {
      const isUnlimited = !!b.isUnlimited || b.isPaid === false || b.type.toLowerCase().includes('unpaid');
      return {
        t: b.type.replace(/ Leave$/, ''),
        fullName: b.type,
        bal: b.balance,
        total: b.total,
        used: b.used,
        c: b.color,
        isUnlimited,
        exhausted: !isUnlimited && b.balance <= 0,
        year: b.year ?? new Date().getFullYear(),
        nextYear: b.usedNextYear ?? 0,
      };
    }),
  );

  protected readonly typeOptions = computed<SelectOption[]>(() => {
    const bals = this.balances();
    return this.types()
      .filter((t) => {
        if (!t.isPaid || t.name.toLowerCase().includes('unpaid') || t.id === this.editing()?.leaveTypeId) return true;
        const match = bals.find((b) => b.fullName.toLowerCase() === t.name.toLowerCase());
        return match ? match.bal > 0 : t.maxDaysPerYear > 0;
      })
      .map((t) => {
        const isUnlimited = !t.isPaid || t.name.toLowerCase().includes('unpaid');
        const match = bals.find((b) => b.fullName.toLowerCase() === t.name.toLowerCase());
        const suffix = isUnlimited
          ? 'No limit — salary cut/day'
          : `${match ? match.bal : t.maxDaysPerYear} days available`;
        return {
          v: t.id,
          l: `${t.name} (${suffix})`,
          bg: 'var(--success-soft)',
          color: 'var(--success-text)',
        };
      });
  });

  protected readonly thisMonth = localIsoDate().slice(0, 7);
  protected readonly month = signal(this.thisMonth);
  private readonly monthDays = signal<MonthlyMusterDay[]>([]);
  private readonly monthLeaves = signal<LeaveRequest[]>([]);
  private readonly loadShownMonth = effect(() => {
    this.month();
    if (this.employeeId()) untracked(() => this.loadMonth());
  });

  protected readonly monthLabel = computed(() =>
    new Date(`${this.month()}-01T00:00:00`).toLocaleDateString('en-US', { month: 'long', year: 'numeric' }),
  );
  protected readonly blanks = computed(() => Array.from({ length: new Date(`${this.month()}-01T00:00:00`).getDay() }, (_, i) => i));

  /** Week offs and holidays come from the server, so they follow this employee's own shift. */
  protected readonly calendar = computed(() =>
    this.monthDays().map((day) => {
      const holiday = day.status === 'Holiday';
      const weekend = !holiday && !!day.isWeekOff;
      const request = this.monthLeaves().find((r) => r.fromDate.slice(0, 10) <= day.date && r.toDate.slice(0, 10) >= day.date);
      const leave = !!request && !holiday && !weekend;
      return {
        d: Number(day.date.slice(8, 10)),
        weekend,
        leave,
        holiday,
        title: holiday ? day.dayLabel : weekend ? 'Week off' : leave ? `${request.leaveType} (${request.status})` : '',
      };
    }),
  );

  protected moveMonth(by: number): void {
    const [year, month] = this.month().split('-').map(Number);
    this.month.set(localIsoDate(new Date(year, month - 1 + by, 1)).slice(0, 7));
  }

  private loadMonth(): void {
    const shown = this.month();
    const [year, month] = shown.split('-').map(Number);
    const employeeId = this.employeeId();
    this.api.muster(employeeId, year, month).subscribe({
      next: (days) => this.month() === shown && this.monthDays.set(days),
      error: () => {},
    });
    const last = localIsoDate(new Date(year, month, 0));
    this.api.leaveRequestsForEmployee(employeeId, { from: `${shown}-01`, to: last }).subscribe({
      next: (list) => this.month() === shown && this.monthLeaves.set(list.filter((r) => r.status === 'Pending' || r.status === 'Approved')),
      error: () => {},
    });
  }

  protected readonly history = computed<LeaveHistory[]>(() =>
    this.requests.rows().map((r) => ({
      t: r.leaveType,
      f: this.shortDate(r.fromDate),
      to: this.shortDate(r.toDate),
      d: r.days,
      r: r.reason || '—',
      s: r.status,
      decisionNote: r.decisionNote,
      half: r.isHalfDay ? ` (${halfDayLabel(r.halfDaySession)})` : '',
      api: r,
    })),
  );

  protected readonly todayIso = localIsoDate();
  protected readonly type = signal('');
  protected readonly from = signal(this.todayIso);
  protected readonly to = signal(this.todayIso);
  protected readonly reason = signal('');
  protected readonly holidaySummary = leaveDaysOf(
    computed(() => ({ open: this.ui.isOpen('applyModal'), from: this.from(), to: this.to(), employeeId: '' })),
  );

  /** Only while it waits for a decision. An approved leave is final. */
  protected canEdit(r: LeaveRequest): boolean {
    return r.status === 'Pending';
  }

  protected readonly savedRequest = new SavedForm();

  protected requestValues(): unknown {
    return [this.type(), this.from(), this.to(), this.half(), this.reason()];
  }

  protected openEdit(r: LeaveRequest): void {
    this.openApplyModal();
    this.editing.set(r);
    if (r.leaveTypeId) this.type.set(r.leaveTypeId);
    this.from.set(r.fromDate.slice(0, 10));
    this.to.set(r.toDate.slice(0, 10));
    this.half.set(r.isHalfDay ? (r.halfDaySession ?? '') : '');
    this.reason.set(r.reason);
    this.savedRequest.set(this.requestValues());
  }

  protected openApplyModal(): void {
    if (this.editing()) {
      this.editing.set(null);
      this.from.set(this.todayIso);
      this.to.set(this.todayIso);
      this.half.set('');
      this.reason.set('');
      this.type.set(this.typeOptions()[0]?.v ?? '');
    }
    this.ui.open('applyModal');
  }

  protected onFromDateChange(val: string): void {
    this.from.set(val);
    if (this.to() && this.to() < val) {
      this.to.set(val);
    }
  }

  ngOnInit(): void {
    this.api.leaveTypes().subscribe({
      next: (types) => {
        this.types.set(types);
        if (types.length > 0) this.type.set(types[0].id);
      },
      error: () => {
        /* API offline — no leave types. */
      },
    });

    this.reload();
  }

  private reload(): void {
    this.api.dashboardMe().subscribe({
      next: (dashboard) => {
        this.dashboard.set(dashboard);
        const avail = this.typeOptions();
        if (avail.length > 0 && !avail.some((o) => o.v === this.type())) {
          this.type.set(avail[0].v);
        } else if (avail.length === 0) {
          this.type.set('');
        }
        this.requests.reload();
        this.loadMonth();
      },
      error: () => {
        /* API offline — no balances. */
      },
    });
  }

  protected dayBg(day: { weekend: boolean; leave: boolean; holiday: boolean }): string {
    if (day.holiday) return 'rgba(239,68,68,.15)';
    if (day.leave) return 'rgba(37,99,235,.15)';
    return day.weekend ? 'var(--surface-3)' : 'transparent';
  }

  protected dayColor(day: { weekend: boolean; leave: boolean; holiday: boolean }): string {
    if (day.holiday) return 'var(--danger)';
    if (day.leave) return 'var(--p)';
    return day.weekend ? 'var(--light)' : 'var(--text)';
  }

  protected historyClass(s: string): string {
    return `badge-${s === 'Approved' ? 'success' : s === 'Rejected' ? 'danger' : 'warning'}`;
  }

  protected async submit(): Promise<void> {
    const employeeId = this.dashboard()?.employeeId;
    if (!employeeId) {
      this.toast.show('Your profile is still loading — please try again.', 'danger');
      return;
    }

    if (!this.type() || !this.from() || !this.to()) {
      this.toast.show('Please choose a leave type and both dates.', 'danger');
      return;
    }

    if (!this.reason() || !this.reason().trim()) {
      this.toast.show('Enter the reason first', 'danger');
      return;
    }

    if (this.to() < this.from()) {
      this.toast.show('End date cannot be earlier than start date.', 'danger');
      return;
    }

    const summary = this.holidaySummary();
    if (summary.allHolidays) {
      await this.confirmDialog.alert({
        title: 'Holiday Period Selected',
        message: `Cannot apply for leave on company holiday period (${summary.overlappingHolidayLabels.join(', ')}). Leave cannot be submitted for dates that are already company holidays.`,
        tone: 'danger',
      });
      return;
    }

    const chosenType = this.types().find((t) => t.id === this.type());
    const days = this.requestDays();
    const matchedBal = this.balances().find((b) => chosenType && b.fullName.toLowerCase() === chosenType.name.toLowerCase());
    if (!this.editing() && matchedBal && !matchedBal.isUnlimited && days > matchedBal.bal) {
      await this.confirmDialog.alert({
        title: 'Insufficient Leave Balance',
        message: `You have ${matchedBal.bal} day(s) of ${matchedBal.fullName} remaining, but requested ${days} day(s). Please select Unpaid Leave (one day's salary deducted per day) or reduce your dates.`,
        tone: 'warning',
      });
      return;
    }

    const body = {
      leaveTypeId: this.type(),
      fromDate: this.from(),
      toDate: this.to(),
      isHalfDay: this.isHalfDay(),
      halfDaySession: this.isHalfDay() ? this.half() : null,
      reason: this.reason().trim(),
    };
    const editing = this.editing();

    (editing ? this.api.updateLeaveRequest(editing.id, body) : this.api.createLeaveRequest({ employeeId, ...body }))
      .subscribe({
        next: () => {
          this.ui.close('applyModal');
          this.toast.show(editing ? 'Leave request changed.' : 'Leave submitted!');
          this.editing.set(null);
          this.reason.set('');
          this.half.set('');
          this.reload();
        },
        error: async (error) => {
          const reasonErr = error?.error?.errors?.Reason?.[0] || error?.error?.errors?.reason?.[0];
          if (reasonErr || !this.reason()?.trim() || error?.error?.title === 'Enter the reason first' || error?.error?.detail === 'Enter the reason first') {
            this.toast.show('Enter the reason first', 'danger');
            return;
          }
          const msg = extractApiError(error, 'Could not submit the leave request.');
          if (msg.toLowerCase().includes('holiday')) {
            await this.confirmDialog.alert({
              title: 'Leave Request Rejected',
              message: msg,
              tone: 'danger',
            });
            return;
          }
          if (msg.toLowerCase().includes('insufficient')) {
            await this.confirmDialog.alert({
              title: 'Insufficient Leave Balance',
              message: msg,
              tone: 'warning',
            });
            return;
          }
          this.toast.show(msg, 'danger');
        },
      });
  }

  private shortDate(value: string): string {
    return new Date(value).toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
  }
}
