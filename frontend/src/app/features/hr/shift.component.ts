import { CommonModule } from '@angular/common';
import { Component, HostListener, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { PayrollGroup, ShiftDto } from '../../core/api/api.models';
import { ApiService } from '../../core/api/api.service';
import { IconDirective } from '../../core/icons/icon.directive';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { PermissionService } from '../../core/services/permission.service';
import { ToastService } from '../../core/services/toast.service';
import { ModalBackdropTracker, extractApiError } from '../../core/utils/validation.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { Time12hPickerComponent, formatTime12h, normalizeTime24h } from '../../shared/time-12h-picker.component';

const ALL_DAYS_OF_WEEK = [0, 1, 2, 3, 4, 5, 6];

export interface ShiftTemplateItem {
  id: string;
  name: string;
  code: string;
  startTime: string;
  endTime: string;
  gracePeriodMinutes: number;
  halfDayHours: number;
  fullDayHours: number;
  workingDays: string;
  isActive: boolean;
}

@Component({
  selector: 'app-shift',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, Time12hPickerComponent],
  template: `
    <!-- SHIFT TEMPLATES CARD -->
    <div class="card">
      <div class="card-header" style="display: flex; justify-content: space-between; align-items: center;">
        <div style="display: flex; align-items: center; gap: 10px;">
          <div class="card-title" style="margin: 0;">Configured Shifts</div>
          <span style="font-size: 12px; color: var(--muted)">{{ templates().length }} Active Shift{{ templates().length === 1 ? '' : 's' }}</span>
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
              <th>Working Hours</th>
              <th>Duration</th>
              <th>Grace Period</th>
              <th>Working Days</th>
              <th>Status</th>
              <th>Action</th>
            </tr>
          </thead>
          <tbody>
            @for (s of paginatedTemplates(); track s.id) {
              <tr>
                <td>
                  <div style="font-weight: 700; font-size: 14px; color: var(--text);">{{ s.name }}</div>
                </td>
                <td>
                  <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700;">{{ s.code }}</span>
                </td>
                <td style="font-size: 13px; font-weight: 600;">
                  {{ formatTimeDisplay(s.startTime) }} - {{ formatTimeDisplay(s.endTime) }}
                </td>
                <td style="font-size: 13px;">
                  <span style="font-weight: 700;">{{ s.fullDayHours }} hrs</span> (Half: {{ s.halfDayHours }}h)
                </td>
                <td style="font-size: 13px; color: var(--muted);">
                  {{ s.gracePeriodMinutes }} mins
                </td>
                <td style="font-size: 13px;">
                  <span class="badge" style="background: var(--bg); border: 1px solid var(--border);">{{ companyWeekPolicyLabel() }}</span>
                </td>
                <td>
                  <span class="badge badge-success">Active</span>
                </td>
                <td>
                  <div style="display: flex; gap: 6px;">
                    @if (perms.canEdit('Shift')) {
                      <button class="tbl-btn" data-tooltip="Edit Shift" (click)="editShift(s)">
                        <span [appIcon]="'edit'"></span>
                      </button>
                    }
                    @if (perms.canDelete('Shift')) {
                      <button class="tbl-btn danger" data-tooltip="Delete Shift" (click)="deleteShift(s.id)">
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
      <app-table-pagination [total]="templates().length" [page]="page()" (pageChange)="page.set($event)" />
    </div>

    <!-- SHIFT MASTER SCHEDULES & MONTHLY WEEK-OFF RULES -->
    <div class="card" style="margin-top: 16px;">
      <div class="card-header" style="display: flex; justify-content: space-between; align-items: center;">
        <div>
          <div class="card-title" style="margin: 0;">Shift Master &amp; Monthly Week-Off Rules</div>
          <div style="font-size: 12px; color: var(--muted);">Configure recurring monthly week-offs per shift (e.g., 3rd Saturday off).</div>
        </div>
        @if (perms.canCreate('Shift')) {
          <button class="btn btn-outline btn-sm" (click)="openMasterShiftModal(null)">+ Add Shift Schedule</button>
        }
      </div>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th>Shift Name</th>
              <th>Timing</th>
              <th>Working Days</th>
              <th>Monthly Week-Off</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            @for (ms of masterShifts(); track ms.id) {
              <tr>
                <td style="font-weight: 600;">{{ ms.name }}</td>
                <td>{{ formatTimeDisplay(ms.startTime) }} – {{ formatTimeDisplay(ms.endTime) }}</td>
                <td>{{ ms.workingDays }}</td>
                <td>
                  @if (ms.monthlyWeekOffDay !== null && ms.monthlyWeekOffDay !== undefined && ms.monthlyWeekOffWeeks) {
                    <span class="badge badge-info">{{ formatMonthlyWeekOff(ms) }}</span>
                  } @else {
                    <span style="color: var(--muted); font-size: 12px;">None</span>
                  }
                </td>
                <td>
                  @if (perms.canEdit('Shift')) {
                    <button class="tbl-btn" data-tooltip="Configure Week-Off" (click)="openMasterShiftModal(ms)">
                      <span [appIcon]="'edit'"></span>
                    </button>
                  }
                </td>
              </tr>
            } @empty {
              <tr>
                <td colspan="5" style="text-align: center; padding: 20px; color: var(--muted);">No master shifts found.</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    </div>

    @if (showMasterShiftModal()) {
      <div class="modal-overlay open" (click)="showMasterShiftModal.set(false)">
        <div class="modal" style="max-width: 500px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div class="modal-title">{{ editingMasterShiftId() ? 'Edit Shift & Monthly Week-Off' : 'Add Shift Schedule' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="showMasterShiftModal.set(false)">✕</button>
          </div>
          <div class="modal-body">
            <div class="form-group">
              <label class="form-label">Shift Name *</label>
              <input class="form-control" [(ngModel)]="masterShiftForm.name" placeholder="e.g. General Shift" />
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Start Time *</label>
                <app-time-picker [(ngModel)]="masterShiftForm.startTime" />
              </div>
              <div class="form-group">
                <label class="form-label">End Time *</label>
                <app-time-picker [(ngModel)]="masterShiftForm.endTime" />
              </div>
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Daily Hours</label>
                <input class="form-control" type="number" min="1" max="24" [(ngModel)]="masterShiftForm.dailyHours" />
              </div>
              <div class="form-group">
                <label class="form-label">Working Days *</label>
                <input class="form-control" [(ngModel)]="masterShiftForm.workingDays" placeholder="Mon, Tue, Wed, Thu, Fri, Sat" />
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Default Payroll Group (optional)</label>
              <select class="form-control" [(ngModel)]="masterShiftForm.defaultPayrollGroupId">
                <option value="">None (Default)</option>
                @for (pg of activePayrollGroups(); track pg.id) {
                  <option [value]="pg.id">{{ pg.name }}</option>
                }
              </select>
            </div>
            <div class="form-group">
              <label class="form-label">Monthly Week-Off Weekday</label>
              <select class="form-control" [(ngModel)]="masterShiftForm.monthlyWeekOffDay">
                <option value="">None (No monthly rule)</option>
                <option value="0">Sunday</option>
                <option value="1">Monday</option>
                <option value="2">Tuesday</option>
                <option value="3">Wednesday</option>
                <option value="4">Thursday</option>
                <option value="5">Friday</option>
                <option value="6">Saturday</option>
              </select>
            </div>
            @if (masterShiftForm.monthlyWeekOffDay !== '') {
              <div class="form-group">
                <label class="form-label">Weeks of the Month (1st to 5th)</label>
                <div style="display: flex; gap: 12px; flex-wrap: wrap; padding: 6px 0;">
                  @for (w of [1, 2, 3, 4, 5]; track w) {
                    <label style="display: inline-flex; align-items: center; gap: 6px; cursor: pointer; font-size: 13px;">
                      <input type="checkbox" [checked]="isWeekSelected(w)" (change)="toggleMasterWeek(w)" />
                      <span>{{ weekOrdinal(w) }}</span>
                    </label>
                  }
                </div>
              </div>
            }
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="showMasterShiftModal.set(false)">Cancel</button>
            <button type="button" class="btn btn-primary" (click)="saveMasterShift()">Save Schedule</button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Add / Edit Shift Template -->
    @if (showShiftModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onOverlayClick($event)">
        <div class="modal" style="max-width: 540px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">{{ editingShiftId() ? 'Edit Shift' : 'Add Shift' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseShiftModal()"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group">
              <label class="form-label">Shift Name <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="text" maxlength="80" [(ngModel)]="shiftForm.name" placeholder="e.g. Morning Shift" />
            </div>
            <div class="form-group">
              <label class="form-label">Shift Code <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="text" maxlength="16" [(ngModel)]="shiftForm.code" placeholder="e.g. MS, GS, NS, ES" />
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Start Time <span style="color: var(--danger)">*</span></label>
                <app-time-picker [(ngModel)]="shiftForm.startTime" />
              </div>
              <div class="form-group">
                <label class="form-label">End Time <span style="color: var(--danger)">*</span></label>
                <app-time-picker [(ngModel)]="shiftForm.endTime" />
              </div>
            </div>
            <div class="grid-2">
              <div class="form-group">
                <label class="form-label">Grace Period (Minutes)</label>
                <input class="form-control" type="number" min="0" max="240" [(ngModel)]="shiftForm.gracePeriodMinutes" />
              </div>
              <div class="form-group">
                <label class="form-label">Full Day Hours</label>
                <input class="form-control" type="number" step="0.5" min="1" max="24" [(ngModel)]="shiftForm.fullDayHours" />
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Half Day Hours</label>
              <input class="form-control" type="number" step="0.5" min="0.5" max="12" [(ngModel)]="shiftForm.halfDayHours" />
            </div>
            <div style="font-size: 12px; color: var(--muted); background: var(--bg); border: 1px solid var(--border); border-radius: 8px; padding: 10px 12px;">
              Weekly Off schedule follows Company Policy (<strong>{{ companyWeekPolicyLabel() }}</strong>), configurable in <strong>Company &rarr; Company Profile</strong>.
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseShiftModal()">Cancel</button>
            <button type="button" class="btn btn-primary" (click)="saveShiftTemplate()">Save Shift</button>
          </div>
        </div>
      </div>
    }
  `
})
export class ShiftComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  protected readonly perms = inject(PermissionService);
  protected readonly backdrop = new ModalBackdropTracker();

  protected readonly showShiftModal = signal(false);
  protected readonly editingShiftId = signal<string | null>(null);
  protected readonly templates = signal<ShiftTemplateItem[]>([]);
  protected readonly masterShifts = signal<ShiftDto[]>([]);
  protected readonly activePayrollGroups = signal<PayrollGroup[]>([]);
  protected readonly showMasterShiftModal = signal(false);
  protected readonly editingMasterShiftId = signal<string | null>(null);
  protected masterShiftForm = {
    name: '',
    startTime: '09:00',
    endTime: '18:00',
    dailyHours: 9,
    workingDays: 'Mon, Tue, Wed, Thu, Fri, Sat',
    defaultPayrollGroupId: '',
    monthlyWeekOffDay: '',
    weeks: [] as number[],
  };
  protected readonly workingDaysPerWeek = signal<number>(5.0);
  protected readonly page = signal(1);
  protected readonly paginatedTemplates = computed(() => paginateSlice(this.templates(), this.page()));
  private initialSnapshot = '';

  protected shiftForm = {
    name: '',
    code: '',
    startTime: '09:00',
    endTime: '18:00',
    gracePeriodMinutes: 15,
    halfDayHours: 4.5,
    fullDayHours: 9.0,
  };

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
      error: () => { },
    });
    this.loadShiftTemplates();
    this.loadMasterShifts();
    this.api.payrollGroups().subscribe({
      next: (groups) => this.activePayrollGroups.set((groups || []).filter((g) => g.isActive)),
      error: () => { },
    });
  }

  protected loadMasterShifts(): void {
    this.api.shifts().subscribe({
      next: (list) => this.masterShifts.set(list || []),
      error: () => { },
    });
  }

  protected weekOrdinal(w: number): string {
    return w === 1 ? '1st' : w === 2 ? '2nd' : w === 3 ? '3rd' : `${w}th`;
  }

  protected formatMonthlyWeekOff(ms: ShiftDto): string {
    const days = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
    const dayName = ms.monthlyWeekOffDay !== null && ms.monthlyWeekOffDay !== undefined ? days[ms.monthlyWeekOffDay] : '';
    const weeks = (ms.monthlyWeekOffWeeks || '')
      .split(',')
      .map((x) => parseInt(x.trim(), 10))
      .filter((n) => !isNaN(n))
      .map((n) => this.weekOrdinal(n))
      .join(', ');
    return weeks && dayName ? `${weeks} ${dayName} off` : 'None';
  }

  protected isWeekSelected(w: number): boolean {
    return this.masterShiftForm.weeks.includes(w);
  }

  protected toggleMasterWeek(w: number): void {
    const idx = this.masterShiftForm.weeks.indexOf(w);
    if (idx >= 0) {
      this.masterShiftForm.weeks = this.masterShiftForm.weeks.filter((x) => x !== w);
    } else {
      this.masterShiftForm.weeks = [...this.masterShiftForm.weeks, w].sort((a, b) => a - b);
    }
  }

  protected openMasterShiftModal(existing: ShiftDto | null): void {
    if (existing) {
      this.editingMasterShiftId.set(existing.id);
      this.masterShiftForm = {
        name: existing.name,
        startTime: normalizeTime24h(existing.startTime) || '09:00',
        endTime: normalizeTime24h(existing.endTime) || '18:00',
        dailyHours: existing.dailyHours || 9,
        workingDays: existing.workingDays || 'Mon, Tue, Wed, Thu, Fri',
        defaultPayrollGroupId: existing.defaultPayrollGroupId || '',
        monthlyWeekOffDay: existing.monthlyWeekOffDay !== null && existing.monthlyWeekOffDay !== undefined ? String(existing.monthlyWeekOffDay) : '',
        weeks: (existing.monthlyWeekOffWeeks || '')
          .split(',')
          .map((x) => parseInt(x.trim(), 10))
          .filter((n) => !isNaN(n)),
      };
    } else {
      this.editingMasterShiftId.set(null);
      this.masterShiftForm = {
        name: '',
        startTime: '09:00',
        endTime: '18:00',
        dailyHours: 9,
        workingDays: 'Mon, Tue, Wed, Thu, Fri, Sat',
        defaultPayrollGroupId: '',
        monthlyWeekOffDay: '6',
        weeks: [3],
      };
    }
    this.showMasterShiftModal.set(true);
  }

  protected saveMasterShift(): void {
    const name = (this.masterShiftForm.name || '').trim();
    if (!name) {
      this.toast.show('Shift name is required.', 'warning');
      return;
    }
    const start = normalizeTime24h(this.masterShiftForm.startTime) || '09:00';
    const end = normalizeTime24h(this.masterShiftForm.endTime) || '18:00';
    const dayVal = this.masterShiftForm.monthlyWeekOffDay !== '' ? Number(this.masterShiftForm.monthlyWeekOffDay) : null;
    const weeksVal = dayVal !== null && this.masterShiftForm.weeks.length > 0 ? this.masterShiftForm.weeks.join(',') : null;

    const payload = {
      name,
      startTime: `${start}:00`,
      endTime: `${end}:00`,
      dailyHours: Number(this.masterShiftForm.dailyHours) || 9,
      workingDays: (this.masterShiftForm.workingDays || 'Mon - Fri').trim(),
      defaultPayrollGroupId: this.masterShiftForm.defaultPayrollGroupId || null,
      monthlyWeekOffDay: dayVal,
      monthlyWeekOffWeeks: weeksVal,
    };
    const id = this.editingMasterShiftId();
    const req$ = id ? this.api.updateShift(id, payload) : this.api.createShift(payload);
    req$.subscribe({
      next: () => {
        this.showMasterShiftModal.set(false);
        this.toast.show('Shift schedule saved.', 'success');
        this.loadMasterShifts();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Failed to save shift schedule.'), 'danger'),
    });
  }

  protected formatTimeDisplay(raw?: string | null): string {
    return formatTime12h(raw);
  }

  protected companyWeekPolicyLabel(): string {
    const wd = this.workingDaysPerWeek();
    if (wd >= 7) return 'All 7 Days (No Week Off)';
    if (wd >= 6) return 'Mon - Sat (Sun Week Off)';
    if (wd >= 5.5) return '5.5 Days (Half Sat, Sun Week Off)';
    return 'Mon - Fri (Sat & Sun Off)';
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
              code = t.name ? t.name.split(' ').map((w: string) => w[0]).join('').toUpperCase() : 'GEN';
            }

            const rawStart = normalizeTime24h(t.startTime || t.shiftdays?.[0]?.startTime) || '09:00';
            const rawEnd = normalizeTime24h(t.endTime || t.shiftdays?.[0]?.endTime) || '18:00';

            return {
              id: t.id,
              name: t.name,
              code,
              startTime: rawStart,
              endTime: rawEnd,
              gracePeriodMinutes: t.gracePeriodMinutes ?? 15,
              halfDayHours: t.halfDayHours ?? 4.5,
              fullDayHours: t.fullDayHours ?? 9.0,
              workingDays: this.companyWeekPolicyLabel(),
              isActive: t.isActive ?? true,
            };
          })
        );
      },
      error: () => {
        this.templates.set([]);
      },
    });
  }

  protected openAddShift(): void {
    this.editingShiftId.set(null);
    this.shiftForm = {
      name: '',
      code: '',
      startTime: '09:00',
      endTime: '18:00',
      gracePeriodMinutes: 15,
      halfDayHours: 4.5,
      fullDayHours: 9.0,
    };
    this.initialSnapshot = this.captureSnapshot();
    this.showShiftModal.set(true);
  }

  protected editShift(s: ShiftTemplateItem): void {
    this.editingShiftId.set(s.id);
    this.shiftForm = {
      name: s.name,
      code: s.code,
      startTime: normalizeTime24h(s.startTime) || '09:00',
      endTime: normalizeTime24h(s.endTime) || '18:00',
      gracePeriodMinutes: s.gracePeriodMinutes,
      halfDayHours: s.halfDayHours,
      fullDayHours: s.fullDayHours,
    };
    this.initialSnapshot = this.captureSnapshot();
    this.showShiftModal.set(true);
  }

  private captureSnapshot(): string {
    return JSON.stringify(this.shiftForm);
  }

  protected onOverlayClick(event: MouseEvent): void {
    if (!this.backdrop.shouldCloseOnClick(event)) return;
    void this.requestCloseShiftModal();
  }

  protected async requestCloseShiftModal(): Promise<void> {
    if (this.captureSnapshot() !== this.initialSnapshot) {
      const discard = await this.confirmDialog.confirmDiscardChanges('Shift');
      if (!discard) return;
    }
    this.closeShiftModal();
  }

  protected closeShiftModal(): void {
    this.showShiftModal.set(false);
    this.editingShiftId.set(null);
  }

  protected saveShiftTemplate(): void {
    if (!this.shiftForm.name?.trim() || !this.shiftForm.code?.trim()) {
      this.toast.show('Please provide a shift name and code', 'danger');
      return;
    }

    const start = normalizeTime24h(this.shiftForm.startTime);
    const end = normalizeTime24h(this.shiftForm.endTime);
    if (!start || !end) {
      this.toast.show('Please select valid Start Time and End Time.', 'warning');
      return;
    }

    const wd = this.workingDaysPerWeek();
    const isWeekOff = (dow: number): boolean => {
      if (wd >= 7) return false;
      if (wd >= 5.5) return dow === 0;
      return dow === 0 || dow === 6;
    };

    const payload = {
      name: this.shiftForm.name.trim(),
      description: `Code: ${this.shiftForm.code.trim()} | ${this.companyWeekPolicyLabel()}`,
      gracePeriodMinutes: Number(this.shiftForm.gracePeriodMinutes) || 15,
      halfDayHours: Number(this.shiftForm.halfDayHours) || 4.5,
      fullDayHours: Number(this.shiftForm.fullDayHours) || 9.0,
      isDefault: false,
      isNightShift: this.shiftForm.name.toLowerCase().includes('night'),
      shiftdays: ALL_DAYS_OF_WEEK.map((dow) => ({
        dayOfWeek: dow,
        startTime: `${start}:00`,
        endTime: `${end}:00`,
        isWeekOff: isWeekOff(dow),
        breakMinutes: 60,
      })),
    };

    const editId = this.editingShiftId();
    if (editId) {
      this.api.updateShiftTemplate(editId, payload).subscribe({
        next: () => {
          this.toast.show('Shift updated successfully!', 'success');
          this.loadShiftTemplates();
          this.closeShiftModal();
        },
        error: (err) => {
          this.toast.show(extractApiError(err, 'Failed to update shift'), 'danger');
        },
      });
    } else {
      this.api.createShiftTemplate(payload).subscribe({
        next: () => {
          this.toast.show('New shift created successfully!', 'success');
          this.loadShiftTemplates();
          this.closeShiftModal();
        },
        error: (err) => {
          this.toast.show(extractApiError(err, 'Failed to create shift'), 'danger');
        },
      });
    }
  }

  protected async deleteShift(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Shift',
      message: 'Are you sure you want to delete this shift template?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;

    this.api.deleteShiftTemplate(id).subscribe({
      next: () => {
        this.toast.show('Shift deleted successfully', 'success');
        this.loadShiftTemplates();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to delete shift'), 'danger');
      },
    });
  }
}
