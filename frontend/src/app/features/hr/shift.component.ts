import { UnchangedDirective } from '../../shared/unchanged.directive';
import { CommonModule } from '@angular/common';
import { Component, HostListener, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { PayrollGroup, ShiftDto, WeekOffRule } from '../../core/api/api.models';
import { ApiService } from '../../core/api/api.service';
import { IconDirective } from '../../core/icons/icon.directive';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { PermissionService } from '../../core/services/permission.service';
import { ToastService } from '../../core/services/toast.service';
import { ModalBackdropTracker, extractApiError } from '../../core/utils/validation.util';
import { formKey } from '../../core/utils/form-changes.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { Time12hPickerComponent, formatTime12h, normalizeTime24h } from '../../shared/time-12h-picker.component';

const ALL_DAYS_OF_WEEK = [0, 1, 2, 3, 4, 5, 6];
const WEEKDAY_NAMES = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const WEEKDAY_SHORT = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
const MONTH_NAMES = [
  'January', 'February', 'March', 'April', 'May', 'June',
  'July', 'August', 'September', 'October', 'November', 'December',
];

export interface ShiftTemplateItem {
  id: string;
  name: string;
  code: string;
  startTime: string;
  endTime: string;
  gracePeriodMinutes: number;
  halfDayHours: number;
  fullDayHours: number;
}

export interface UnifiedShiftRow {
  id: string;
  name: string;
  code: string;
  startTime: string;
  endTime: string;
  dailyHours: number;
  workingDays: string;
  gracePeriodMinutes: number;
  halfDayHours: number;
  defaultPayrollGroupId?: string | null;
  defaultPayrollGroupName: string;
  weekOffRules: WeekOffRule[];
  templateId?: string;
}

interface MusterCell {
  day: number | null;
  weekOfMonth: number;
  dayOfWeek: number;
  isWeekOff: boolean;
  isMonthlyRuleOff: boolean;
}

@Component({
  selector: 'app-shift',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, Time12hPickerComponent, UnchangedDirective],
  styles: [
    `
      .muster-grid th,
      .muster-grid td {
        text-align: center;
        vertical-align: middle;
        padding: 10px 8px;
      }
      .week-off-rule {
        display: flex;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        margin-bottom: 8px;
      }
      .muster-day-hdr {
        cursor: pointer;
        user-select: none;
        transition: background 0.15s;
      }
      .muster-day-hdr:hover {
        background: var(--p-soft, #eff6ff);
      }
      .muster-cell-btn {
        width: 100%;
        min-width: 68px;
        padding: 7px 6px;
        border-radius: 10px;
        border: 1.5px solid var(--border, #e5e7eb);
        background: var(--surface, #fff);
        cursor: pointer;
        display: inline-flex;
        flex-direction: column;
        align-items: center;
        gap: 3px;
        transition: all 0.15s ease;
      }
      .muster-cell-btn:hover:not(:disabled) {
        border-color: var(--p, #2563eb);
        transform: translateY(-1px);
      }
      .muster-cell-btn.is-off {
        background: rgba(239, 68, 68, 0.08);
        border-color: rgba(239, 68, 68, 0.35);
      }
      .muster-cell-btn.is-working {
        background: rgba(16, 185, 129, 0.06);
        border-color: rgba(16, 185, 129, 0.25);
      }
      .muster-cell-btn:disabled {
        opacity: 0.7;
        cursor: default;
      }
      .muster-date-num {
        font-size: 13px;
        font-weight: 700;
        color: var(--text);
      }
      .muster-status-tag {
        font-size: 10.5px;
        font-weight: 700;
        padding: 1px 6px;
        border-radius: 999px;
      }
      .muster-status-tag.off {
        background: rgba(239, 68, 68, 0.14);
        color: #dc2626;
      }
      .muster-status-tag.work {
        background: rgba(16, 185, 129, 0.14);
        color: #059669;
      }
    `,
  ],
  template: `
    <!-- UNIFIED SHIFTS & WEEK-OFF RULES CARD -->
    <div class="card">
      <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
        <div style="display: flex; align-items: center; gap: 10px;">
          <div class="card-title" style="margin: 0;">Configured Shifts &amp; Week-Off Rules</div>
          <span style="font-size: 12px; color: var(--muted)">{{ unifiedShifts().length }} Active Shift{{ unifiedShifts().length === 1 ? '' : 's' }}</span>
        </div>
        @if (perms.canCreate('Shift')) {
          <button class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="openAddShift()">
            <span [appIcon]="'plus'"></span> Add Shift
          </button>
        }
      </div>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th>Shift Name</th>
              <th>Code</th>
              <th>Timing</th>
              <th>Grace / Hours</th>
              <th>Working Days</th>
              <th>Monthly Week-Off</th>
              <th>Payroll Group</th>
              <th>Action</th>
            </tr>
          </thead>
          <tbody>
            @for (s of paginatedShifts(); track s.id) {
              <tr>
                <td style="font-weight: 700; font-size: 14px; color: var(--text);">{{ s.name }}</td>
                <td>
                  <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700;">{{ s.code }}</span>
                </td>
                <td style="font-size: 13px; font-weight: 600;">
                  {{ formatTimeDisplay(s.startTime) }} – {{ formatTimeDisplay(s.endTime) }}
                </td>
                <td style="font-size: 12.5px; color: var(--muted);">
                  {{ s.gracePeriodMinutes }}m · {{ s.dailyHours }}h (Half: {{ s.halfDayHours }}h)
                </td>
                <td style="font-size: 12.5px;">
                  <span class="badge" style="background: var(--bg); border: 1px solid var(--border);">{{ s.workingDays }}</span>
                </td>
                <td>
                  @if (s.weekOffRules.length > 0) {
                    @for (rule of s.weekOffRules; track rule.day) {
                      <span class="badge badge-info" style="margin: 2px 4px 2px 0">{{ ruleLabel(rule) }}</span>
                    }
                  } @else {
                    <span style="color: var(--muted); font-size: 12px;">None</span>
                  }
                </td>
                <td style="font-size: 12.5px; color: var(--muted);">
                  {{ s.defaultPayrollGroupName }}
                </td>
                <td>
                  <div style="display: flex; gap: 6px;">
                    @if (perms.canEdit('Shift')) {
                      <button class="tbl-btn" data-tooltip="Edit Shift" (click)="openEditShift(s)">
                        <span [appIcon]="'edit'"></span>
                      </button>
                    }
                    @if (perms.canDelete('Shift')) {
                      <button class="tbl-btn danger" data-tooltip="Delete Shift" (click)="deleteShift(s)">
                        <span [appIcon]="'trash'"></span>
                      </button>
                    }
                  </div>
                </td>
              </tr>
            } @empty {
              <tr>
                <td colspan="8" style="text-align: center; padding: 24px; color: var(--muted);">
                  No shifts configured. Click "+ Add Shift" to create one.
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <app-table-pagination [total]="unifiedShifts().length" [page]="page()" (pageChange)="page.set($event)" />
    </div>

    <!-- SHIFT WEEK-OFF MUSTER TABLE -->
    <div class="card" style="margin-top: 16px;">
      <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px;">
        <div>
          <div class="card-title" style="margin: 0;">Shift Week-Off Muster</div>
          <div style="font-size: 12px; color: var(--muted);">
            Click any weekday header to toggle fixed weekly offs, or click a date to make that week of the month off (for example, 2nd and 4th Saturday). Several weekdays can have their own rule.
          </div>
        </div>
        <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
          <select
            class="form-control"
            style="width: auto; min-width: 170px;"
            [ngModel]="selectedMusterShiftId()"
            (ngModelChange)="onMusterShiftSelected($event)"
          >
            @for (s of unifiedShifts(); track s.id) {
              <option [value]="s.id">{{ s.name }}</option>
            }
          </select>
          <select
            class="form-control"
            style="width: auto; min-width: 125px;"
            [ngModel]="musterMonth()"
            (ngModelChange)="musterMonth.set(+$event)"
          >
            @for (m of monthOptions; track m.value) {
              <option [value]="m.value">{{ m.label }}</option>
            }
          </select>
          <select
            class="form-control"
            style="width: auto; min-width: 90px;"
            [ngModel]="musterYear()"
            (ngModelChange)="musterYear.set(+$event)"
          >
            @for (y of yearOptions; track y) {
              <option [value]="y">{{ y }}</option>
            }
          </select>
          @if (perms.canEdit('Shift') && selectedMusterShift()) {
            <button type="button" class="btn btn-primary btn-sm" [disabled]="savingMuster()" [unchanged]="!musterChanged()" (click)="saveMusterWeekOffs()">
              {{ savingMuster() ? 'Saving…' : 'Save Week-Offs' }}
            </button>
          }
        </div>
      </div>

      @if (selectedMusterShift()) {
        <div class="table-wrap">
          <table class="muster-grid">
            <thead>
              <tr>
                @for (dow of allDays; track dow) {
                  <th
                    class="muster-day-hdr"
                    (click)="perms.canEdit('Shift') && toggleFixedWeekdayOff(dow)"
                    [title]="perms.canEdit('Shift') ? 'Click to toggle ' + weekdayNames[dow] + ' as fixed weekly off' : ''"
                  >
                    <div style="font-weight: 700;">{{ weekdayShort[dow] }}</div>
                    <div style="font-size: 10.5px; font-weight: 600;" [style.color]="isFixedWeekdayOff(dow) ? '#dc2626' : '#059669'">
                      {{ isFixedWeekdayOff(dow) ? 'Weekly Off' : 'Working' }}
                    </div>
                  </th>
                }
              </tr>
            </thead>
            <tbody>
              @for (weekRow of musterWeeks(); track $index) {
                <tr>
                  @for (cell of weekRow; track cell.dayOfWeek) {
                    <td>
                      @if (cell.day !== null) {
                        <button
                          type="button"
                          class="muster-cell-btn"
                          [class.is-off]="cell.isWeekOff"
                          [class.is-working]="!cell.isWeekOff"
                          [disabled]="!perms.canEdit('Shift')"
                          [title]="weekOrdinal(cell.weekOfMonth) + ' ' + weekdayNames[cell.dayOfWeek] + (cell.isWeekOff ? ': week off' : ': working day')"
                          (click)="toggleMusterCell(cell)"
                        >
                          <span class="muster-date-num">{{ cell.day }}</span>
                          <span class="muster-status-tag" [class.off]="cell.isWeekOff" [class.work]="!cell.isWeekOff">
                            {{ cell.isWeekOff ? 'WO' : 'W' }}
                          </span>
                        </button>
                      } @else {
                        <span class="muster-empty"></span>
                      }
                    </td>
                  }
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div style="padding: 12px 16px; border-top: 1px solid var(--border); display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px; font-size: 12.5px; color: var(--muted);">
          <div>
            <strong>Working Days:</strong> {{ musterWorkingDaysSummary() }}
            &nbsp;·&nbsp;
            <strong>Monthly Rules:</strong> {{ musterMonthlyRuleSummary() }}
          </div>
          <div>
            <strong>Week Offs in {{ monthOptions[musterMonth() - 1].label }} {{ musterYear() }}:</strong>
            <span style="font-weight: 700; color: var(--text);">{{ musterWeekOffCount() }} days</span>
          </div>
        </div>
      } @else {
        <div style="padding: 24px; text-align: center; color: var(--muted);">
          Create a shift above to configure its monthly week-off muster.
        </div>
      }
    </div>

    <!-- UNIFIED MODAL: ADD / EDIT SHIFT -->
    @if (showShiftModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onOverlayClick($event)">
        <div class="modal" style="max-width: 560px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">{{ editingShiftId() ? 'Edit Shift' : 'Add Shift' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseShiftModal()"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Shift Name <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="text" maxlength="80" [(ngModel)]="shiftForm.name" placeholder="e.g. General Shift" />
              </div>
              <div class="form-group">
                <label class="form-label">Shift Code</label>
                <input class="form-control" type="text" maxlength="16" [(ngModel)]="shiftForm.code" placeholder="e.g. GS, MS, NS" />
              </div>
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Start Time <span style="color: var(--danger)">*</span></label>
                <app-time-picker [(ngModel)]="shiftForm.startTime" (ngModelChange)="onShiftTimeChanged()" />
              </div>
              <div class="form-group">
                <label class="form-label">End Time <span style="color: var(--danger)">*</span></label>
                <app-time-picker [(ngModel)]="shiftForm.endTime" (ngModelChange)="onShiftTimeChanged()" />
              </div>
            </div>
            <div class="grid-3" style="display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px;">
              <div class="form-group">
                <label class="form-label">Grace (Mins)</label>
                <input class="form-control" type="number" min="0" max="240" [(ngModel)]="shiftForm.gracePeriodMinutes" />
              </div>
              <div class="form-group">
                <label class="form-label">Full Day (Hrs)</label>
                <input class="form-control" type="number" step="0.5" min="1" max="24" [(ngModel)]="shiftForm.dailyHours" />
              </div>
              <div class="form-group">
                <label class="form-label">Half Day (Hrs)</label>
                <input class="form-control" type="number" step="0.5" min="0.5" max="12" [(ngModel)]="shiftForm.halfDayHours" />
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Working Days <span style="color: var(--danger)">*</span></label>
              <div style="display: flex; gap: 6px; flex-wrap: wrap;">
                @for (dow of allDays; track dow) {
                  <button
                    type="button"
                    class="btn btn-sm"
                    [class.btn-primary]="isFormWorkingDay(dow)"
                    [class.btn-outline]="!isFormWorkingDay(dow)"
                    [attr.aria-pressed]="isFormWorkingDay(dow)"
                    (click)="toggleFormWorkingDay(dow)"
                  >
                    {{ weekdayShort[dow] }}
                  </button>
                }
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Default Payroll Group (optional)</label>
              <select class="form-control" [(ngModel)]="shiftForm.defaultPayrollGroupId">
                <option value="">None (Default)</option>
                @for (pg of activePayrollGroups(); track pg.id) {
                  <option [value]="pg.id">{{ pg.name }}</option>
                }
              </select>
            </div>
            <div class="form-group">
              <label class="form-label">Monthly Week Offs (optional)</label>
              @for (rule of shiftForm.rules; track $index) {
                <div class="week-off-rule">
                  <select class="form-control" style="width: 140px" aria-label="Weekday" [(ngModel)]="rule.day">
                    @for (dow of allDays; track dow) {
                      <option [ngValue]="dow" [disabled]="dow !== rule.day && isRuleDayUsed(dow)">{{ weekdayNames[dow] }}</option>
                    }
                  </select>
                  @for (w of [1, 2, 3, 4, 5]; track w) {
                    <label style="display: inline-flex; align-items: center; gap: 4px; cursor: pointer; font-size: 13px;">
                      <input type="checkbox" [checked]="rule.weeks.includes(w)" (change)="toggleRuleWeek(rule, w)" />
                      <span>{{ weekOrdinal(w) }}</span>
                    </label>
                  }
                  <button type="button" class="tbl-btn danger" aria-label="Remove rule" title="Remove rule" (click)="removeRule($index)"><span [appIcon]="'trash'"></span></button>
                </div>
              }
              @if (shiftForm.rules.length < 7) {
                <button type="button" class="btn btn-outline btn-sm" (click)="addRule()">+ Add week-off rule</button>
              }
              <div style="font-size: 11.5px; color: var(--muted); margin-top: 6px;">What you save here replaces the earlier week offs of this shift.</div>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseShiftModal()">Cancel</button>
            <button type="button" class="btn btn-primary" [unchanged]="!!editingShiftId() && !shiftChanged()" (click)="saveShift()">Save Shift</button>
          </div>
        </div>
      </div>
    }
  `,
})
export class ShiftComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  protected readonly perms = inject(PermissionService);
  protected readonly backdrop = new ModalBackdropTracker();

  protected readonly allDays = ALL_DAYS_OF_WEEK;
  protected readonly weekdayNames = WEEKDAY_NAMES;
  protected readonly weekdayShort = WEEKDAY_SHORT;
  protected readonly monthOptions = MONTH_NAMES.map((label, idx) => ({ value: idx + 1, label }));
  protected readonly yearOptions = [
    new Date().getFullYear() - 1,
    new Date().getFullYear(),
    new Date().getFullYear() + 1,
  ];

  protected readonly showShiftModal = signal(false);
  protected readonly editingShiftId = signal<string | null>(null);
  protected readonly editingTemplateId = signal<string | null>(null);
  protected readonly templates = signal<ShiftTemplateItem[]>([]);
  protected readonly masterShifts = signal<ShiftDto[]>([]);
  protected readonly activePayrollGroups = signal<PayrollGroup[]>([]);
  protected readonly workingDaysPerWeek = signal<number>(5.0);
  protected readonly page = signal(1);

  // Muster Week-Off editor state
  protected readonly selectedMusterShiftId = signal<string>('');
  protected readonly musterMonth = signal<number>(new Date().getMonth() + 1);
  protected readonly musterYear = signal<number>(new Date().getFullYear());
  protected readonly musterWorkingSet = signal<Set<number>>(new Set([1, 2, 3, 4, 5]));
  protected readonly musterRules = signal<WeekOffRule[]>([]);
  protected readonly savingMuster = signal(false);

  private initialSnapshot = '';

  protected shiftForm = {
    name: '',
    code: '',
    startTime: '09:00',
    endTime: '18:00',
    gracePeriodMinutes: 15,
    halfDayHours: 4.5,
    dailyHours: 9,
    workingDays: 'Mon, Tue, Wed, Thu, Fri',
    defaultPayrollGroupId: '',
    rules: [] as WeekOffRule[],
  };

  protected readonly unifiedShifts = computed<UnifiedShiftRow[]>(() => {
    const tmpls = this.templates();
    const groups = this.activePayrollGroups();
    return this.masterShifts().map((ms) => {
      const tmpl = tmpls.find((t) => t.name.trim().toLowerCase() === ms.name.trim().toLowerCase());
      const pg = groups.find((g) => g.id === ms.defaultPayrollGroupId);
      const code =
        tmpl?.code ||
        ms.name
          .split(' ')
          .filter(Boolean)
          .map((w) => w[0])
          .join('')
          .toUpperCase()
          .slice(0, 4) ||
        'SHF';
      const startTime = normalizeTime24h(ms.startTime) || '09:00';
      const endTime = normalizeTime24h(ms.endTime) || '18:00';
      const computedHours = this.computeShiftDurationHours(startTime, endTime);
      const storedHours = tmpl?.fullDayHours ?? ms.dailyHours;
      const dailyHours =
        storedHours && Math.abs(storedHours - computedHours) < 1 && storedHours === Math.round(computedHours)
          ? computedHours
          : (storedHours || computedHours);
      return {
        id: ms.id,
        name: ms.name,
        code,
        startTime,
        endTime,
        dailyHours,
        workingDays: ms.workingDays || this.companyWeekPolicyLabel(),
        gracePeriodMinutes: ms.lateGraceMinutes ?? tmpl?.gracePeriodMinutes ?? 15,
        halfDayHours: tmpl?.halfDayHours ?? Math.round((computedHours / 2) * 100) / 100,
        defaultPayrollGroupId: ms.defaultPayrollGroupId ?? null,
        defaultPayrollGroupName: pg?.name || 'Default',
        weekOffRules: this.rulesOf(ms),
        templateId: tmpl?.id,
      };
    });
  });

  protected readonly paginatedShifts = computed(() => paginateSlice(this.unifiedShifts(), this.page()));

  protected readonly selectedMusterShift = computed(() => {
    const id = this.selectedMusterShiftId();
    return this.unifiedShifts().find((s) => s.id === id) ?? null;
  });

  protected readonly musterWeeks = computed<MusterCell[][]>(() => {
    const year = this.musterYear();
    const month = this.musterMonth();
    const daysInMonth = new Date(year, month, 0).getDate();
    const workingSet = this.musterWorkingSet();
    const rules = this.musterRules();

    // A normal month calendar: the first row starts on the weekday of the 1st.
    const firstDow = new Date(year, month - 1, 1).getDay();
    const rows: MusterCell[][] = Array.from({ length: Math.ceil((firstDow + daysInMonth) / 7) }, () =>
      ALL_DAYS_OF_WEEK.map((dow) => ({ day: null, weekOfMonth: 0, dayOfWeek: dow, isWeekOff: false, isMonthlyRuleOff: false })),
    );

    for (let day = 1; day <= daysInMonth; day++) {
      const date = new Date(year, month - 1, day);
      const dow = date.getDay();
      const weekOfMonth = Math.floor((day - 1) / 7) + 1; // 1..5
      const isMonthlyRuleOff = rules.some((x) => x.day === dow && x.weeks.includes(weekOfMonth));
      const isWeekOff = !workingSet.has(dow) || isMonthlyRuleOff;
      rows[Math.floor((firstDow + day - 1) / 7)][dow] = {
        day,
        weekOfMonth,
        dayOfWeek: dow,
        isWeekOff,
        isMonthlyRuleOff,
      };
    }

    return rows;
  });

  protected readonly musterWeekOffCount = computed(() =>
    this.musterWeeks()
      .flat()
      .filter((c) => c.day !== null && c.isWeekOff).length
  );

  protected readonly musterWorkingDaysSummary = computed(() => {
    const set = this.musterWorkingSet();
    const labels = [1, 2, 3, 4, 5, 6, 0].filter((d) => set.has(d)).map((d) => WEEKDAY_SHORT[d]);
    return labels.length > 0 ? labels.join(', ') : 'None';
  });

  protected readonly musterMonthlyRuleSummary = computed(() => {
    const rules = this.musterRules();
    return rules.length > 0 ? rules.map((x) => this.ruleLabel(x)).join('; ') : 'None';
  });

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.showShiftModal() && !this.confirmDialog.state()) {
      void this.requestCloseShiftModal();
    }
  }

  ngOnInit(): void {
    this.api.company().subscribe({
      next: (c) => {
        if (c?.workingDaysPerWeek) {
          this.workingDaysPerWeek.set(Number(c.workingDaysPerWeek) || 5.0);
        }
      },
      error: () => {},
    });
    this.loadShiftTemplates();
    this.loadMasterShifts();
    this.api.payrollGroups().subscribe({
      next: (groups) => this.activePayrollGroups.set((groups || []).filter((g) => g.isActive)),
      error: () => {},
    });
  }

  protected loadMasterShifts(): void {
    this.api.shifts().subscribe({
      next: (list) => {
        const items = list || [];
        this.masterShifts.set(items);
        if (items.length > 0) {
          const current = items.find((s) => s.id === this.selectedMusterShiftId()) ?? items[0];
          this.selectedMusterShiftId.set(current.id);
          this.syncMusterStateFromShift(current);
        }
      },
      error: () => {},
    });
  }

  protected loadShiftTemplates(): void {
    this.api.shiftTemplates().subscribe({
      next: (list) => {
        this.templates.set(
          (list || []).map((t: any) => {
            let code = t.code || '';
            if (t.description) {
              const match = t.description.match(/Code:\s*([^|]+)/i);
              if (match && !code) code = match[1].trim();
            }
            if (!code) {
              code = t.name
                ? t.name
                    .split(' ')
                    .filter(Boolean)
                    .map((w: string) => w[0])
                    .join('')
                    .toUpperCase()
                : 'GEN';
            }

            return {
              id: t.id,
              name: t.name,
              code,
              startTime: normalizeTime24h(t.startTime || t.shiftdays?.[0]?.startTime) || '09:00',
              endTime: normalizeTime24h(t.endTime || t.shiftdays?.[0]?.endTime) || '18:00',
              gracePeriodMinutes: t.gracePeriodMinutes ?? 15,
              halfDayHours: t.halfDayHours ?? 4.5,
              fullDayHours: t.fullDayHours ?? 9.0,
            };
          })
        );
      },
      error: () => this.templates.set([]),
    });
  }

  protected onMusterShiftSelected(shiftId: string): void {
    this.selectedMusterShiftId.set(shiftId);
    const shift = this.masterShifts().find((s) => s.id === shiftId);
    if (shift) {
      this.syncMusterStateFromShift(shift);
    }
  }

  private syncMusterStateFromShift(shift: ShiftDto): void {
    this.musterWorkingSet.set(this.parseWorkingDaysSet(shift.workingDays));
    this.musterRules.set(this.rulesOf(shift).sort((a, b) => a.day - b.day));
  }

  /** A copy, so editing never changes the loaded shift. */
  private rulesOf(shift: ShiftDto): WeekOffRule[] {
    return (shift.weekOffRules ?? []).map((x) => ({ day: x.day, weeks: [...x.weeks] }));
  }

  private toggledWeek(weeks: number[], week: number): number[] {
    return weeks.includes(week) ? weeks.filter((w) => w !== week) : [...weeks, week].sort((a, b) => a - b);
  }

  private workingDaysText(days: Set<number>): string {
    return [1, 2, 3, 4, 5, 6, 0].filter((d) => days.has(d)).map((d) => WEEKDAY_SHORT[d]).join(', ');
  }

  private parseWorkingDaysSet(raw?: string | null): Set<number> {
    const wd = (raw || '').trim().toLowerCase();
    if (!wd) return new Set([1, 2, 3, 4, 5]);
    if (wd.includes(',')) {
      const set = new Set<number>();
      for (const token of wd.split(',').map((t) => t.trim())) {
        const idx = WEEKDAY_SHORT.findIndex((s) => token.startsWith(s.toLowerCase()));
        if (idx >= 0) set.add(idx);
      }
      return set;
    }
    if (wd.includes('mon') && wd.includes('sat')) return new Set([1, 2, 3, 4, 5, 6]);
    if (wd.includes('mon') && wd.includes('fri')) return new Set([1, 2, 3, 4, 5]);
    if (wd.includes('sun') && wd.includes('thu')) return new Set([0, 1, 2, 3, 4]);
    return new Set([0, 1, 2, 3, 4, 5, 6]);
  }

  protected isFixedWeekdayOff(dow: number): boolean {
    return !this.musterWorkingSet().has(dow);
  }

  protected toggleFixedWeekdayOff(dow: number): void {
    const next = new Set(this.musterWorkingSet());
    if (next.has(dow)) {
      next.delete(dow);
    } else {
      next.add(dow);
    }
    this.musterWorkingSet.set(next);
    // A day that is always off needs no monthly rule.
    this.musterRules.update((rules) => rules.filter((x) => x.day !== dow));
  }

  protected toggleMusterCell(cell: MusterCell): void {
    if (cell.day === null) return;
    const dow = cell.dayOfWeek;
    const wom = cell.weekOfMonth;

    let weeks: number[];
    if (!this.musterWorkingSet().has(dow)) {
      // The weekday was always off: only the clicked week becomes a working day.
      this.musterWorkingSet.set(new Set([...this.musterWorkingSet(), dow]));
      weeks = [1, 2, 3, 4, 5].filter((w) => w !== wom);
    } else {
      weeks = this.toggledWeek(this.musterRules().find((x) => x.day === dow)?.weeks ?? [], wom);
    }

    const others = this.musterRules().filter((x) => x.day !== dow);
    this.musterRules.set(weeks.length > 0 ? [...others, { day: dow, weeks }].sort((a, b) => a.day - b.day) : others);
  }

  protected musterChanged(): boolean {
    const shift = this.selectedMusterShift();
    if (!shift) return false;
    return (
      formKey([this.workingDaysText(this.musterWorkingSet()), this.musterRules()]) !==
      formKey([this.workingDaysText(this.parseWorkingDaysSet(shift.workingDays)), this.rulesOf(shift).sort((a, b) => a.day - b.day)])
    );
  }

  protected saveMusterWeekOffs(): void {
    const shift = this.selectedMusterShift();
    if (!shift) return;

    const workingDays = this.musterWorkingDaysSummary();
    if (workingDays === 'None') {
      this.toast.show('Select at least one working weekday.', 'warning');
      return;
    }

    this.savingMuster.set(true);
    this.api
      .updateShift(shift.id, {
        name: shift.name,
        startTime: `${normalizeTime24h(shift.startTime) || '09:00'}:00`,
        endTime: `${normalizeTime24h(shift.endTime) || '18:00'}:00`,
        dailyHours: Math.max(1, Math.min(24, Math.round(shift.dailyHours || 9))),
        workingDays,
        defaultPayrollGroupId: shift.defaultPayrollGroupId || null,
        weekOffRules: this.musterRules(),
        lateGraceMinutes: shift.gracePeriodMinutes,
      })
      .subscribe({
        next: () => {
          this.savingMuster.set(false);
          this.toast.show(`Week-off muster saved for ${shift.name}.`, 'success');
          this.loadMasterShifts();
        },
        error: (err) => {
          this.savingMuster.set(false);
          this.toast.show(extractApiError(err, 'Failed to save week-off muster.'), 'danger');
        },
      });
  }

  protected weekOrdinal(w: number): string {
    return w === 1 ? '1st' : w === 2 ? '2nd' : w === 3 ? '3rd' : `${w}th`;
  }

  protected ruleLabel(rule: WeekOffRule): string {
    return `${rule.weeks.map((w) => this.weekOrdinal(w)).join(', ')} ${WEEKDAY_NAMES[rule.day]} off`;
  }

  protected isFormWorkingDay(dow: number): boolean {
    return this.parseWorkingDaysSet(this.shiftForm.workingDays).has(dow);
  }

  protected toggleFormWorkingDay(dow: number): void {
    const days = this.parseWorkingDaysSet(this.shiftForm.workingDays);
    if (!days.delete(dow)) days.add(dow);
    if (days.size === 0) {
      this.toast.show('Select at least one working weekday.', 'warning');
      return;
    }
    this.shiftForm.workingDays = this.workingDaysText(days);
    if (!days.has(dow)) this.shiftForm.rules = this.shiftForm.rules.filter((x) => x.day !== dow);
  }

  protected isRuleDayUsed(dow: number): boolean {
    return this.shiftForm.rules.some((x) => x.day === dow);
  }

  protected addRule(): void {
    const day = [6, 0, 1, 2, 3, 4, 5].find((d) => !this.isRuleDayUsed(d) && this.isFormWorkingDay(d)) ?? [6, 0, 1, 2, 3, 4, 5].find((d) => !this.isRuleDayUsed(d))!;
    this.shiftForm.rules = [...this.shiftForm.rules, { day, weeks: [] }];
  }

  protected removeRule(index: number): void {
    this.shiftForm.rules = this.shiftForm.rules.filter((_, i) => i !== index);
  }

  protected toggleRuleWeek(rule: WeekOffRule, week: number): void {
    rule.weeks = this.toggledWeek(rule.weeks, week);
  }

  protected formatTimeDisplay(raw?: string | null): string {
    return formatTime12h(raw);
  }

  protected computeShiftDurationHours(startRaw: string, endRaw: string): number {
    const start = normalizeTime24h(startRaw);
    const end = normalizeTime24h(endRaw);
    if (!start || !end) return 9;
    const [sh, sm] = start.split(':').map(Number);
    const [eh, em] = end.split(':').map(Number);
    let diff = eh * 60 + em - (sh * 60 + sm);
    if (diff <= 0) diff += 24 * 60;
    return Math.round((diff / 60) * 100) / 100;
  }

  protected onShiftTimeChanged(): void {
    const hrs = this.computeShiftDurationHours(this.shiftForm.startTime, this.shiftForm.endTime);
    this.shiftForm.dailyHours = hrs;
    this.shiftForm.halfDayHours = Math.round((hrs / 2) * 100) / 100;
  }

  protected companyWeekPolicyLabel(): string {
    const wd = this.workingDaysPerWeek();
    if (wd >= 7) return 'Sun, Mon, Tue, Wed, Thu, Fri, Sat';
    if (wd >= 6) return 'Mon, Tue, Wed, Thu, Fri, Sat';
    return 'Mon, Tue, Wed, Thu, Fri';
  }

  protected openAddShift(): void {
    this.editingShiftId.set(null);
    this.editingTemplateId.set(null);
    this.shiftForm = {
      name: '',
      code: '',
      startTime: '09:00',
      endTime: '18:00',
      gracePeriodMinutes: 15,
      halfDayHours: 4.5,
      dailyHours: 9,
      workingDays: this.companyWeekPolicyLabel(),
      defaultPayrollGroupId: '',
      rules: [],
    };
    this.initialSnapshot = this.captureSnapshot();
    this.showShiftModal.set(true);
  }

  protected openEditShift(s: UnifiedShiftRow): void {
    this.editingShiftId.set(s.id);
    this.editingTemplateId.set(s.templateId ?? null);
    this.shiftForm = {
      name: s.name,
      code: s.code,
      startTime: normalizeTime24h(s.startTime) || '09:00',
      endTime: normalizeTime24h(s.endTime) || '18:00',
      gracePeriodMinutes: s.gracePeriodMinutes,
      halfDayHours: s.halfDayHours,
      dailyHours: s.dailyHours || 9,
      workingDays: s.workingDays || this.companyWeekPolicyLabel(),
      defaultPayrollGroupId: s.defaultPayrollGroupId || '',
      rules: s.weekOffRules.map((x) => ({ day: x.day, weeks: [...x.weeks] })),
    };
    this.initialSnapshot = this.captureSnapshot();
    this.showShiftModal.set(true);
  }

  private captureSnapshot(): string {
    return formKey(this.shiftForm);
  }

  protected shiftChanged(): boolean {
    return this.captureSnapshot() !== this.initialSnapshot;
  }

  protected onOverlayClick(event: MouseEvent): void {
    if (!this.backdrop.shouldCloseOnClick(event)) return;
    void this.requestCloseShiftModal();
  }

  protected async requestCloseShiftModal(): Promise<void> {
    if (this.shiftChanged()) {
      const discard = await this.confirmDialog.confirmDiscardChanges('Shift');
      if (!discard) return;
    }
    this.closeShiftModal();
  }

  protected closeShiftModal(): void {
    this.showShiftModal.set(false);
    this.editingShiftId.set(null);
    this.editingTemplateId.set(null);
  }

  protected saveShift(): void {
    const name = (this.shiftForm.name || '').trim();
    if (!name) {
      this.toast.show('Shift name is required.', 'warning');
      return;
    }

    const start = normalizeTime24h(this.shiftForm.startTime) || '09:00';
    const end = normalizeTime24h(this.shiftForm.endTime) || '18:00';
    const code =
      (this.shiftForm.code || '').trim() ||
      name
        .split(' ')
        .filter(Boolean)
        .map((w) => w[0])
        .join('')
        .toUpperCase()
        .slice(0, 4) ||
      'SHF';
    if (this.shiftForm.rules.some((x) => x.weeks.length === 0)) {
      this.toast.show('Choose at least one week for every week-off rule, or remove the rule.', 'warning');
      return;
    }
    const workingDays = (this.shiftForm.workingDays || this.companyWeekPolicyLabel()).trim();

    const parsedGrace = Number(this.shiftForm.gracePeriodMinutes);
    const gracePeriodMinutes =
      this.shiftForm.gracePeriodMinutes !== null &&
      this.shiftForm.gracePeriodMinutes !== undefined &&
      String(this.shiftForm.gracePeriodMinutes).trim() !== '' &&
      Number.isFinite(parsedGrace) &&
      parsedGrace >= 0
        ? parsedGrace
        : 15;

    const fullDayHours = Number(this.shiftForm.dailyHours) || this.computeShiftDurationHours(start, end);
    const shiftPayload = {
      name,
      startTime: `${start}:00`,
      endTime: `${end}:00`,
      dailyHours: Math.max(1, Math.min(24, Math.round(fullDayHours))),
      workingDays,
      defaultPayrollGroupId: this.shiftForm.defaultPayrollGroupId || null,
      weekOffRules: this.shiftForm.rules,
      lateGraceMinutes: gracePeriodMinutes,
    };

    const workingSet = this.parseWorkingDaysSet(workingDays);
    const templatePayload = {
      name,
      description: `Code: ${code} | ${workingDays}`,
      gracePeriodMinutes,
      halfDayHours: Number(this.shiftForm.halfDayHours) || Math.round((fullDayHours / 2) * 100) / 100,
      fullDayHours,
      isDefault: false,
      isNightShift: name.toLowerCase().includes('night'),
      shiftdays: ALL_DAYS_OF_WEEK.map((dow) => ({
        dayOfWeek: dow,
        startTime: `${start}:00`,
        endTime: `${end}:00`,
        isWeekOff: !workingSet.has(dow),
        breakMinutes: 60,
      })),
    };

    const editId = this.editingShiftId();
    const editTmplId = this.editingTemplateId();
    const shiftReq$ = editId ? this.api.updateShift(editId, shiftPayload) : this.api.createShift(shiftPayload);

    shiftReq$.subscribe({
      next: () => {
        const tmplReq$ = editTmplId
          ? this.api.updateShiftTemplate(editTmplId, templatePayload)
          : this.api.createShiftTemplate(templatePayload);
        tmplReq$.subscribe({
          next: () => {
            this.loadShiftTemplates();
            this.loadMasterShifts();
          },
          error: () => {
            this.loadMasterShifts();
          },
        });
        this.toast.show(editId ? 'Shift updated successfully!' : 'Shift created successfully!', 'success');
        this.closeShiftModal();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Failed to save shift.'), 'danger'),
    });
  }

  protected async deleteShift(s: UnifiedShiftRow): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Shift',
      message: `Are you sure you want to delete "${s.name}"?`,
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;

    this.api.deleteShift(s.id).subscribe({
      next: () => {
        if (s.templateId) {
          this.api.deleteShiftTemplate(s.templateId).subscribe({
            next: () => this.loadShiftTemplates(),
            error: () => {},
          });
        }
        this.toast.show('Shift deleted successfully.', 'success');
        this.loadMasterShifts();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Failed to delete shift.'), 'danger'),
    });
  }
}
