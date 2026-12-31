import { downloadCsv } from '../../core/utils/csv.util';
import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api/api.service';
import {
  AttendanceReportRow,
  DailyPunchReportRow,
  LeaveReportRow,
  MusterReportRow,
  OvertimeReportRow,
} from '../../core/api/api.models';
import { firstValueFrom, forkJoin, map } from 'rxjs';
import { serverPage } from '../../core/server-page';
import { extractApiError } from '../../core/utils/validation.util';
import { IconDirective } from '../../core/icons/icon.directive';
import { CurrencyService } from '../../core/services/currency.service';
import { ToastService } from '../../core/services/toast.service';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { EmployeeSelectComponent } from '../../shared/employee-select.component';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';

interface PayrollReport {
  m: string;
  emp: number;
  gross: string;
  allow: string;
  ded: string;
  net: string;
  status: string;
}

interface AttendReport {
  n: string;
  code?: string | null;
  dept: string;
  present: number;
  absent: number;
  late: number;
  totalHours: string;
  avg: string;
  rating: string;
}

interface LeaveReport {
  n: string;
  dept?: string | null;
  annual: number;
  sick: number;
  emergency: number;
  unpaid: number;
  other: number;
  allocated: number;
  adjustments: number;
  balance: number;
}

interface OtReport {
  n: string;
  hours: number;
  rate: string;
  amount: string;
  status: string;
}

/** Reports — Analytics, Daily Punch, Muster, Working Hours, Leave Taken, and Payroll Exports. */
@Component({
  selector: 'app-reports',
  imports: [CommonModule, FormsModule, IconDirective, SelectComponent, EmployeeSelectComponent, TablePaginationComponent],
  template: `
    <div class="flex justify-between items-center" style="margin-bottom: 15px; flex-wrap: wrap; gap: 10px;">
      <div>
        <div class="page-title">Reports</div>
        <div class="page-subtitle">Analytics, Muster, Working Hours, Daily Punch &amp; Leave Taken Exports</div>
      </div>
      <div style="display: flex; gap: 8px; flex-wrap: wrap;">
        <button class="btn btn-outline btn-sm" (click)="run(exportActiveCsv())" title="Export active report to CSV">
          <span [appIcon]="'download'"></span> CSV
        </button>
        <button class="btn btn-outline btn-sm" (click)="run(exportActiveTab())" [title]="'Export ' + activeTabLabel() + ' to Excel'">
          <span [appIcon]="'download'"></span> Excel
        </button>
        <button class="btn btn-outline btn-sm" (click)="run(exportActivePdf())" title="Export active report to PDF">
          <span [appIcon]="'download'"></span> PDF
        </button>
        <button class="btn btn-primary btn-sm" (click)="run(exportAllToExcel())" title="Export all report sheets to an Excel workbook">
          <span [appIcon]="'download'"></span> Export All
        </button>
      </div>
    </div>

    <div style="margin-bottom: 20px">
      <div class="tabs mb-4" style="flex-wrap: wrap;">
        @for (t of tabs; track t.id) {
          <button class="tab-btn" [class.active]="tab() === t.id" (click)="selectTab(t.id)" style="display: flex; align-items: center; gap: 8px">
            <span [appIcon]="t.icon"></span> {{ t.label }}
          </button>
        }
      </div>

      @if (tab() === 'payroll') {
        <div class="card">
          <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
            <div class="card-title">Payroll Report (Employee Breakdown)</div>
            <div style="display: flex; gap: 8px; flex-wrap: wrap;">
              <app-select [options]="monthAllOptions" [value]="payMonth()" (valueChange)="payMonth.set($event); payrollPage.set(1)" width="130px" />
              <app-select [options]="yearOptions()" [value]="year()" (valueChange)="year.set($event); payrollPage.set(1)" width="120px" />
              <app-select [options]="departmentFilterOptions()" [value]="payDeptId()" (valueChange)="payDeptId.set($event); payrollPage.set(1)" width="170px" />
              <app-employee-select [pinned]="everyone" [value]="payEmpId()" (valueChange)="payEmpId.set($event); payrollPage.set(1)" width="190px" />
            </div>
          </div>
          <div class="mobile-scroll-hint">
            <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view full report
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th>Department</th>
                  <th>Period</th>
                  <th>Gross Pay</th>
                  <th>Deductions</th>
                  <th>Net Pay</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                @for (r of payrollDetail.rows(); track r.employeeId + '_' + r.month + '_' + r.year) {
                  <tr>
                    <td style="font-weight: 600;">{{ r.employeeName }} <span style="font-size: 11px; color: var(--muted);">({{ r.employeeCode }})</span></td>
                    <td><span class="badge badge-info">{{ r.department }}</span></td>
                    <td>{{ r.month }}/{{ r.year }}</td>
                    <td>{{ money(r.grossPay) }}</td>
                    <td style="color: var(--danger);">{{ money(r.deductions) }}</td>
                    <td style="font-weight: 700; color: var(--success);">{{ money(r.netPay) }}</td>
                    <td><span class="badge badge-success">{{ r.status }}</span></td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="7" style="text-align: center; padding: 24px; color: var(--muted);">
                      No employee payroll records found for the selected filters.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="payrollDetail.total()" [page]="payrollPage()" (pageChange)="payrollPage.set($event)" />
        </div>
      }

      @if (false && tab() === 'payroll') {
        <div class="card">
          <div class="card-header">
            <div class="card-title">Payroll Summary Report</div>
            <div>
              <app-select [options]="yearOptions()" [value]="year()" (valueChange)="year.set($event); payrollPage.set(1)" width="150px" />
            </div>
          </div>
          <div class="mobile-scroll-hint">
            <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view full report
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Month</th>
                  <th>Employees</th>
                  <th class="rpt-col-hide">Gross</th>
                  <th class="rpt-col-hide">Allowances</th>
                  <th class="rpt-col-hide">Deductions</th>
                  <th>Net</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                @for (r of paginatedPayrollRows(); track r.m) {
                  <tr>
                    <td style="font-weight: 700">{{ r.m }}</td>
                    <td>{{ r.emp }}</td>
                    <td class="rpt-col-hide" style="color: var(--text)">{{ r.gross }}</td>
                    <td class="rpt-col-hide" style="color: var(--text)">{{ r.allow }}</td>
                    <td class="rpt-col-hide" style="color: var(--text)">{{ r.ded }}</td>
                    <td style="font-weight: 800; color: var(--p)">{{ r.net }}</td>
                    <td><span class="badge badge-success">{{ r.status }}</span></td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="7" style="text-align: center; padding: 24px; color: var(--muted);">
                      No payroll records found for {{ year() === 'all' ? 'any period' : year() }}.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="filteredPayrollRows().length" [page]="payrollPage()" (pageChange)="payrollPage.set($event)" />
        </div>
      }

      @if (tab() === 'attendance') {
        <div class="card">
          <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
            <div class="card-title">Working Hours &amp; Attendance Report · {{ reportPeriod() }}</div>
            <div style="display: flex; gap: 8px; flex-wrap: wrap;">
              <app-select [options]="monthOptions" [value]="attMonth()" (valueChange)="attMonth.set($event); attendPage.set(1)" width="140px" />
              <app-select [options]="yearNumOptions()" [value]="attYear()" (valueChange)="attYear.set($event); attendPage.set(1)" width="110px" />
              <app-employee-select [pinned]="everyone" [value]="attEmployeeId()" (valueChange)="attEmployeeId.set($event); attendPage.set(1)" width="200px" />
            </div>
          </div>
          <div class="mobile-scroll-hint">
            <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view full report
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th class="rpt-col-hide">Department</th>
                  <th>Present</th>
                  <th>Absent</th>
                  <th class="rpt-col-hide">Late</th>
                  <th>Total Hours</th>
                  <th class="rpt-col-hide">Avg / Day</th>
                </tr>
              </thead>
              <tbody>
                @for (r of attend.rows(); track r.n + (r.code || '')) {
                  <tr>
                    <td style="font-weight: 600">
                      {{ r.n }}
                      @if (r.code) {
                        <span style="font-size: 11px; color: var(--muted); font-weight: 500;">({{ r.code }})</span>
                      }
                    </td>
                    <td class="rpt-col-hide"><span class="badge badge-info">{{ r.dept }}</span></td>
                    <td style="color: var(--text); font-weight: 700">{{ r.present }}</td>
                    <td style="color: var(--text); font-weight: 700">{{ r.absent }}</td>
                    <td class="rpt-col-hide" style="color: var(--text); font-weight: 700">{{ r.late }}</td>
                    <td style="font-weight: 700; color: var(--p)">{{ r.totalHours }}</td>
                    <td class="rpt-col-hide" style="font-weight: 600">{{ r.avg }}</td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="7" style="text-align: center; padding: 24px; color: var(--muted);">
                      No attendance records found for this filter.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="attend.total()" [page]="attendPage()" (pageChange)="attendPage.set($event)" />
        </div>
      }

      @if (tab() === 'dailyPunch') {
        <div class="card">
          <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
            <div class="card-title">Daily Punch Report · {{ dailyDate() }}</div>
            <div style="display: flex; gap: 8px; flex-wrap: wrap; align-items: center;">
              <input class="form-control" type="date" [ngModel]="dailyDate()" (ngModelChange)="dailyDate.set($event); dailyPunchPage.set(1)" style="width: 155px; font-size: 13px;" />
              <app-employee-select [pinned]="everyone" [value]="dailyEmployeeId()" (valueChange)="dailyEmployeeId.set($event); dailyPunchPage.set(1)" width="200px" />
            </div>
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th>Department</th>
                  <th>Check In</th>
                  <th>Check Out</th>
                  <th>Break</th>
                  <th>Work Hours</th>
                  <th>Punches</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                @for (r of dailyPunch.rows(); track r.employeeCode + r.date) {
                  <tr>
                    <td style="font-weight: 600">
                      {{ r.employeeName }}
                      <span style="font-size: 11px; color: var(--muted);">({{ r.employeeCode }})</span>
                    </td>
                    <td><span class="badge badge-info">{{ r.department }}</span></td>
                    <td style="font-weight: 600">{{ r.checkIn || '—' }}</td>
                    <td style="font-weight: 600">{{ r.checkOut || '—' }}</td>
                    <td>{{ r.breakMinutes }}m</td>
                    <td style="font-weight: 700; color: var(--p)">{{ r.workHours.toFixed(2) }}h</td>
                    <td>{{ r.punchCount }}</td>
                    <td><span class="badge badge-primary">{{ r.status }}</span></td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="8" style="text-align: center; padding: 24px; color: var(--muted);">
                      No punch records found for {{ dailyDate() }}.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="dailyPunch.total()" [page]="dailyPunchPage()" (pageChange)="dailyPunchPage.set($event)" />
        </div>
      }

      @if (tab() === 'muster') {
        <div class="card">
          <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
            <div class="card-title">Monthly Muster Report · {{ reportPeriod() }}</div>
            <div style="display: flex; gap: 8px; flex-wrap: wrap;">
              <app-select [options]="monthOptions" [value]="attMonth()" (valueChange)="attMonth.set($event); musterPage.set(1)" width="140px" />
              <app-select [options]="yearNumOptions()" [value]="attYear()" (valueChange)="attYear.set($event); musterPage.set(1)" width="110px" />
              <app-select [options]="departmentFilterOptions()" [value]="attDepartmentId()" (valueChange)="attDepartmentId.set($event); musterPage.set(1)" width="170px" />
              <app-employee-select [pinned]="everyone" [value]="attEmployeeId()" (valueChange)="attEmployeeId.set($event); musterPage.set(1)" width="200px" />
            </div>
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th>Department</th>
                  <th>Present</th>
                  <th>Late</th>
                  <th>Half Day</th>
                  <th>Absent</th>
                  <th>Leave</th>
                  <th>Week Off</th>
                  <th>Holiday</th>
                  <th>Payable Days</th>
                  <th>Total Hours</th>
                </tr>
              </thead>
              <tbody>
                @for (r of muster.rows(); track r.employeeCode) {
                  <tr>
                    <td style="font-weight: 600">
                      {{ r.employeeName }}
                      <span style="font-size: 11px; color: var(--muted);">({{ r.employeeCode }})</span>
                    </td>
                    <td><span class="badge badge-info">{{ r.department }}</span></td>
                    <td style="font-weight: 700; color: #059669">{{ r.present }}</td>
                    <td style="font-weight: 600; color: #d97706">{{ r.late }}</td>
                    <td>{{ r.halfDay }}</td>
                    <td style="font-weight: 700; color: #dc2626">{{ r.absent }}</td>
                    <td style="color: #7c3aed; font-weight: 600">{{ r.leave }}</td>
                    <td>{{ r.weekend }}</td>
                    <td>{{ r.holiday }}</td>
                    <td style="font-weight: 700; color: var(--text)">{{ r.payableDays ?? 0 }}</td>
                    <td style="font-weight: 700; color: var(--p)">{{ r.totalHours.toFixed(1) }}h</td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="11" style="text-align: center; padding: 24px; color: var(--muted);">
                      No muster summary records found for this month.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="muster.total()" [page]="musterPage()" (pageChange)="musterPage.set($event)" />
        </div>
      }

      @if (tab() === 'leave') {
        <div class="card">
          <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 10px;">
            <div class="card-title">Leave Taken Report · {{ leaveYear() }}</div>
            <div style="display: flex; gap: 8px; flex-wrap: wrap;">
              <app-select [options]="yearNumOptions()" [value]="leaveYear()" (valueChange)="leaveYear.set($event); leavePage.set(1)" width="110px" />
              <app-employee-select [pinned]="everyone" [value]="leaveEmployeeId()" (valueChange)="leaveEmployeeId.set($event); leavePage.set(1)" width="200px" />
            </div>
          </div>
          <div class="mobile-scroll-hint">
            <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view full report
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th class="rpt-col-hide">Annual Used</th>
                  <th class="rpt-col-hide">Sick Used</th>
                  <th class="rpt-col-hide">Emergency</th>
                  <th class="rpt-col-hide">Unpaid</th>
                  <th class="rpt-col-hide">Other</th>
                  <th class="rpt-col-hide">Allocated</th>
                  <th>Remaining Balance</th>
                </tr>
              </thead>
              <tbody>
                @for (r of leave.rows(); track r.n) {
                  <tr>
                    <td style="font-weight: 600">
                      {{ r.n }}
                      @if (r.dept) {
                        <span style="font-size: 11px; color: var(--muted);">· {{ r.dept }}</span>
                      }
                    </td>
                    <td class="rpt-col-hide">{{ r.annual }}</td>
                    <td class="rpt-col-hide">{{ r.sick }}</td>
                    <td class="rpt-col-hide">{{ r.emergency }}</td>
                    <td class="rpt-col-hide">{{ r.unpaid }}</td>
                    <td class="rpt-col-hide">{{ r.other }}</td>
                    <td class="rpt-col-hide">{{ r.allocated }}</td>
                    <td style="font-weight: 700; color: var(--p)">{{ r.balance }} days</td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="8" style="text-align: center; padding: 24px; color: var(--muted);">
                      No leave records found.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="leave.total()" [page]="leavePage()" (pageChange)="leavePage.set($event)" />
        </div>
      }

      @if (tab() === 'overtime') {
        <div class="card">
          <div class="card-header">
            <div class="card-title">Overtime Report · {{ reportPeriod() }}</div>
          </div>
          <div class="mobile-scroll-hint">
            <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view full report
          </div>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Employee</th>
                  <th>OT Hours</th>
                  <th class="rpt-col-hide">OT Rate</th>
                  <th>OT Amount</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                @for (r of ot.rows(); track r.n) {
                  <tr>
                    <td style="font-weight: 600">{{ r.n }}</td>
                    <td>{{ r.hours }}</td>
                    <td class="rpt-col-hide">{{ r.rate }}</td>
                    <td style="font-weight: 700; color: var(--p)">{{ r.amount }}</td>
                    <td><span class="badge" [class]="r.status === 'Approved' ? 'badge-success' : 'badge-warning'">{{ r.status }}</span></td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="5" style="text-align: center; padding: 24px; color: var(--muted);">
                      No overtime records found.
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <app-table-pagination [total]="ot.total()" [page]="otPage()" (pageChange)="otPage.set($event)" />
        </div>
      }
    </div>
  `,
  styles: [
    `
      thead th,
      tbody td {
        white-space: nowrap;
      }
      .table-wrap {
        width: 100%;
        overflow-x: auto !important;
        -webkit-overflow-scrolling: touch !important;
        scrollbar-width: thin;
        scrollbar-color: var(--p) rgba(0, 0, 0, 0.08);
      }
      .table-wrap::-webkit-scrollbar {
        height: 7px !important;
        display: block !important;
      }
      .table-wrap::-webkit-scrollbar-track {
        background: rgba(0, 0, 0, 0.05) !important;
        border-radius: 4px;
      }
      .table-wrap::-webkit-scrollbar-thumb {
        background: var(--p) !important;
        border-radius: 4px;
      }
      .table-wrap table {
        min-width: 680px !important;
        width: 100%;
      }
      .mobile-scroll-hint {
        display: none;
      }
      @media (max-width: 768px) {
        .mobile-scroll-hint {
          display: flex;
          align-items: center;
          gap: 6px;
          font-size: 11px;
          color: var(--p);
          background: rgba(37, 99, 235, 0.07);
          padding: 6px 12px;
          border-radius: 6px;
          margin-bottom: 8px;
          font-weight: 600;
        }
      }
    `,
  ],
})
export class ReportsComponent implements OnInit {
  protected readonly toast = inject(ToastService);
  private readonly api = inject(ApiService);
  private readonly currencyService = inject(CurrencyService);

  protected readonly tabs = [
    { id: 'payroll', label: 'Payroll Summary', icon: 'money' },
    { id: 'attendance', label: 'Working Hours & Attendance', icon: 'clock' },
    { id: 'dailyPunch', label: 'Daily Punch Report', icon: 'clock' },
    { id: 'muster', label: 'Muster Report', icon: 'calendar' },
    { id: 'leave', label: 'Leave Taken Report', icon: 'leave' },
    { id: 'overtime', label: 'Overtime', icon: 'clock' },
  ] as const;

  protected readonly tab = signal<'payroll' | 'attendance' | 'dailyPunch' | 'muster' | 'leave' | 'overtime'>('payroll');

  protected readonly activeTabLabel = computed(() => {
    const current = this.tabs.find((t) => t.id === this.tab());
    return current ? current.label : 'Report';
  });

  protected readonly year = signal(String(new Date().getFullYear()));
  protected readonly attYear = signal(String(new Date().getFullYear()));
  protected readonly attMonth = signal(String(new Date().getMonth() + 1));
  protected readonly attEmployeeId = signal('');
  protected readonly dailyDate = signal(new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date()));
  protected readonly dailyEmployeeId = signal('');
  protected readonly leaveYear = signal(String(new Date().getFullYear()));
  protected readonly leaveEmployeeId = signal('');

  protected readonly everyone: SelectOption[] = [{ v: '', l: 'All Employees' }];

  protected readonly monthOptions: SelectOption[] = [
    { v: '1', l: 'January' },
    { v: '2', l: 'February' },
    { v: '3', l: 'March' },
    { v: '4', l: 'April' },
    { v: '5', l: 'May' },
    { v: '6', l: 'June' },
    { v: '7', l: 'July' },
    { v: '8', l: 'August' },
    { v: '9', l: 'September' },
    { v: '10', l: 'October' },
    { v: '11', l: 'November' },
    { v: '12', l: 'December' },
  ];

  protected readonly yearNumOptions = computed<SelectOption[]>(() => {
    const cur = new Date().getFullYear();
    return [cur, cur - 1, cur - 2].map((y) => ({ v: String(y), l: String(y) }));
  });

  protected readonly payrollRows = signal<PayrollReport[]>([]);

  protected readonly yearOptions = computed<SelectOption[]>(() => {
    const yearSet = new Set<string>();
    const curYear = new Date().getFullYear();
    yearSet.add(curYear.toString());
    yearSet.add((curYear - 1).toString());
    yearSet.add((curYear - 2).toString());

    for (const r of this.payrollRows()) {
      const match = r.m.match(/\b(20\d{2})\b/);
      if (match) {
        yearSet.add(match[1]);
      }
    }

    const sorted = Array.from(yearSet).sort((a, b) => b.localeCompare(a));
    return [
      { v: 'all', l: 'All Years' },
      ...sorted.map((y) => ({ v: y, l: y })),
    ];
  });

  protected readonly filteredPayrollRows = computed(() => {
    const selectedYear = this.year();
    const rows = this.payrollRows();
    if (!selectedYear || selectedYear === 'all') {
      return rows;
    }
    return rows.filter((r) => r.m.includes(selectedYear));
  });

  protected readonly reportPeriod = computed(() => {
    const t = this.tab();
    if (t === 'attendance' || t === 'muster') {
      const mName = this.monthOptions.find((m) => m.v === this.attMonth())?.l || this.attMonth();
      return `${mName} ${this.attYear()}`;
    }
    if (t === 'dailyPunch') return this.dailyDate();
    if (t === 'leave') return this.leaveYear();
    const y = this.year();
    return !y || y === 'all' ? 'All Time' : y;
  });

  protected readonly departmentFilterOptions = signal<SelectOption[]>([{ v: '', l: 'All Departments' }]);
  protected readonly payMonth = signal<string>('');
  protected readonly payDeptId = signal<string>('');
  protected readonly payEmpId = signal<string>('');
  protected readonly attDepartmentId = signal<string>('');
  protected readonly monthAllOptions: SelectOption[] = [
    { v: '', l: 'All Months' },
    { v: '1', l: 'January' }, { v: '2', l: 'February' }, { v: '3', l: 'March' },
    { v: '4', l: 'April' }, { v: '5', l: 'May' }, { v: '6', l: 'June' },
    { v: '7', l: 'July' }, { v: '8', l: 'August' }, { v: '9', l: 'September' },
    { v: '10', l: 'October' }, { v: '11', l: 'November' }, { v: '12', l: 'December' },
  ];
  protected readonly payrollPage = signal(1);
  protected readonly attendPage = signal(1);
  protected readonly dailyPunchPage = signal(1);
  protected readonly musterPage = signal(1);
  protected readonly leavePage = signal(1);
  protected readonly otPage = signal(1);

  // Each report is loaded when its tab is opened, one page at a time. Exports ask for every row.
  protected readonly payrollDetail = serverPage({
    page: this.payrollPage,
    active: computed(() => this.tab() === 'payroll'),
    query: computed(() => ({
      month: this.payMonth(),
      year: this.year() === 'all' ? '' : this.year(),
      departmentId: this.payDeptId(),
      employeeId: this.payEmpId(),
    })),
    fetch: (query, page, pageSize) => this.api.page<any>('/reports/payroll-detail', { ...query, page, pageSize }),
  });

  protected readonly attend = serverPage({
    page: this.attendPage,
    active: computed(() => this.tab() === 'attendance'),
    query: computed(() => ({ year: this.attYear(), month: this.attMonth(), employeeId: this.attEmployeeId() })),
    fetch: (query, page, pageSize) =>
      this.api.page<AttendanceReportRow>('/reports/attendance', { ...query, page, pageSize }).pipe(
        map((res) => ({
          items: res.items.map((r): AttendReport => ({
            n: r.employee,
            code: r.employeeCode ?? null,
            dept: r.department,
            present: r.present,
            absent: r.absent,
            late: r.late,
            totalHours: `${(r.totalHours ?? 0).toFixed(1)}h`,
            avg: `${r.averageHours.toFixed(1)}h`,
            rating: r.rating,
          })),
          total: res.total,
        })),
      ),
  });

  protected readonly dailyPunch = serverPage({
    page: this.dailyPunchPage,
    active: computed(() => this.tab() === 'dailyPunch'),
    query: computed(() => ({ date: this.dailyDate(), employeeId: this.dailyEmployeeId() })),
    fetch: (query, page, pageSize) => this.api.page<DailyPunchReportRow>('/reports/daily-punches', { ...query, page, pageSize }),
  });

  protected readonly muster = serverPage({
    page: this.musterPage,
    active: computed(() => this.tab() === 'muster'),
    query: computed(() => ({
      year: this.attYear(),
      month: this.attMonth(),
      employeeId: this.attEmployeeId(),
      departmentId: this.attDepartmentId(),
    })),
    fetch: (query, page, pageSize) => this.api.page<MusterReportRow>('/reports/muster', { ...query, page, pageSize }),
  });

  protected readonly leave = serverPage({
    page: this.leavePage,
    active: computed(() => this.tab() === 'leave'),
    query: computed(() => ({ year: this.leaveYear(), employeeId: this.leaveEmployeeId() })),
    fetch: (query, page, pageSize) =>
      this.api.page<LeaveReportRow>('/reports/leave', { ...query, page, pageSize }).pipe(
        map((res) => ({
          items: res.items.map((r): LeaveReport => ({
            n: r.employee,
            dept: r.department ?? null,
            annual: r.annualUsed,
            sick: r.sickUsed,
            emergency: r.emergencyUsed,
            unpaid: r.unpaidUsed,
            other: r.otherUsed ?? 0,
            allocated: r.totalAllocated ?? 0,
            adjustments: r.adjustments ?? 0,
            balance: r.balance,
          })),
          total: res.total,
        })),
      ),
  });

  protected readonly ot = serverPage({
    page: this.otPage,
    active: computed(() => this.tab() === 'overtime'),
    query: signal({}),
    fetch: (_query, page, pageSize) =>
      this.api.page<OvertimeReportRow>('/reports/overtime', { page, pageSize }).pipe(
        map((res) => ({
          items: res.items.map((r): OtReport => ({
            n: r.employee,
            hours: r.hours,
            rate: r.rate,
            amount: this.money(r.amount),
            status: r.status,
          })),
          total: res.total,
        })),
      ),
  });

  protected readonly paginatedPayrollRows = computed(() => paginateSlice(this.filteredPayrollRows(), this.payrollPage()));

  protected selectTab(id: 'payroll' | 'attendance' | 'dailyPunch' | 'muster' | 'leave' | 'overtime'): void {
    this.tab.set(id);
    this.payrollPage.set(1);
    this.attendPage.set(1);
    this.dailyPunchPage.set(1);
    this.musterPage.set(1);
    this.leavePage.set(1);
    this.otPage.set(1);
  }

  ngOnInit(): void {
    this.api.reportsPayroll().subscribe({
      next: (rows) => {
        this.payrollRows.set(
          rows.map((r) => ({
            m: r.month,
            emp: r.employees,
            gross: this.money(r.gross),
            allow: this.money(r.allowances),
            ded: this.money(r.deductions),
            net: this.money(r.net),
            status: r.status,
          })),
        );
        if (rows.length > 0) {
          const match = rows[0].month.match(/\b(20\d{2})\b/);
          if (match && this.year() !== match[1] && !rows.some((r) => r.month.includes(this.year()))) {
            this.year.set(match[1]);
          }
        }
      },
      error: () => { },
    });

    this.api.departments().subscribe({
      next: (depts) => {
        this.departmentFilterOptions.set([
          { v: '', l: 'All Departments' },
          ...(depts || []).map((d) => ({ v: d.id, l: d.name })),
        ]);
      },
      error: () => { },
    });

  }

  private async getActiveExportDataset(): Promise<{ title: string; headers: string[]; rows: (string | number)[][] } | null> {
    const current = this.tab();
    if (current === 'payroll') {
      const rows = await firstValueFrom(this.payrollDetail.all());
      if (rows.length === 0) return null;
      return {
        title: 'Payroll Report',
        headers: ['Code', 'Employee', 'Department', 'Month/Year', 'Gross Pay', 'Deductions', 'Net Pay', 'Status'],
        rows: rows.map((r) => [r.employeeCode, r.employeeName, r.department, `${r.month}/${r.year}`, r.grossPay, r.deductions, r.netPay, r.status]),
      };
    }
    if (current === 'muster') {
      const rows = await firstValueFrom(this.muster.all());
      if (rows.length === 0) return null;
      return {
        title: 'Muster Report',
        headers: ['Code', 'Employee', 'Department', 'Present', 'Late', 'Half Day', 'Absent', 'Leave', 'Week Off', 'Holiday', 'Payable Days', 'Total Hours'],
        rows: rows.map((r) => [r.employeeCode, r.employeeName, r.department, r.present, r.late, r.halfDay, r.absent, r.leave, r.weekend, r.holiday, r.payableDays ?? 0, r.totalHours]),
      };
    }
    return null;
  }

  /** Exports read every row from the server first, so a failed request must be shown. */
  protected run(work: Promise<void>): void {
    work.catch((error) => this.toast.show(extractApiError(error, 'Could not export the report.'), 'danger'));
  }

  protected async exportActiveCsv(): Promise<void> {
    const ds = await this.getActiveExportDataset();
    if (!ds) {
      return this.exportActiveTab();
    }
    downloadCsv(`HRMS_${ds.title.replace(/\s+/g, '_')}.csv`, ds.headers, ds.rows);
  }

  protected async exportActivePdf(): Promise<void> {
    const ds = await this.getActiveExportDataset();
    if (!ds) {
      this.toast.show('No records available to export as PDF for this tab.', 'warning');
      return;
    }
    const { jsPDF } = await import('jspdf');
    const doc = new jsPDF({ orientation: 'landscape', unit: 'mm', format: 'a4' });
    const pageWidth = doc.internal.pageSize.getWidth();
    const pageHeight = doc.internal.pageSize.getHeight();
    const margin = 12;
    const tableWidth = pageWidth - margin * 2;
    const colCount = ds.headers.length;

    // Give text-heavy columns slightly more width than numeric/short columns
    const weights = ds.headers.map((h) => {
      const lower = h.toLowerCase();
      if (lower.includes('employee') || lower.includes('department')) return 1.8;
      if (lower.includes('code') || lower.includes('status') || lower.includes('month')) return 1.0;
      return 0.9;
    });
    const totalWeight = weights.reduce((a, b) => a + b, 0);
    const colWidths = weights.map((w) => (w / totalWeight) * tableWidth);

    const drawHeader = (startY: number): number => {
      doc.setFont('helvetica', 'bold');
      doc.setFontSize(13);
      doc.setTextColor(15, 23, 42);
      doc.text(`HRMS - ${ds.title}`, margin, startY);
      doc.setFont('helvetica', 'normal');
      doc.setFontSize(8.5);
      doc.setTextColor(100, 116, 139);
      doc.text(`Period: ${this.reportPeriod()}   |   Total Records: ${ds.rows.length}`, margin, startY + 5);

      const headerY = startY + 9;
      const headerH = 8;
      doc.setFillColor(30, 41, 59);
      doc.rect(margin, headerY, tableWidth, headerH, 'F');
      doc.setFont('helvetica', 'bold');
      doc.setFontSize(8);
      doc.setTextColor(255, 255, 255);

      let x = margin;
      for (let i = 0; i < colCount; i++) {
        const w = colWidths[i];
        doc.text(String(ds.headers[i]), x + 2, headerY + 5.3, { maxWidth: w - 4 });
        x += w;
      }
      return headerY + headerH;
    };

    let y = drawHeader(12);
    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8);

    for (let rIdx = 0; rIdx < ds.rows.length; rIdx++) {
      const row = ds.rows[rIdx];
      const cellLines = row.map((cell, i) => doc.splitTextToSize(String(cell ?? ''), colWidths[i] - 4) as string[]);
      const maxLines = Math.max(1, ...cellLines.map((l) => l.length));
      const rowH = maxLines * 4.2 + 3.2;

      if (y + rowH > pageHeight - 12) {
        doc.addPage();
        y = drawHeader(12);
        doc.setFont('helvetica', 'normal');
        doc.setFontSize(8);
      }

      if (rIdx % 2 === 1) {
        doc.setFillColor(248, 250, 252);
        doc.rect(margin, y, tableWidth, rowH, 'F');
      }

      doc.setDrawColor(226, 232, 240);
      doc.setTextColor(30, 41, 59);
      let x = margin;
      for (let i = 0; i < colCount; i++) {
        const w = colWidths[i];
        doc.rect(x, y, w, rowH, 'S');
        doc.text(cellLines[i], x + 2, y + 4.8);
        x += w;
      }
      y += rowH;
    }

    doc.save(`HRMS_${ds.title.replace(/\s+/g, '_')}.pdf`);
  }

  protected async exportActiveTab(): Promise<void> {
    const current = this.tab();
    const period = this.reportPeriod().replace(/\s+/g, '_');

    if (current === 'payroll') {
      const rows = this.filteredPayrollRows();
      if (rows.length === 0) {
        this.toast.show('No payroll records to export for this period', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Payroll Summary',
          headers: ['Month', 'Employees', 'Gross', 'Allowances', 'Deductions', 'Net', 'Status'],
          rows: rows.map((r) => [r.m, r.emp, r.gross, r.allow, r.ded, r.net, r.status]),
        }],
        `HRMS_Payroll_Report_${period}`
      );
    } else if (current === 'attendance') {
      const rows = await firstValueFrom(this.attend.all());
      if (rows.length === 0) {
        this.toast.show('No attendance records to export', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Working Hours',
          headers: ['Employee', 'Code', 'Department', 'Present', 'Absent', 'Late', 'Total Hours', 'Avg / Day'],
          rows: rows.map((r) => [r.n, r.code || '', r.dept, r.present, r.absent, r.late, r.totalHours, r.avg]),
        }],
        `HRMS_Working_Hours_Report_${period}`
      );
    } else if (current === 'dailyPunch') {
      const rows = await firstValueFrom(this.dailyPunch.all());
      if (rows.length === 0) {
        this.toast.show('No daily punch records to export', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Daily Punch Report',
          headers: ['Date', 'Code', 'Employee', 'Department', 'Check In', 'Check Out', 'Break (min)', 'Work Hours', 'Punches', 'Status'],
          rows: rows.map((r) => [r.date, r.employeeCode, r.employeeName, r.department, r.checkIn || '—', r.checkOut || '—', r.breakMinutes, r.workHours, r.punchCount, r.status]),
        }],
        `HRMS_Daily_Punch_${period}`
      );
    } else if (current === 'muster') {
      const rows = await firstValueFrom(this.muster.all());
      if (rows.length === 0) {
        this.toast.show('No muster records to export', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Muster Report',
          headers: ['Code', 'Employee', 'Department', 'Present', 'Late', 'Half Day', 'Absent', 'Leave', 'Week Off', 'Holiday', 'Total Hours'],
          rows: rows.map((r) => [r.employeeCode, r.employeeName, r.department, r.present, r.late, r.halfDay, r.absent, r.leave, r.weekend, r.holiday, r.totalHours]),
        }],
        `HRMS_Muster_Report_${period}`
      );
    } else if (current === 'leave') {
      const rows = await firstValueFrom(this.leave.all());
      if (rows.length === 0) {
        this.toast.show('No leave records to export', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Leave Taken Report',
          headers: ['Employee', 'Department', 'Annual Used', 'Sick Used', 'Emergency Used', 'Unpaid Used', 'Other Used', 'Allocated', 'Balance'],
          rows: rows.map((r) => [r.n, r.dept || '', r.annual, r.sick, r.emergency, r.unpaid, r.other, r.allocated, r.balance]),
        }],
        `HRMS_Leave_Taken_Report_${period}`
      );
    } else if (current === 'overtime') {
      const rows = await firstValueFrom(this.ot.all());
      if (rows.length === 0) {
        this.toast.show('No overtime records to export', 'warning');
        return;
      }
      this.downloadExcelWorkbook(
        [{
          name: 'Overtime Report',
          headers: ['Employee', 'OT Hours', 'OT Rate', 'OT Amount', 'Status'],
          rows: rows.map((r) => [r.n, r.hours, r.rate, r.amount, r.status]),
        }],
        `HRMS_Overtime_Report_${period}`
      );
    }

    this.toast.show(`${this.activeTabLabel()} exported to Excel successfully`, 'success');
  }

  protected async exportAllToExcel(): Promise<void> {
    const period = this.reportPeriod().replace(/\s+/g, '_');
    const payrollData = this.filteredPayrollRows().length > 0 ? this.filteredPayrollRows() : this.payrollRows();
    const [attend, daily, muster, leave, overtime] = await firstValueFrom(
      forkJoin([this.attend.all(), this.dailyPunch.all(), this.muster.all(), this.leave.all(), this.ot.all()]),
    );

    const sheets = [
      {
        name: 'Payroll Summary',
        headers: ['Month', 'Employees', 'Gross', 'Allowances', 'Deductions', 'Net', 'Status'],
        rows: payrollData.map((r) => [r.m, r.emp, r.gross, r.allow, r.ded, r.net, r.status]),
      },
      {
        name: 'Working Hours',
        headers: ['Employee', 'Code', 'Department', 'Present', 'Absent', 'Late', 'Total Hours', 'Avg / Day'],
        rows: attend.map((r) => [r.n, r.code || '', r.dept, r.present, r.absent, r.late, r.totalHours, r.avg]),
      },
      {
        name: 'Daily Punch Report',
        headers: ['Date', 'Code', 'Employee', 'Department', 'Check In', 'Check Out', 'Break (min)', 'Work Hours', 'Punches', 'Status'],
        rows: daily.map((r) => [r.date, r.employeeCode, r.employeeName, r.department, r.checkIn || '—', r.checkOut || '—', r.breakMinutes, r.workHours, r.punchCount, r.status]),
      },
      {
        name: 'Muster Report',
        headers: ['Code', 'Employee', 'Department', 'Present', 'Late', 'Half Day', 'Absent', 'Leave', 'Week Off', 'Holiday', 'Total Hours'],
        rows: muster.map((r) => [r.employeeCode, r.employeeName, r.department, r.present, r.late, r.halfDay, r.absent, r.leave, r.weekend, r.holiday, r.totalHours]),
      },
      {
        name: 'Leave Taken Report',
        headers: ['Employee', 'Department', 'Annual Used', 'Sick Used', 'Emergency Used', 'Unpaid Used', 'Other Used', 'Allocated', 'Balance'],
        rows: leave.map((r) => [r.n, r.dept || '', r.annual, r.sick, r.emergency, r.unpaid, r.other, r.allocated, r.balance]),
      },
      {
        name: 'Overtime Report',
        headers: ['Employee', 'OT Hours', 'OT Rate', 'OT Amount', 'Status'],
        rows: overtime.map((r) => [r.n, r.hours, r.rate, r.amount, r.status]),
      },
    ];

    this.downloadExcelWorkbook(sheets, `HRMS_All_Reports_${period}`);
    this.toast.show('All reports exported to Excel successfully', 'success');
  }

  private escapeXml(value: unknown): string {
    if (value === null || value === undefined) return '';
    return String(value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&apos;');
  }

  private buildWorksheetXml(name: string, headers: string[], rows: (string | number)[][]): string {
    const safeSheetName = this.escapeXml(name.replace(/[\[\]*?:/\\]/g, '').slice(0, 31));
    let xml = `  <Worksheet ss:Name="${safeSheetName}">\n`;
    xml += '    <Table>\n';

    // Header Row
    xml += '      <Row ss:Height="24">\n';
    for (const h of headers) {
      xml += `        <Cell ss:StyleID="HeaderStyle"><Data ss:Type="String">${this.escapeXml(h)}</Data></Cell>\n`;
    }
    xml += '      </Row>\n';

    // Data Rows
    for (const row of rows) {
      xml += '      <Row ss:Height="20">\n';
      for (const val of row) {
        const isNum = typeof val === 'number';
        const type = isNum ? 'Number' : 'String';
        xml += `        <Cell ss:StyleID="DataStyle"><Data ss:Type="${type}">${this.escapeXml(val)}</Data></Cell>\n`;
      }
      xml += '      </Row>\n';
    }

    xml += '    </Table>\n';
    xml += '  </Worksheet>\n';
    return xml;
  }

  private downloadExcelWorkbook(
    sheets: { name: string; headers: string[]; rows: (string | number)[][] }[],
    baseFilename: string
  ): void {
    let xml = '<?xml version="1.0" encoding="utf-8"?>\n';
    xml += '<?mso-application progid="Excel.Sheet"?>\n';
    xml += '<Workbook xmlns="urn:schemas-microsoft-com:office:spreadsheet"\n';
    xml += ' xmlns:o="urn:schemas-microsoft-com:office:office"\n';
    xml += ' xmlns:x="urn:schemas-microsoft-com:office:excel"\n';
    xml += ' xmlns:ss="urn:schemas-microsoft-com:office:spreadsheet"\n';
    xml += ' xmlns:html="http://www.w3.org/TR/REC-html40">\n';
    xml += '  <Styles>\n';
    xml += '    <Style ss:ID="Default" ss:Name="Normal">\n';
    xml += '      <Alignment ss:Vertical="Center"/>\n';
    xml += '      <Font ss:FontName="Calibri" ss:Size="11" ss:Color="#1E293B"/>\n';
    xml += '    </Style>\n';
    xml += '    <Style ss:ID="HeaderStyle">\n';
    xml += '      <Alignment ss:Horizontal="Center" ss:Vertical="Center"/>\n';
    xml += '      <Borders>\n';
    xml += '        <Border ss:Position="Bottom" ss:LineStyle="Continuous" ss:Weight="1" ss:Color="#CBD5E1"/>\n';
    xml += '      </Borders>\n';
    xml += '      <Font ss:FontName="Calibri" ss:Size="11" ss:Color="#FFFFFF" ss:Bold="1"/>\n';
    xml += '      <Interior ss:Color="#2563EB" ss:Pattern="Solid"/>\n';
    xml += '    </Style>\n';
    xml += '    <Style ss:ID="DataStyle">\n';
    xml += '      <Alignment ss:Vertical="Center"/>\n';
    xml += '      <Borders>\n';
    xml += '        <Border ss:Position="Bottom" ss:LineStyle="Continuous" ss:Weight="1" ss:Color="#F1F5F9"/>\n';
    xml += '      </Borders>\n';
    xml += '      <Font ss:FontName="Calibri" ss:Size="10" ss:Color="#334155"/>\n';
    xml += '    </Style>\n';
    xml += '  </Styles>\n';

    for (const sheet of sheets) {
      xml += this.buildWorksheetXml(sheet.name, sheet.headers, sheet.rows);
    }

    xml += '</Workbook>';

    const blob = new Blob([xml], { type: 'application/vnd.ms-excel;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${baseFilename}.xls`;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    URL.revokeObjectURL(url);
  }

  private money(value: number): string {
    return `${this.currencyService.currencySymbol()}${value.toLocaleString()}`;
  }

  protected ratingClass(rating: string): string {
    return `badge-${rating === 'Excellent' ? 'success' : rating === 'Good' ? 'primary' : rating === 'Average' ? 'warning' : 'danger'}`;
  }
}
