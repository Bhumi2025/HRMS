import { forkJoin } from 'rxjs';
import { formatDisplayDate, localIsoDate } from '../../core/utils/date.util';
import { downloadCsv } from '../../core/utils/csv.util';
import { CommonModule } from '@angular/common';
import { AfterViewInit, Component, ElementRef, OnInit, computed, effect, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import Chart from 'chart.js/auto';
import { ApiService } from '../../core/api/api.service';
import { AttendanceRecord, EmployeeDashboard, MonthlyMusterDay } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { SessionService } from '../../core/services/session.service';
import { ThemeService } from '../../core/services/theme.service';
import { ToastService } from '../../core/services/toast.service';
import { extractApiError } from '../../core/utils/validation.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { Time12hPickerComponent, normalizeTime24h } from '../../shared/time-12h-picker.component';

interface LogRow {
  date: string;
  d: string;
  day: string;
  in: string;
  out: string;
  brk: string;
  hrs: string;
  s: string;
}

interface CalendarDay {
  d: number;
  weekend: boolean;
  late: boolean;
  absent: boolean;
  present: boolean;
  halfDay: boolean;
  scheduled: boolean;
  notEmployed: boolean;
}

/** My Attendance — ported from pages/emp-attendance.html. */
@Component({
  selector: 'app-emp-attendance',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, SelectComponent, Time12hPickerComponent],
  template: `
    <div class="grid-2" style="margin-bottom: 15px">
      <!-- 1. Left Card: Attendance Trend Graph & Bottom Weekly 2D Tracker -->
      <div class="card">
        <div class="card-header trend-header">
          <div>
            <div class="card-title">Attendance Trend</div>
            <div class="card-subtitle">{{ trendViewMode() === 'month' ? ('Month-wise View · ' + selectedMonthLabel()) : ('Weekly Cycle · ' + weekDateRangeLabel()) }}</div>
          </div>
          <div class="trend-controls">
            @if (trendViewMode() === 'month') {
              <app-select width="122px" [options]="monthOnlyOptions" [value]="selectedMonthNum()" (valueChange)="onMonthPartChange($event)" />
              <app-select width="88px" [options]="yearSelectOptions()" [value]="selectedYearNum()" (valueChange)="onYearPartChange($event)" />
            }
            <div class="trend-toggle-group">
              <button type="button" class="trend-toggle-btn" [class.active]="trendViewMode() === 'month'" (click)="setViewMode('month')">Month View</button>
              <button type="button" class="trend-toggle-btn" [class.active]="trendViewMode() === 'week'" (click)="setViewMode('week')">Week View</button>
            </div>
          </div>
        </div>

        <div class="card-body" style="padding-top: 4px;">
          <!-- KPI Summary Strip -->
          <div class="trend-kpi-bar">
            <span class="kpi-chip chip-present"><span class="dot"></span> Present: <strong>{{ musterStats().present }}d</strong></span>
            <span class="kpi-chip chip-late"><span class="dot"></span> Late: <strong>{{ musterStats().late }}d</strong></span>
            <span class="kpi-chip chip-halfday"><span class="dot"></span> Half Day: <strong>{{ musterStats().halfDay }}d</strong></span>
            <span class="kpi-chip chip-absent"><span class="dot"></span> Absent: <strong>{{ musterStats().absent }}d</strong></span>
            <span class="kpi-chip chip-hours"><span class="dot"></span> Hours: <strong>{{ musterStats().totalHours }}h</strong></span>
            <span class="kpi-chip" style="margin-left: auto; color: var(--muted);"><span style="border-top: 2px dashed #94a3b8; width: 14px; display: inline-block; vertical-align: middle; margin-right: 4px;"></span> Standard (8h)</span>
          </div>

          <!-- Trend Chart Canvas -->
          <div style="position: relative; height: 230px;">
            <canvas #trendChart></canvas>
          </div>
        </div>
      </div>
      <div class="card">
        <div class="card-header" style="margin-bottom: 12px">
          <div class="card-title">Monthly Summary</div>
          <div style="display: flex; gap: 6px; align-items: center;">
            <app-select
              width="122px"
              [options]="monthOnlyOptions"
              [value]="selectedMonthNum()"
              (valueChange)="onMonthPartChange($event)"
            />
            <app-select
              width="88px"
              [options]="yearSelectOptions()"
              [value]="selectedYearNum()"
              (valueChange)="onYearPartChange($event)"
            />
          </div>
        </div>
        <div class="card-body" style="padding-top: 0">
          <div style="display: grid; grid-template-columns: repeat(7, 1fr); gap: 4px; text-align: center; margin-bottom: 8px">
            @for (d of weekDays; track $index) {
              <div style="font-size: 12px; font-weight: 700; color: var(--muted); padding: 4px 0">{{ d }}</div>
            }
            @for (blank of blanks(); track $index) {
              <div></div>
            }
            @for (day of calendar(); track day.d) {
              <div
                style="padding: 5px 2px; border-radius: 6px; font-size: 12px; font-weight: 600; cursor: pointer"
                [style.background]="dayBg(day)"
                [style.color]="dayColor(day)"
              >
                {{ day.d }}
              </div>
            }
          </div>
          <div style="display: flex; gap: 12px; margin-top: 8px; font-size: 12px">
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(16,185,129,.5); display: inline-block"></span>Present</span>
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(239,68,68,.5); display: inline-block"></span>Absent</span>
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(245,158,11,.5); display: inline-block"></span>Late</span>
            <span style="display: flex; align-items: center; gap: 4px"><span style="width: 8px; height: 8px; border-radius: 2px; background: rgba(249,115,22,.5); display: inline-block"></span>Half Day</span>
          </div>
        </div>
      </div>
    </div>

    <div class="card">
      <div class="card-header" style="margin-bottom: 12px">
        <div class="card-title">Attendance Log</div>
        <div style="display: flex; gap: 8px; flex-wrap: wrap; align-items: center;">
          <app-select
            width="122px"
            [options]="monthOnlyOptions"
            [value]="selectedMonthNum()"
            (valueChange)="onMonthPartChange($event)"
          />
          <app-select
            width="88px"
            [options]="yearSelectOptions()"
            [value]="selectedYearNum()"
            (valueChange)="onYearPartChange($event)"
          />
          <button type="button" class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px" (click)="openRegModal()">
            <span [appIcon]="'plus'"></span> Request Regularization
          </button>
          <button class="btn btn-outline btn-sm" style="display: flex; align-items: center; gap: 6px" (click)="exportCsv()">
            <span [appIcon]="'download'"></span> Export
          </button>
        </div>
      </div>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th>Date</th>
              <th>Day</th>
              <th>Check In</th>
              <th>Check Out</th>
              <th>Break</th>
              <th>Work Hours</th>
              <th>Status</th>
            </tr>
          </thead>
          <tbody>
            @for (r of paginatedLog(); track r.d) {
              <tr>
                <td style="font-weight: 600">{{ r.d }}</td>
                <td style="color: var(--text)">{{ r.day }}</td>
                <td>{{ r.in }}</td>
                <td>{{ r.out }}</td>
                <td style="color: var(--warning); font-weight: 600">{{ r.brk }}</td>
                <td style="font-weight: 600">{{ r.hrs }}</td>
                <td><span class="badge" [class]="logClass(r.s)">{{ r.s }}</span></td>
              </tr>
            } @empty {
              <tr>
                <td colspan="7" style="text-align: center; color: var(--muted); padding: 20px;">
                  No attendance records found for this period.
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <app-table-pagination [total]="log().length" [page]="logPage()" (pageChange)="logPage.set($event)" />
    </div>

    @if (showRegModal()) {
      <div class="modal-overlay open" (click)="showRegModal.set(false)">
        <div class="modal" style="max-width: 480px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">Request Attendance Regularization</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="showRegModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group">
              <label class="form-label">Employee</label>
              <input class="form-control" type="text" [value]="session.user()?.name || 'Employee'" disabled readonly style="font-weight: 600;" />
            </div>
            <div class="grid-2" style="gap: 12px;">
              <div class="form-group">
                <label class="form-label">Date <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="date" [(ngModel)]="regForm.date" />
              </div>
              <div class="form-group">
                <label class="form-label">Type <span style="color: var(--danger)">*</span></label>
                <app-select width="100%" [options]="regShiftModeOptions" [(ngModel)]="regForm.shiftMode" />
              </div>
            </div>
            @if (regForm.shiftMode !== 'Weekend' && regForm.shiftMode !== 'Absent') {
              <div class="grid-2" style="gap: 12px;">
                <div class="form-group">
                  <label class="form-label">Check-In Time <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="regForm.inTime" />
                </div>
                <div class="form-group">
                  <label class="form-label">Check-Out Time <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="regForm.outTime" />
                </div>
              </div>
            }
            <div class="form-group">
              <label class="form-label">Reason <span style="color: var(--danger)">*</span></label>
              <textarea class="form-control" rows="3" [(ngModel)]="regForm.reason" placeholder="Reason for missed punch or regularization..."></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="showRegModal.set(false)">Cancel</button>
            <button type="button" class="btn btn-primary" [disabled]="submittingReg()" (click)="submitRegModal()">
              {{ submittingReg() ? 'Submitting...' : 'Submit Request' }}
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .trend-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 8px;
      }
      .trend-controls {
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
      }
      .trend-toggle-group {
        display: flex;
        background: var(--bg);
        padding: 2px;
        border-radius: 6px;
        border: 1px solid var(--border);
        gap: 2px;
      }
      .trend-toggle-btn {
        border: none;
        background: transparent;
        color: var(--muted);
        font-size: 11px;
        font-weight: 600;
        padding: 3px 9px;
        border-radius: 4px;
        cursor: pointer;
        transition: all 0.15s ease;
      }
      .trend-toggle-btn.active {
        background: var(--primary, #2563eb);
        color: #ffffff;
        box-shadow: 0 1px 3px rgba(0, 0, 0, 0.12);
      }
      .trend-toggle-btn:hover:not(.active) {
        color: var(--text);
      }
      .trend-kpi-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        margin-bottom: 8px;
        padding-bottom: 6px;
        border-bottom: 1px dashed var(--border);
      }
      .kpi-chip {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        font-size: 11px;
        padding: 2px 7px;
        border-radius: 4px;
        background: var(--bg);
        color: var(--text);
      }
      .kpi-chip .dot {
        width: 6px;
        height: 6px;
        border-radius: 50%;
      }
      .chip-present .dot { background: #10b981; }
      .chip-late .dot { background: #f59e0b; }
      .chip-halfday .dot { background: #f97316; }
      .chip-absent .dot { background: #ef4444; }
      .chip-hours .dot { background: #8b5cf6; }

      @media (max-width: 768px) {
        .grid-2 {
          grid-template-columns: 1fr !important;
          gap: 12px !important;
        }
        .trend-header {
          flex-direction: column;
          align-items: flex-start;
          gap: 8px;
        }
        .trend-toggle-group {
          align-self: flex-start;
        }
        .card-header {
          flex-direction: column;
          align-items: flex-start;
          gap: 8px;
        }
        .card-header select {
          width: 100% !important;
        }
      }
    `,
  ],
})
export class EmpAttendanceComponent implements OnInit, AfterViewInit {
  private readonly toast = inject(ToastService);
  private readonly api = inject(ApiService);
  private readonly theme = inject(ThemeService);
  private readonly trendCanvas = viewChild<ElementRef<HTMLCanvasElement>>('trendChart');

  private trendChart?: Chart;
  private renderScheduled = false;

  constructor() {
    effect(() => {
      const dark = this.theme.mode() === 'dark';
      if (!this.trendChart) return;
      const gridColor = dark ? 'rgba(148, 163, 184, 0.14)' : 'rgba(15, 23, 42, 0.06)';
      const tickColor = dark ? '#94a3b8' : '#64748b';
      const scales = this.trendChart.options.scales as any;
      if (scales?.x?.ticks) scales.x.ticks.color = tickColor;
      if (scales?.y?.ticks) scales.y.ticks.color = tickColor;
      if (scales?.y?.grid) scales.y.grid.color = gridColor;
      this.trendChart.update('none');
    });
  }

  protected readonly weekDays = ['S', 'M', 'T', 'W', 'T', 'F', 'S'];

  protected readonly dashboard = signal<EmployeeDashboard | null>(null);
  protected readonly muster = signal<MonthlyMusterDay[]>([]);
  /** The days of this week. They can lie in two months, whatever month is chosen above. */
  private readonly weekMuster = signal<MonthlyMusterDay[]>([]);
  protected readonly log = signal<LogRow[]>([]);
  protected readonly logPage = signal(1);
  protected readonly paginatedLog = computed(() => paginateSlice(this.log(), this.logPage()));
  protected readonly trendViewMode = signal<'month' | 'week'>('month');

  protected setViewMode(mode: 'month' | 'week'): void {
    this.trendViewMode.set(mode);
    if (mode === 'week') this.loadWeek();
    this.scheduleRender();
  }

  // Default to current year-month
  protected readonly selectedMonth = signal<string>(EmpAttendanceComponent.currentYearMonth());

  protected readonly selectedMonthLabel = computed(() => {
    const val = this.selectedMonth();
    if (!val) return '';
    const [y, m] = val.split('-').map(Number);
    const d = new Date(y, (m || 1) - 1, 1);
    return d.toLocaleDateString('en-US', { month: 'long', year: 'numeric' });
  });

  protected readonly musterStats = computed(() => {
    const list = this.trendViewMode() === 'week' ? this.weekMuster() : this.muster();
    const present = list.filter((d) => d.status === 'Present' || d.status === 'Remote' || d.status === 'LeftEarly').length;
    const late = list.filter((d) => d.status === 'Late').length;
    const halfDay = list.filter((d) => d.status === 'HalfDay').length;
    const absent = list.filter((d) => d.status === 'Absent').length;
    const totalHours = Math.round(list.reduce((sum, d) => sum + (d.workHours || 0), 0) * 10) / 10;
    return { present, late, halfDay, absent, totalHours };
  });

  protected readonly weeklyStripDays = computed(() => {
    const musterList = this.weekMuster();
    const today = new Date();
    const dayOfWeek = today.getDay(); // 0: Sun, 1: Mon, ..., 5: Fri, 6: Sat
    // Saturday to Friday cycle matching Image 2
    const diffToSat = (dayOfWeek + 1) % 7;
    const startSat = new Date(today);
    startSat.setDate(today.getDate() - diffToSat);

    const dayNames = ['Sat', 'Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri'];
    const days = [];

    for (let i = 0; i < 7; i++) {
      const d = new Date(startSat);
      d.setDate(startSat.getDate() + i);
      const y = d.getFullYear();
      const m = String(d.getMonth() + 1).padStart(2, '0');
      const dayNum = String(d.getDate()).padStart(2, '0');
      const dateStr = `${y}-${m}-${dayNum}`;
      const isToday = d.toDateString() === today.toDateString();

      const found = musterList.find((item) => item.date === dateStr);
      let status = found?.status || 'Scheduled';
      let workHours = found?.workHours ?? 0;
      let inTime = found?.checkIn ?? null;
      let outTime = found?.checkOut ?? null;

      days.push({
        dayName: dayNames[i],
        dayNum: d.getDate(),
        dateStr,
        isToday,
        status,
        workHours,
        inTime,
        outTime,
      });
    }

    return days;
  });

  protected readonly weekDateRangeLabel = computed(() => {
    const days = this.weeklyStripDays();
    if (!days.length) return '';
    const first = days[0];
    const last = days[days.length - 1];
    return `${first.dayName} (${first.dayNum}) - ${last.dayName} (${last.dayNum})`;
  });

  protected readonly selectedMonthDate = computed(() => {
    const val = this.selectedMonth();
    if (!val) return new Date();
    const [y, m] = val.split('-').map(Number);
    return new Date(y, (m || 1) - 1, 1);
  });

  protected readonly blanks = computed(() => {
    const d = this.selectedMonthDate();
    return Array.from({ length: new Date(d.getFullYear(), d.getMonth(), 1).getDay() }, (_, i) => i);
  });

  protected readonly monthOptions = computed(() => {
    const now = new Date();
    return Array.from({ length: 12 }, (_, i) => {
      const date = new Date(now.getFullYear(), now.getMonth() - i, 1);
      const val = `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}`;
      const label = `${date.toLocaleDateString('en-US', { month: 'long' })} ${date.getFullYear()}`;
      return { value: val, label };
    });
  });

  protected readonly selectedMonthNum = computed(() => this.selectedMonth().slice(5, 7) || '01');
  protected readonly selectedYearNum = computed(() => this.selectedMonth().slice(0, 4) || String(new Date().getFullYear()));

  protected readonly monthOnlyOptions: SelectOption[] = [
    { v: '01', l: 'January' },
    { v: '02', l: 'February' },
    { v: '03', l: 'March' },
    { v: '04', l: 'April' },
    { v: '05', l: 'May' },
    { v: '06', l: 'June' },
    { v: '07', l: 'July' },
    { v: '08', l: 'August' },
    { v: '09', l: 'September' },
    { v: '10', l: 'October' },
    { v: '11', l: 'November' },
    { v: '12', l: 'December' },
  ];

  protected readonly yearSelectOptions = computed<SelectOption[]>(() => {
    const currentYear = new Date().getFullYear();
    return [currentYear - 2, currentYear - 1, currentYear, currentYear + 1].map((y) => ({
      v: String(y),
      l: String(y),
    }));
  });

  protected onMonthPartChange(monthNum: string): void {
    if (!monthNum) return;
    this.onMonthChange(`${this.selectedYearNum()}-${monthNum}`);
  }

  protected onYearPartChange(yearNum: string): void {
    if (!yearNum) return;
    this.onMonthChange(`${yearNum}-${this.selectedMonthNum()}`);
  }

  protected readonly session = inject(SessionService);
  protected readonly showRegModal = signal(false);
  protected readonly submittingReg = signal(false);
  protected readonly regShiftModeOptions: SelectOption[] = [
    { v: 'FullDay', l: 'Full Day (Shift Timing)' },
    { v: 'HalfDay', l: 'Half Day' },
    { v: 'Present', l: 'Present' },
    { v: 'Absent', l: 'Absent' },
    { v: 'Weekend', l: 'Weekend / Day Off' },
  ];
  protected regForm = {
    date: localIsoDate(),
    shiftMode: 'FullDay' as 'FullDay' | 'HalfDay' | 'Present' | 'Absent' | 'Weekend',
    inTime: '09:30',
    outTime: '18:00',
    reason: 'Attendance Regularization',
  };

  protected openRegModal(): void {
    this.regForm = {
      date: localIsoDate(),
      shiftMode: 'FullDay',
      inTime: '09:30',
      outTime: '18:00',
      reason: 'Attendance Regularization',
    };
    this.showRegModal.set(true);
  }

  protected submitRegModal(): void {
    const empId = this.dashboard()?.employeeId || this.session.user()?.employeeId;
    if (!empId) {
      this.toast.show('Employee record not found.', 'danger');
      return;
    }
    if (!this.regForm.date || !this.regForm.reason.trim()) {
      this.toast.show('Please enter date and reason.', 'danger');
      return;
    }
    const isNoTiming = this.regForm.shiftMode === 'Weekend' || this.regForm.shiftMode === 'Absent';
    const inTime = isNoTiming ? '00:00' : normalizeTime24h(this.regForm.inTime);
    const outTime = isNoTiming ? '00:00' : normalizeTime24h(this.regForm.outTime);
    if (!isNoTiming && (!inTime || !outTime)) {
      this.toast.show('Please select valid Check-In and Check-Out times.', 'warning');
      return;
    }
    this.submittingReg.set(true);
    this.api.createRegularization({
      employeeId: empId,
      date: this.regForm.date,
      inTime,
      outTime,
      reason: this.regForm.reason.trim(),
      dayType: this.regForm.shiftMode,
    }).subscribe({
      next: (saved) => {
        this.submittingReg.set(false);
        this.showRegModal.set(false);
        this.toast.show(
          saved.status === 'Approved'
            ? 'Attendance timing updated!'
            : 'Regularization request submitted to HR for approval!'
        );
        const [y, m] = this.selectedMonth().split('-').map(Number);
        this.loadMonthData(y, m);
      },
      error: (err) => {
        this.submittingReg.set(false);
        this.toast.show(extractApiError(err, 'Failed to submit regularization request'), 'danger');
      },
    });
  }

  protected readonly monthSelectOptions = computed<SelectOption[]>(() =>
    this.monthOptions().map((m) => ({ v: m.value, l: m.label })),
  );

  protected readonly calendar = computed<CalendarDay[]>(() =>
    this.muster().map((day) => ({
      d: Number(day.date.slice(8, 10)),
      weekend: !!day.isWeekOff || day.status === 'Weekend' || day.status === 'Holiday',
      late: day.status === 'Late',
      absent: day.status === 'Absent' || day.status === 'NotEmployed',
      present: day.status === 'Present' || day.status === 'Remote' || day.status === 'LeftEarly',
      halfDay: day.status === 'HalfDay',
      scheduled: day.status === 'Scheduled',
      notEmployed: false,
    })),
  );

  private static currentYearMonth(): string {
    const now = new Date();
    return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`;
  }

  ngOnInit(): void {
    this.api.dashboardMe().subscribe({
      next: (dashboard) => {
        this.dashboard.set(dashboard);
        const [y, m] = this.selectedMonth().split('-').map(Number);
        this.loadMonthData(y, m);
      },
      error: () => {
        /* API offline */
      },
    });
  }

  protected onMonthChange(eventOrVal: Event | string): void {
    const val = typeof eventOrVal === 'string'
      ? eventOrVal
      : (eventOrVal.target as HTMLSelectElement | HTMLInputElement | null)?.value;
    if (!val) return;
    this.selectedMonth.set(val);
    const [y, m] = val.split('-').map(Number);
    this.loadMonthData(y, m);
  }

  private loadMonthData(year: number, month: number): void {
    const empId = this.dashboard()?.employeeId;
    if (!empId) return;
    // A slow answer for a month that is no longer chosen is ignored.
    const asked = this.selectedMonth();

    this.api.muster(empId, year, month).subscribe({
      next: (days) => {
        if (this.selectedMonth() !== asked) return;
        this.muster.set(days || []);
        this.scheduleRender();
      },
      error: () => this.muster.set([]),
    });

    this.api.attendanceForEmployee(empId, year, month).subscribe({
      next: (records) => {
        if (this.selectedMonth() !== asked) return;
        this.log.set((records || []).map((record) => this.toRow(record)));
        this.scheduleRender();
      },
      error: () => this.log.set([]),
    });
  }

  private loadWeek(): void {
    const empId = this.dashboard()?.employeeId;
    if (!empId) return;
    const months = [...new Set(this.weeklyStripDays().map((d) => d.dateStr.slice(0, 7)))];
    forkJoin(months.map((m) => this.api.muster(empId, Number(m.slice(0, 4)), Number(m.slice(5))))).subscribe({
      next: (lists) => {
        const week = new Set(this.weeklyStripDays().map((d) => d.dateStr));
        this.weekMuster.set(lists.flat().filter((d) => week.has(d.date)));
        this.scheduleRender();
      },
      error: () => {},
    });
  }

  private toRow(record: AttendanceRecord): LogRow {
    const date = new Date(record.date);
    const minutes = record.breakMinutes ?? 0;

    return {
      date: formatDisplayDate(record.date),
      d: date.toLocaleDateString('en-US', { month: 'short', day: 'numeric' }),
      day: date.toLocaleDateString('en-US', { weekday: 'short' }),
      in: record.checkIn ?? ' · ',
      out: record.checkOut ?? ' · ',
      brk: minutes > 0 ? `${Math.floor(minutes / 60)}h ${String(minutes % 60).padStart(2, '0')}m` : ' · ',
      hrs: `${record.workHours}h`,
      s: record.status,
    };
  }

  protected dayBg(day: CalendarDay): string {
    if (day.weekend || day.scheduled) return 'var(--bg)';
    if (day.halfDay) return 'rgba(249,115,22,.15)';
    if (day.absent) return 'rgba(239,68,68,.12)';
    if (day.late) return 'rgba(245,158,11,.1)';
    if (day.present) return 'rgba(16,185,129,.1)';
    return 'var(--bg)';
  }

  protected dayColor(day: CalendarDay): string {
    if (day.weekend || day.scheduled) return 'var(--light)';
    if (day.halfDay) return '#ea580c';
    if (day.absent) return 'var(--danger)';
    if (day.late) return 'var(--warning)';
    if (day.present) return 'var(--success)';
    return 'var(--light)';
  }

  protected logClass(s: string): string {
    if (s === 'Present') return 'badge-success';
    if (s === 'Late' || s === 'HalfDay') return 'badge-warning';
    if (s === 'OnLeave') return 'badge-info';
    return 'badge-danger';
  }

  ngAfterViewInit(): void {
    this.scheduleRender();
  }

  private scheduleRender(): void {
    if (this.renderScheduled) return;
    this.renderScheduled = true;
    requestAnimationFrame(() => {
      setTimeout(() => {
        this.renderScheduled = false;
        this.renderChart();
      }, 50);
    });
  }

  private renderChart(): void {
    const canvas = this.trendCanvas()?.nativeElement;
    if (!canvas) return;
    if (canvas.clientHeight === 0) {
      setTimeout(() => this.scheduleRender(), 100);
      return;
    }

    const mode = this.trendViewMode();
    let labels: string[] = [];
    let hoursData: number[] = [];
    let barColors: string[] = [];
    let hoverColors: string[] = [];

    const getColors = (status: string, hours: number) => {
      switch (status) {
        case 'Present':
        case 'Remote':
        case 'LeftEarly':
          return { bg: '#10b981', hover: '#059669' };
        case 'Late':
          return { bg: '#f59e0b', hover: '#d97706' };
        case 'HalfDay':
          return { bg: '#f97316', hover: '#ea580c' };
        case 'Absent':
          return { bg: '#ef4444', hover: '#dc2626' };
        case 'Weekend':
        case 'Holiday':
          return { bg: hours > 0 ? '#8b5cf6' : 'rgba(0,0,0,0)', hover: hours > 0 ? '#7c3aed' : 'rgba(0,0,0,0)' };
        default:
          return hours > 0 ? { bg: '#3b82f6', hover: '#2563eb' } : { bg: 'rgba(0,0,0,0)', hover: 'rgba(0,0,0,0)' };
      }
    };

    if (mode === 'month') {
      const musterList = this.muster();
      if (musterList.length > 0) {
        labels = musterList.map((d) => String(Number(d.date.slice(8, 10))));
        hoursData = musterList.map((d) => d.workHours || 0);
        barColors = musterList.map((d) => getColors(d.status, d.workHours || 0).bg);
        hoverColors = musterList.map((d) => getColors(d.status, d.workHours || 0).hover);
      }
    } else {
      const weekDays = this.weeklyStripDays();
      labels = weekDays.map((w) => w.dayName);
      hoursData = weekDays.map((w) => w.workHours || 0);
      barColors = weekDays.map((w) => getColors(w.status, w.workHours || 0).bg);
      hoverColors = weekDays.map((w) => getColors(w.status, w.workHours || 0).hover);
    }

    this.trendChart?.destroy();
    this.trendChart = new Chart(canvas, {
      type: 'bar',
      data: {
        labels,
        datasets: [
          {
            type: 'bar',
            label: 'Work Hours',
            data: hoursData,
            backgroundColor: barColors,
            hoverBackgroundColor: hoverColors,
            borderRadius: mode === 'month' ? 4 : 6,
            borderSkipped: false,
            minBarLength: 4,
            barPercentage: mode === 'month' ? 0.7 : 0.45,
            maxBarThickness: mode === 'month' ? 14 : 36,
            order: 2,
          },
          {
            type: 'line',
            label: 'Standard Shift (8h)',
            data: labels.map(() => 8),
            borderColor: '#94a3b8',
            borderWidth: 1.5,
            borderDash: [5, 5],
            pointRadius: 0,
            pointHoverRadius: 0,
            fill: false,
            order: 1,
          },
        ],
      },
      options: {
        responsive: true,
        maintainAspectRatio: false,
        interaction: {
          mode: 'index',
          intersect: false,
        },
        plugins: {
          legend: {
            display: false,
          },
          tooltip: {
            backgroundColor: 'rgba(15, 23, 42, 0.92)',
            titleFont: { size: 12, weight: 'bold' },
            bodyFont: { size: 11 },
            padding: 10,
            cornerRadius: 8,
            filter: (item) => item.datasetIndex === 0,
            callbacks: {
              title: (items) => {
                if (!items.length) return '';
                const idx = items[0].dataIndex;
                if (mode === 'month') {
                  const m = this.muster()[idx];
                  return m ? `${m.dayLabel || m.date}` : `Day ${items[0].label}`;
                }
                const w = this.weeklyStripDays()[idx];
                return w ? `${w.dayName} (${w.dateStr})` : items[0].label;
              },
              label: (item) => {
                const hours = item.raw as number;
                return `⏱ Work Hours: ${hours}h`;
              },
              afterBody: (items) => {
                if (!items.length) return [];
                const idx = items[0].dataIndex;
                const lines: string[] = [];
                if (mode === 'month') {
                  const m = this.muster()[idx];
                  if (m) {
                    if (m.status) lines.push(`Status: ${m.status}`);
                    if (m.checkIn) lines.push(`Punch: ${m.checkIn} - ${m.checkOut || '—'}`);
                  }
                } else {
                  const w = this.weeklyStripDays()[idx];
                  if (w) {
                    if (w.status) lines.push(`Status: ${w.status}`);
                    if (w.inTime) lines.push(`Punch: ${w.inTime} - ${w.outTime || '—'}`);
                  }
                }
                return lines;
              },
            },
          },
        },
        scales: {
          x: {
            grid: { display: false },
            ticks: {
              font: { size: mode === 'month' ? (labels.length > 20 ? 9 : 10) : 11, weight: '500' },
              color: this.theme.isDark() ? '#94a3b8' : '#64748b',
              maxRotation: 0,
            },
          },
          y: {
            min: 0,
            suggestedMax: 10,
            grid: { color: this.theme.isDark() ? 'rgba(148, 163, 184, 0.14)' : 'rgba(15, 23, 42, 0.06)' },
            ticks: {
              font: { size: 10 },
              color: this.theme.isDark() ? '#94a3b8' : '#64748b',
              stepSize: 2,
              callback: (v) => `${v}h`,
            },
          },
        },
      },
    });
  }

  protected exportCsv(): void {
    downloadCsv(
      `attendance-${this.selectedMonth()}.csv`,
      ['Date', 'Day', 'Check In', 'Check Out', 'Break', 'Work Hours', 'Status'],
      this.log().map((r) => [r.date, r.day, r.in, r.out, r.brk, r.hrs, r.s].map((v) => (v.trim() === '·' ? '' : v))),
    );
    this.toast.show('Attendance exported');
  }
}
