import { CommonModule } from '@angular/common';
import { AfterViewInit, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { forkJoin, of } from 'rxjs';
import { catchError } from 'rxjs/operators';
import jsPDF from 'jspdf';
import { ApiService } from '../../core/api/api.service';
import { CompanySettings, EmployeeListItem, PayrollGroup, PayrollRun, PayrollRunPreview, PayrollRunPreviewRow, Payslip, SavePayrollGroupRequest } from '../../core/api/api.models';
import { NotificationStateService } from '../../core/services/notification-state.service';
import { IconDirective } from '../../core/icons/icon.directive';
import { PermissionService } from '../../core/services/permission.service';
import { ToastService } from '../../core/services/toast.service';
import { UiService } from '../../core/services/ui.service';
import { CurrencyService } from '../../core/services/currency.service';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { amountInWords } from '../../core/utils/payroll-utils';
import { extractApiError } from '../../core/utils/validation.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { NoAutofillDirective } from '../../shared/no-autofill.directive';
import { SelectComponent, SelectOption } from '../../shared/select.component';

export interface ComprehensivePayrollRow {
  empId: string;
  fullEmpId?: string;
  name: string;
  department: string;
  designation: string;
  fullDay: number;
  halfDay: number;
  offDay: number;
  paidLeave: number;
  unpaidLeave: number;
  overtimeHours: number;
  loanAdvance: number;
  basicSalary: number;
  allowances: number;
  deductions: number;
  grossEarnings: number;
  netPay: number;
  status: 'Processed' | 'Pending' | 'On Hold';
  bankName?: string;
  accountNumber?: string;
  ifscCode?: string;
  reductionPercent?: number;
}

@Component({
  selector: 'app-payroll',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, NoAutofillDirective, SelectComponent],
  template: `
    <div class="flex justify-end items-center" style="margin-bottom: 20px; flex-wrap: wrap; gap: 12px;">
      <div class="flex gap-2">
        <button class="btn btn-outline btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="exportCsv()">
          <span [appIcon]="'download'"></span> Export CSV
        </button>
        @if (perms.canCreate('Payroll')) {
          <button class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="openRunModal()">
            <span [appIcon]="'arrow_right'"></span> Finalize Monthly Payroll
          </button>
        }
      </div>
    </div>

    <!-- KPIs (3-Card Summary: Gross, Deductions, Net) -->
    <div class="payroll-kpis-grid">
      @for (k of kpis(); track k.l) {
        <div class="kpi-card payroll-kpi-card">
          <div class="kpi-icon" [style.background]="k.c + '18'" [style.color]="k.c">
            <span [appIcon]="'money'"></span>
          </div>
          <div class="kpi-value payroll-kpi-val">{{ k.v }}</div>
          <div class="kpi-label payroll-kpi-lbl">{{ k.l }}</div>
        </div>
      }
    </div>

    <!-- Payroll Tabs -->
    <div class="tabs-nav-bar" style="display: flex; gap: 8px; border-bottom: 1px solid var(--border); margin-bottom: 20px; flex-wrap: wrap;">
      <button 
        class="tab-btn" 
        [style.border-bottom]="activeTab() === 'groups' ? '2.5px solid var(--p)' : 'none'"
        [style.color]="activeTab() === 'groups' ? 'var(--p)' : 'var(--muted)'"
        [style.font-weight]="activeTab() === 'groups' ? '700' : '500'"
        style="padding: 10px 18px; font-size: 13px; border: none; background: transparent; cursor: pointer; display: inline-flex; align-items: center; gap: 6px;"
        (click)="activeTab.set('groups'); loadPayrollGroups()"
      >
        <span>Payroll Groups</span>
        <span style="background: var(--bg); border: 1px solid var(--border); color: var(--muted); font-size: 11px; font-weight: 700; padding: 1px 7px; border-radius: 999px;">
          {{ payrollGroups().length }}
        </span>
      </button>
      <button 
        class="tab-btn" 
        [style.border-bottom]="activeTab() === 'monthly' ? '2.5px solid var(--p)' : 'none'"
        [style.color]="activeTab() === 'monthly' ? 'var(--p)' : 'var(--muted)'"
        [style.font-weight]="activeTab() === 'monthly' ? '700' : '500'"
        style="padding: 10px 18px; font-size: 13px; border: none; background: transparent; cursor: pointer;"
        (click)="activeTab.set('monthly')"
      >
        Payroll Register
      </button>
      <button 
        class="tab-btn" 
        [style.border-bottom]="activeTab() === 'history' ? '2.5px solid var(--p)' : 'none'"
        [style.color]="activeTab() === 'history' ? 'var(--p)' : 'var(--muted)'"
        [style.font-weight]="activeTab() === 'history' ? '700' : '500'"
        style="padding: 10px 18px; font-size: 13px; border: none; background: transparent; cursor: pointer; display: inline-flex; align-items: center; gap: 6px;"
        (click)="activeTab.set('history')"
      >
        <span>All Finalized Months History</span>
        @if (payrollRuns().length > 0) {
          <span style="background: var(--p-soft); color: var(--p); font-size: 11px; font-weight: 700; padding: 1px 7px; border-radius: 999px;">
            {{ payrollRuns().length }}
          </span>
        }
      </button>
    </div>

    @if (activeTab() === 'monthly') {
    <!-- Payroll Register Card -->
    <div class="card">
      <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px;">
        <div class="card-title">Payroll Register</div>
        
        <div style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
          <!-- Instant Search Input with Icon and Clear Button -->
          <div style="position: relative; display: flex; align-items: center;">
            <span style="position: absolute; left: 10px; color: var(--muted); pointer-events: none; display: flex;">
              <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/></svg>
            </span>
            <input 
              #searchInput
              type="search" 
              id="payroll_search_filter_query"
              name="payroll_search_filter_query"
              class="form-control" 
              placeholder="Search employee or code..." 
              style="width: 220px; font-size: 12px; padding: 6px 28px 6px 30px;"
              [value]="searchKeyword()"
              [readOnly]="isSearchReadonly()"
              (focus)="enableSearchEdit()"
              (pointerdown)="enableSearchEdit()"
              (keydown)="onSearchKeydown()"
              (input)="onSearchInput($any($event.target).value, $event)"
              (change)="onSearchInput($any($event.target).value, $event)"
              (search)="onSearchInput($any($event.target).value, $event)"
              autocomplete="off"
              autocorrect="off"
              autocapitalize="off"
              spellcheck="false"
              data-lpignore="true"
              data-1p-ignore="true"
              data-bwignore="true"
              data-form-type="other"
              role="searchbox"
            />
            @if (searchKeyword()) {
              <button 
                type="button" 
                (click)="clearSearch()"
                style="position: absolute; right: 8px; background: none; border: none; font-size: 13px; cursor: pointer; color: var(--muted); padding: 2px 4px; display: flex; align-items: center;"
                title="Clear search"
              >
                ✕
              </button>
            }
          </div>

          <app-select
            width="152px"
            [options]="deptFilterOptions"
            [value]="selectedDept()"
            (valueChange)="selectedDept.set($event); payrollPage.set(1)"
          />
          <input 
            type="month" 
            class="form-control" 
            style="width: 140px; font-size: 12px; padding: 6px 10px;"
            [value]="selectedMonth()" 
            (change)="onMonthChange($any($event.target).value)"
          />
        </div>
      </div>

      <div class="table-wrap payroll-scroll-container" style="overflow-x: auto;">
        <table style="min-width: 1000px; width: 100%;">
          <thead style="position: sticky; top: 0; z-index: 5; background: var(--surface);">
            <tr>
              <th style="min-width: 180px; background: inherit;">Employee</th>
              <th style="background: inherit;">Department</th>
              <th style="background: inherit;">Designation</th>
              <th style="background: inherit;">Full Day</th>
              <th style="background: inherit;">Half Day</th>
              <th style="background: inherit;">Paid Leave</th>
              <th style="background: inherit;">Unpaid</th>
              <th style="background: inherit;">Gross</th>
              <th style="background: inherit;">Deductions</th>
              <th style="background: inherit;">Net Pay</th>
              <th style="background: inherit;">Status</th>
              <th style="background: inherit;">Action</th>
            </tr>
          </thead>
          <tbody>
            @for (r of paginatedRows(); track (r.empId + '_' + r.name + '_' + $index)) {
              <tr>
                <td>
                  <div class="table-avatar">
                    <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p); font-weight: 700;">
                      {{ r.name.charAt(0) }}
                    </div>
                    <div>
                      <div style="font-weight: 700; font-size: 13px;">{{ r.name }}</div>
                      <div style="font-size: 11px; color: var(--muted);">{{ r.empId }}</div>
                    </div>
                  </div>
                </td>
                <td><span class="badge badge-primary">{{ r.department }}</span></td>
                <td style="font-size: 12px; color: var(--muted);">{{ r.designation }}</td>
                <td style="font-weight: 600;">
                  {{ r.fullDay }}
                  @if (isCurrentOngoingMonth() && daysLeftInMonth() > 0) {
                    <span style="font-size: 11px; font-weight: 600; color: #d97706; margin-left: 3px;" [attr.data-tooltip]="daysLeftInMonth() + ' working days remaining in ' + activeMonthLabel()">
                      ({{ daysLeftInMonth() }} days left)
                    </span>
                  }
                </td>
                <td style="color: var(--warning); font-weight: 600;">{{ r.halfDay }}</td>
                <td style="color: var(--success); font-weight: 600;">{{ r.paidLeave }}</td>
                <td style="color: var(--danger); font-weight: 600;">{{ r.unpaidLeave }}</td>
                <td style="font-weight: 700;">{{ currencySymbol() + r.grossEarnings.toLocaleString() }}</td>
                <td style="color: var(--danger); font-weight: 600;">
                  {{ '-' + currencySymbol() + r.deductions.toLocaleString() }}
                  @if (r.reductionPercent && r.reductionPercent > 0) {
                    <span style="font-size: 11px; font-weight: 700; color: #ef4444; margin-left: 3px;">({{ r.reductionPercent }}%)</span>
                  }
                </td>
                <td style="font-weight: 800; color: var(--p);">{{ currencySymbol() + r.netPay.toLocaleString() }}</td>
                <td>
                  <span class="badge" [class]="statusClass(r.status)">{{ r.status }}</span>
                </td>
                <td>
                  <button class="btn btn-ghost btn-sm" (click)="openPayslip(r)" data-tooltip="View Payslip">
                    <span [appIcon]="'receipt'"></span>
                  </button>
                </td>
              </tr>
            } @empty {
              <tr>
                <td colspan="12" style="text-align: center; padding: 24px; color: var(--muted);">
                  No payroll records found for this period.
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <app-table-pagination [total]="filteredRows().length" [page]="payrollPage()" (pageChange)="payrollPage.set($event)" />

      <!-- Table Footer Actions: View Payslips for Month button behind the table -->
      <div style="display: flex; justify-content: flex-end; align-items: center; padding: 14px 20px; border-top: 1px solid var(--border); background: var(--surface-2);">
        <button class="btn btn-primary" (click)="goToPayslipsForMonth()" style="display: inline-flex; align-items: center; gap: 8px; font-weight: 600; font-size: 13px;">
          <span>View Payslips for {{ activeMonthLabel() }}</span>
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
            <path d="M5 12h14"></path>
            <path d="m12 5 7 7-7 7"></path>
          </svg>
        </button>
      </div>
    </div>
    }

    <!-- Payroll History Card -->
    @if (activeTab() === 'history') {
      <div class="card">
        <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px;">
          <div>
            <div class="card-title">All Finalized Months History</div>
            <div style="font-size: 12px; color: var(--muted); margin-top: 2px;">
              All previous and current finalized payroll cycles. Click "View Month" to inspect payslips or "Remove" to unlock &amp; recalculate.
            </div>
          </div>
          <div style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
            <app-select
              width="130px"
              [options]="historyYearOptions()"
              [value]="historyYearFilter()"
              (valueChange)="historyYearFilter.set($event); historyPage.set(1)"
            />
            <button type="button" class="btn btn-outline btn-sm" (click)="exportHistoryCsv()">
              <span [appIcon]="'download'"></span> Export History CSV
            </button>
          </div>
        </div>

        <div class="table-responsive payroll-scroll-container" style="overflow-x: auto;">
          <table class="table" style="width: 100%;">
            <thead style="position: sticky; top: 0; z-index: 5; background: var(--surface);">
              <tr>
                <th style="background: inherit;">Pay Period</th>
                <th style="background: inherit;">Disbursement Date</th>
                <th style="background: inherit;">Employees</th>
                <th style="background: inherit;">Gross Payroll</th>
                <th style="background: inherit;">Total Deductions</th>
                <th style="background: inherit;">Net Payable</th>
                <th style="background: inherit;">Status</th>
                <th style="text-align: right; background: inherit;">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (r of paginatedRuns(); track r.id) {
                <tr>
                  <td style="font-weight: 700; color: var(--p);">
                    {{ formatRunMonth(r) }}
                  </td>
                  <td>{{ r.payDate }}</td>
                  <td>
                    <span class="badge" style="background: var(--bg); border: 1px solid var(--border);">
                      {{ r.employeeCount }} Staff
                    </span>
                  </td>
                  <td style="font-weight: 600;">{{ currencySymbol() + r.totalGross.toLocaleString() }}</td>
                  <td style="color: var(--danger); font-weight: 600;">-{{ currencySymbol() + r.totalDeductions.toLocaleString() }}</td>
                  <td style="color: var(--success); font-weight: 700;">{{ currencySymbol() + r.totalNet.toLocaleString() }}</td>
                  <td>
                    <span class="badge badge-success">{{ r.status || 'Finalized' }}</span>
                  </td>
                  <td style="text-align: right;">
                    <div style="display: inline-flex; gap: 8px; align-items: center;">
                      <button class="btn btn-outline btn-sm" (click)="viewRunMonth(r)">
                        View Month
                      </button>
                      @if (r.status === 'Processed') {
                        <button class="btn btn-outline btn-sm" (click)="promptReopenRun(r, $event)" title="Reopen Finalized Payroll">
                          Reopen
                        </button>
                      }
                      <button class="btn btn-outline-danger btn-sm" (click)="promptDeleteRun(r, $event)" title="Delete Payroll Run">
                        <span [appIcon]="'trash-2'"></span> Remove
                      </button>
                    </div>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="8" style="text-align: center; padding: 32px; color: var(--muted);">
                    No finalized payroll cycles recorded for the selected period. Run &amp; finalize payroll from the Monthly Payroll tab.
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <app-table-pagination [total]="filteredHistoryRuns().length" [page]="historyPage()" (pageChange)="historyPage.set($event)" />
      </div>
    }

    <!-- Payroll Groups Tab -->
    @if (activeTab() === 'groups') {
      <div class="card">
        <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px;">
          <div>
            <div class="card-title">Payroll Groups</div>
            <div style="font-size: 12px; color: var(--muted); margin-top: 2px;">
              Assign percentage salary deduction rules by employee group (e.g. 0% for Senior Faculty, 10%–20% for Trainees / New Joiners).
            </div>
          </div>
          @if (perms.canCreate('Payroll')) {
            <button type="button" class="btn btn-primary btn-sm" (click)="openPayrollGroupModal()">
              + Add Payroll Group
            </button>
          }
        </div>
        <div class="table-responsive">
          <table class="table" style="width: 100%;">
            <thead>
              <tr>
                <th>Group Name</th>
                <th>Code</th>
                <th>Salary Deduction (%)</th>
                <th>Assigned Employees</th>
                <th>Status</th>
                <th style="text-align: right;">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (g of payrollGroups(); track g.id) {
                <tr>
                  <td>
                    <div style="font-weight: 700;">{{ g.name }}</div>
                    @if (g.description) {
                      <div style="font-size: 11.5px; color: var(--muted);">{{ g.description }}</div>
                    }
                  </td>
                  <td><span class="badge badge-info">{{ g.code }}</span></td>
                  <td>
                    <span
                      class="badge"
                      [style.background]="g.deductionPercent === 0 ? 'var(--success-soft)' : 'var(--warning-soft)'"
                      [style.color]="g.deductionPercent === 0 ? 'var(--success-text)' : 'var(--warning-text)'"
                      [style.border]="g.deductionPercent === 0 ? '1px solid rgba(16, 185, 129, 0.35)' : '1px solid rgba(245, 158, 11, 0.35)'"
                      style="font-weight: 700; padding: 4px 10px; border-radius: 999px;"
                    >
                    {{ g.deductionType === 'Amount' ? ('Fixed ' + (g.deductionAmount || 0) + ' Deduction') : (g.deductionPercent + '% of ' + (g.percentageBase || 'Gross')) }}
                    </span>
                  </td>
                  <td><span class="badge" style="background: var(--bg); border: 1px solid var(--border);">{{ g.employeeCount || 0 }} Staff</span></td>
                  <td>
                    <span class="badge" [class]="g.isActive ? 'badge-success' : 'badge-warning'">
                      {{ g.isActive ? 'Active' : 'Inactive' }}
                    </span>
                  </td>
                  <td style="text-align: right;">
                    <div style="display: inline-flex; gap: 6px;">
                      @if (perms.canEdit('Payroll')) {
                        <button type="button" class="btn btn-outline btn-sm" (click)="editPayrollGroup(g)">Edit &amp; Assign</button>
                      }
                      @if (perms.canDelete('Payroll')) {
                        <button type="button" class="btn btn-outline-danger btn-sm" (click)="deletePayrollGroup(g)">Delete</button>
                      }
                    </div>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="6" style="text-align: center; padding: 32px; color: var(--muted);">
                    No payroll groups configured yet. Click "+ Add Payroll Group" to define deduction percentage groups (e.g. 0% Senior Staff, 10% Trainees).
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </div>
    }

    <!-- Modal: Add / Edit Payroll Group -->
    @if (showGroupModal()) {
      <div class="modal-overlay open" (click)="showGroupModal.set(false)">
        <div class="modal" style="max-width: 540px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.05rem; font-weight: 700;">{{ editingGroupId() ? 'Edit Payroll Group' : 'Add Payroll Group' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="showGroupModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="max-height: 75vh; overflow-y: auto;">
            <div class="grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Group Name *</label>
                <input class="form-control" maxlength="100" [(ngModel)]="groupForm.name" placeholder="e.g. Senior Faculty, Trainees" />
              </div>
              <div class="form-group">
                <label class="form-label">Group Code *</label>
                <input class="form-control" maxlength="30" [(ngModel)]="groupForm.code" placeholder="e.g. SRFAC, TRN" />
              </div>
            </div>

            <div class="grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Deduction Type</label>
                <select class="form-control" [(ngModel)]="groupForm.deductionType">
                  <option value="Percentage">Percentage (%)</option>
                  <option value="Amount">Fixed Amount</option>
                </select>
              </div>
              <div class="form-group">
                <label class="form-label">Effective From (optional)</label>
                <input class="form-control" type="date" [(ngModel)]="groupForm.effectiveFrom" />
              </div>
            </div>

            @if (groupForm.deductionType === 'Amount') {
              <div class="form-group" style="margin-bottom: 12px;">
                <label class="form-label">Fixed Deduction Amount</label>
                <input class="form-control" type="number" min="0" step="1" [(ngModel)]="groupForm.deductionAmount" placeholder="0" style="max-width: 180px;" />
              </div>
            } @else {
              <div class="form-group" style="margin-bottom: 12px;">
                <label class="form-label">Salary Deduction Percentage &amp; Base</label>
                <div style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
                  <input
                    class="form-control"
                    type="number"
                    min="0"
                    max="100"
                    step="0.5"
                    [ngModel]="groupForm.deductionPercent"
                    (keydown)="blockInvalidPercentKey($event)"
                    (input)="onGroupReductionInput($event)"
                    (blur)="onGroupReductionBlur($event)"
                    placeholder="0"
                    style="max-width: 120px;"
                  />
                  <span style="font-weight: 700; color: var(--muted);">% of</span>
                  <select class="form-control" [(ngModel)]="groupForm.percentageBase" style="max-width: 150px;">
                    <option value="Gross">Gross Salary</option>
                    <option value="Basic">Basic Salary</option>
                  </select>
                </div>
              </div>
            }

            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Description</label>
              <textarea class="form-control" maxlength="300" rows="2" [(ngModel)]="groupForm.description" placeholder="Optional notes about which employees belong here..."></textarea>
            </div>

            <div class="form-group" style="margin-bottom: 12px;">
              <div style="display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px;">
                <label class="form-label" style="margin: 0;">Assign Employees ({{ groupSelectedEmpIds().length }} selected)</label>
                <input
                  type="text"
                  class="form-control"
                  placeholder="Filter staff..."
                  [value]="groupEmpSearch()"
                  (input)="groupEmpSearch.set($any($event.target).value)"
                  style="width: 180px; font-size: 12px; padding: 4px 8px;"
                />
              </div>
              <div style="border: 1px solid var(--border); border-radius: 8px; max-height: 180px; overflow-y: auto; background: var(--bg);">
                @for (emp of filteredGroupEmployees(); track emp.id) {
                  <label style="display: flex; align-items: center; justify-content: space-between; padding: 7px 10px; border-bottom: 1px solid var(--border); cursor: pointer; font-size: 12.5px; gap: 8px;">
                    <span style="display: inline-flex; align-items: center; gap: 8px;">
                      <input
                        type="checkbox"
                        [checked]="groupSelectedEmpIds().includes(emp.id)"
                        (change)="toggleGroupEmployee(emp.id, $any($event.target).checked)"
                      />
                      <strong>{{ emp.fullName }}</strong>
                      <span style="color: var(--muted);">({{ emp.employeeCode }})</span>
                    </span>
                    <span style="font-size: 11px; color: var(--muted);">
                      {{ emp.jobTitle }}
                      @if (emp.payrollGroupName && emp.payrollGroupId !== editingGroupId()) {
                        · Currently: {{ emp.payrollGroupName }}
                      }
                    </span>
                  </label>
                } @empty {
                  <div style="padding: 16px; text-align: center; color: var(--muted); font-size: 12px;">No matching employees found.</div>
                }
              </div>
            </div>

            <label style="display: flex; align-items: center; gap: 8px; font-size: 13px; cursor: pointer;">
              <input type="checkbox" [(ngModel)]="groupForm.isActive" />
              Active (apply this deduction rule automatically during payroll runs)
            </label>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="showGroupModal.set(false)">Cancel</button>
            <button type="button" class="btn btn-primary" (click)="savePayrollGroup()">Save Group</button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Delete Payroll Run Confirmation -->
    @if (runToDelete()) {
      <div class="modal-overlay open" (click)="runToDelete.set(null)">
        <div class="modal" style="max-width: 440px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700; color: #dc2626;">Delete Payroll Run</div>
            <button class="btn btn-ghost btn-sm" (click)="runToDelete.set(null)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="padding: 16px 20px;">
            <p style="font-size: 13px; color: var(--text); margin-bottom: 12px;">
              Are you sure you want to remove the payroll run for <strong>{{ formatRunMonth(runToDelete()!) }}</strong>?
            </p>
            <div style="background: var(--danger-soft); border: 1px solid rgba(239, 68, 68, 0.35); border-radius: 6px; padding: 12px; font-size: 12px; color: var(--danger-text);">
              ⚠️ This will delete all generated payslips for this month, reset employee statuses back to Pending, and allow HR to recalculate or re-run payroll.
            </div>
          </div>
          <div class="modal-footer" style="display: flex; justify-content: flex-end; gap: 8px;">
            <button class="btn btn-outline" (click)="runToDelete.set(null)" [disabled]="deletingRun()">Cancel</button>
            <button class="btn btn-danger" (click)="confirmDeleteRun()" [disabled]="deletingRun()">
              @if (deletingRun()) {
                Deleting...
              } @else {
                Yes, Delete Run
              }
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Run Payroll with Editable Employee Preview & Restrictions -->
    @if (showRunModal()) {
      <div class="modal-overlay open" (click)="showRunModal.set(false)">
        <div class="modal" style="max-width: 1080px; width: 96vw;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div>
              <div style="font-size: 1.15rem; font-weight: 800;">Run Payroll &amp; Review Final Salaries</div>
              <div style="font-size: 12px; color: var(--muted); margin-top: 2px;">Review and adjust Base Salary, Group Reduction (%), Bonus, and Deductions before finalizing.</div>
            </div>
            <button class="btn btn-ghost btn-sm" (click)="showRunModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="max-height: 76vh; overflow-y: auto;">
            <div style="display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 12px; margin-bottom: 14px;">
              <div class="form-group" style="margin-bottom: 0;">
                <label class="form-label">Pay Period Month *</label>
                <input class="form-control" type="month" [(ngModel)]="runForm.month" (ngModelChange)="loadRunPreview()" />
              </div>
              <div class="form-group" style="margin-bottom: 0;">
                <label class="form-label">Payment Transfer Method</label>
                <app-select
                  width="100%"
                  [options]="paymentMethodOptions"
                  [(ngModel)]="runForm.method"
                />
              </div>
            </div>

            <!-- Eligibility & Pre-Flight Status Banner -->
            @if (isLoadingPreview()) {
              <div style="padding: 12px; background: var(--bg); border: 1px solid var(--border); border-radius: 8px; margin-bottom: 14px; font-size: 13px; color: var(--muted);">
                Loading payroll breakdown and checking eligibility for {{ runForm.month }}...
              </div>
            } @else if (previewData(); as pv) {
              @if (!pv.canRun && pv.blockReason) {
                <div style="background: rgba(239,68,68,0.08); border: 1.5px solid rgba(239,68,68,0.35); border-radius: 8px; padding: 12px 14px; margin-bottom: 14px; display: flex; align-items: flex-start; gap: 10px;">
                  <span [appIcon]="'alert_triangle'" style="color: var(--danger); font-size: 1.2rem; flex-shrink: 0;"></span>
                  <div>
                    <div style="font-weight: 800; color: var(--danger); font-size: 13px;">Cannot Finalize {{ runForm.month }}</div>
                    <div style="font-size: 12.5px; color: var(--text); margin-top: 2px;">{{ pv.blockReason }}</div>
                  </div>
                </div>
              } @else if (preflightResult() && ((preflightResult()!.missingBankDetailsCount || 0) > 0 || preflightResult()!.pendingLeavesCount > 0)) {
                <div style="background: rgba(245,158,11,0.09); border: 1.5px solid rgba(245,158,11,0.35); border-radius: 8px; padding: 12px 14px; margin-bottom: 14px; font-size: 12.5px;">
                  <strong style="color: #b45309;">Pre-Flight Action Required:</strong>
                  <span style="margin-left: 6px; color: var(--text);">{{ preflightResult()!.message }}</span>
                </div>
              } @else {
                <div style="background: rgba(16,185,129,0.08); border: 1.5px solid rgba(16,185,129,0.3); border-radius: 8px; padding: 10px 14px; margin-bottom: 14px; display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 8px; font-size: 12.5px;">
                  <span style="font-weight: 700; color: #065f46;">Ready to finalize {{ previewRows().length }} employee(s) · {{ pv.workingDaysInMonth }} working days</span>
                  <span style="color: #047857;">Grouped staff use their Payroll Group % automatically; edit any amount below before confirming.</span>
                </div>
              }
            }

            <!-- Editable Employee Preview Table (Name & Designation read-only; salary fields editable) -->
            <div style="border: 1px solid var(--border); border-radius: 10px; overflow: hidden;">
              <div style="max-height: 360px; overflow: auto;">
                <table style="width: 100%; min-width: 860px; border-collapse: collapse; font-size: 12.5px;">
                  <thead style="position: sticky; top: 0; z-index: 3; background: var(--bg);">
                    <tr style="border-bottom: 1px solid var(--border); text-align: left;">
                      <th style="padding: 10px 12px;">Employee</th>
                      <th style="padding: 10px 12px;">Job Title</th>
                      <th style="padding: 10px 12px; width: 120px;">Base Salary</th>
                      <th style="padding: 10px 12px; width: 100px;">Reduction (%)</th>
                      <th style="padding: 10px 12px; width: 110px;">LOP / Unpaid</th>
                      <th style="padding: 10px 12px; width: 115px;">Bonus</th>
                      <th style="padding: 10px 12px; width: 115px;">Other Ded.</th>
                      <th style="padding: 10px 12px; width: 130px; text-align: right;">Final Salary</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (row of previewRows(); track row.employeeId) {
                      <tr style="border-bottom: 1px solid var(--border);">
                        <td style="padding: 8px 12px;">
                          <div style="font-weight: 700; color: var(--text);">{{ row.employeeName }}</div>
                          <div style="font-size: 11px; color: var(--muted);">
                            {{ row.employeeCode }} · {{ row.department }}
                            @if (row.payrollGroupName) {
                              <span style="background: var(--p-soft); color: var(--p); padding: 1px 6px; border-radius: 999px; font-weight: 700; margin-left: 4px;">{{ row.payrollGroupName }}</span>
                            }
                          </div>
                        </td>
                        <td style="padding: 8px 12px; color: var(--muted); font-weight: 600;">{{ row.jobTitle }}</td>
                        <td style="padding: 8px 10px;">
                          <input
                            type="number"
                            min="0"
                            class="form-control"
                            style="padding: 4px 8px; font-size: 12.5px;"
                            [ngModel]="row.basicSalary"
                            (ngModelChange)="updatePreviewRow(row.employeeId, 'basicSalary', $event)"
                          />
                        </td>
                        <td style="padding: 8px 10px;">
                          <input
                            type="number"
                            min="0"
                            max="100"
                            step="0.5"
                            class="form-control"
                            style="padding: 4px 8px; font-size: 12.5px;"
                            [ngModel]="row.reductionPercent"
                            (keydown)="blockInvalidPercentKey($event)"
                            (input)="onPreviewReductionInput(row.employeeId, $event)"
                            (blur)="onPreviewReductionBlur(row.employeeId, $event)"
                          />
                        </td>
                        <td style="padding: 8px 12px; color: #dc2626; font-weight: 600;">
                          -{{ currencySymbol() }}{{ row.unpaidDeduction.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}
                          @if (row.unpaidLeaveDays > 0) {
                            <div style="font-size: 10.5px; color: var(--muted);">{{ row.unpaidLeaveDays }} day(s)</div>
                          }
                        </td>
                        <td style="padding: 8px 10px;">
                          <input
                            type="number"
                            min="0"
                            class="form-control"
                            style="padding: 4px 8px; font-size: 12.5px;"
                            [ngModel]="row.bonus"
                            (ngModelChange)="updatePreviewRow(row.employeeId, 'bonus', $event)"
                          />
                        </td>
                        <td style="padding: 8px 10px;">
                          <input
                            type="number"
                            min="0"
                            class="form-control"
                            style="padding: 4px 8px; font-size: 12.5px;"
                            [ngModel]="row.extraDeductions"
                            (ngModelChange)="updatePreviewRow(row.employeeId, 'extraDeductions', $event)"
                          />
                        </td>
                        <td style="padding: 8px 12px; text-align: right; font-weight: 800; color: #059669; font-size: 13px;">
                          {{ currencySymbol() }}{{ row.netSalary.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}
                        </td>
                      </tr>
                    } @empty {
                      <tr>
                        <td colspan="8" style="text-align: center; padding: 24px; color: var(--muted);">
                          No active employees available for preview.
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
              @if (previewRows().length > 0) {
                <div style="background: var(--surface-2); border-top: 1px solid var(--border); padding: 10px 14px; display: flex; justify-content: flex-end; gap: 22px; flex-wrap: wrap; font-size: 12.5px;">
                  <span>Total Gross: <strong>{{ currencySymbol() }}{{ previewTotals().gross.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}</strong></span>
                  <span style="color: var(--p);">Total Bonus: <strong>{{ currencySymbol() }}{{ previewTotals().bonus.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}</strong></span>
                  <span style="color: var(--danger);">Total Deductions: <strong>-{{ currencySymbol() }}{{ previewTotals().deductions.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}</strong></span>
                  <span style="color: var(--success-text); font-size: 13.5px;">Final Net Payout: <strong>{{ currencySymbol() }}{{ previewTotals().net.toLocaleString(undefined, { maximumFractionDigits: 2 }) }}</strong></span>
                </div>
              }
            </div>
          </div>
          <div class="modal-footer" style="display: flex; justify-content: space-between; align-items: center;">
            <button class="btn btn-outline" [disabled]="runningPayroll()" (click)="showRunModal.set(false)">Cancel</button>
            <button
              class="btn btn-primary"
              [disabled]="isLoadingPreview() || runningPayroll() || !previewData()?.canRun || (preflightResult()?.pendingLeavesCount || 0) > 0 || (preflightResult()?.missingBankDetailsCount || 0) > 0 || previewRows().length === 0"
              (click)="executeRunPayroll()"
            >
              {{ runningPayroll() ? 'Finalizing Payroll...' : 'Confirm & Finalize Payroll' }}
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Kautilyam-Style Payslip Preview -->
    @if (selectedRow()) {
      <div class="modal-overlay open" (click)="selectedRow.set(null)">
        <div class="modal" style="max-width: 680px;" (click)="$event.stopPropagation()">
          <div class="modal-header" style="border-bottom: none; padding-bottom: 6px;">
            <div style="font-size: 1.15rem; font-weight: 800;">Payslip Summary</div>
            <button class="btn btn-ghost btn-sm" (click)="selectedRow.set(null)"><span [appIcon]="'x'"></span></button>
          </div>
          
          <div class="modal-body" style="padding-top: 0;">
            <!-- Document Container (Matching Kautilyam Layout) -->
            <div style="border: 1.5px solid var(--border-strong); border-radius: 12px; overflow: hidden; background: var(--surface); color: var(--text); box-shadow: var(--shadow-md);">
              
              <!-- Payslip Top Header -->
              <div style="text-align: center; padding: 16px 20px; border-bottom: 1.5px solid var(--border); background: var(--surface-2);">
                <div style="font-size: 1.45rem; font-weight: 900; letter-spacing: 0.04em; color: var(--text);">{{ company()?.companyName || 'HRNexus Corp' }}</div>
                <div style="font-size: 11px; color: var(--muted); margin-top: 4px; line-height: 1.4;">
                  {{ companyAddress() }}
                </div>
                <div style="font-size: 12px; font-weight: 700; color: var(--p); margin-top: 6px;">
                  Payslip for the period of {{ activeMonthLabel() }}
                </div>
              </div>

              <!-- Two-Column Employee & Bank Details -->
              <div style="display: grid; grid-template-columns: 1fr 1fr; border-bottom: 1.5px solid var(--border); font-size: 12px;">
                <!-- Left: Employee Details -->
                <div style="padding: 12px 16px; border-right: 1.5px solid var(--border);">
                  <div style="display: grid; grid-template-columns: 120px 1fr; row-gap: 5px;">
                    <span style="color: var(--muted);">Employee Name</span>
                    <span style="font-weight: 700; color: var(--text);">: {{ selectedRow()?.name }}</span>

                    <span style="color: var(--muted);">Employee Code</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.empId }}</span>

                    <span style="color: var(--muted);">Designation</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.designation }}</span>

                    <span style="color: var(--muted);">Department</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.department }}</span>

                    <span style="color: var(--muted);">Date of Joining</span>
                    <span style="font-weight: 600; color: var(--text);">: —</span>

                    <span style="color: var(--muted);">Work Location</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ company()?.city || '—' }}</span>
                  </div>
                </div>

                <!-- Right: Bank Details -->
                <div style="padding: 12px 16px;">
                  <div style="display: grid; grid-template-columns: 110px 1fr; row-gap: 5px;">
                    <span style="color: var(--muted);">Bank Name</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.bankName || '—' }}</span>

                    <span style="color: var(--muted);">Bank A/c No.</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.accountNumber || '—' }}</span>

                    <span style="color: var(--muted);">IFSC Code</span>
                    <span style="font-weight: 600; color: var(--text);">: {{ selectedRow()?.ifscCode || '—' }}</span>

                    <span style="color: var(--muted);">Branch Name</span>
                    <span style="font-weight: 600; color: var(--text);">: —</span>

                    <span style="color: var(--muted);">PF No / UAN</span>
                    <span style="font-weight: 600; color: var(--text);">: —</span>

                    <span style="color: var(--muted);">ESIC No</span>
                    <span style="font-weight: 600; color: var(--text);">: —</span>
                  </div>
                </div>
              </div>

              <!-- Working Days & Attendance Summary Box -->
              <div style="padding: 10px 16px; background: var(--surface-2); border-bottom: 1.5px solid var(--border); display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; font-size: 11.5px;">
                <div style="display: flex; align-items: center; gap: 8px;">
                  <span style="font-weight: 800; font-size: 12px; color: var(--text);">Total Payable Days:</span>
                  <span style="background: var(--p-soft); color: var(--p); padding: 2px 8px; border-radius: 4px; font-weight: 800; font-size: 13px;">
                    {{ selectedRow()?.fullDay ?? 30 }}
                  </span>
                </div>
                <div style="display: flex; gap: 16px; color: var(--text-2);">
                  <span>Worked Day: <b>{{ selectedRow()?.fullDay ?? 21 }}</b></span>
                  <span>Weekly Off: <b>{{ selectedRow()?.offDay ?? 8 }}</b></span>
                  <span>Holiday: <b>0</b></span>
                  <span>Unpaid (LOP): <b style="color: var(--danger);">{{ selectedRow()?.unpaidLeave ?? 0 }}</b></span>
                  <span>Paid Leaves: <b>{{ selectedRow()?.paidLeave ?? 0 }}</b></span>
                </div>
              </div>

              <!-- Side-by-Side Earnings & Deductions Tables -->
              <div style="display: grid; grid-template-columns: 1fr 1fr; border-bottom: 1.5px solid var(--border);">
                <!-- Earnings Column -->
                <div style="border-right: 1.5px solid var(--border);">
                  <div style="background: var(--surface-3); padding: 7px 14px; font-weight: 800; font-size: 12px; color: var(--text); display: flex; justify-content: space-between;">
                    <span>Earnings</span>
                    <span>Amount ({{ currencySymbol() }})</span>
                  </div>
                  <div style="padding: 10px 14px; font-size: 12px; min-height: 85px;">
                    <div style="display: flex; justify-content: space-between; padding: 4px 0;">
                      <span>Basic Salary</span>
                      <span style="font-weight: 600;">{{ currencySymbol() }}{{ selectedRow()?.basicSalary?.toLocaleString() ?? '0' }}.00</span>
                    </div>
                    @if ((selectedRow()?.allowances || 0) > 0) {
                      <div style="display: flex; justify-content: space-between; padding: 4px 0;">
                        <span>Bonus / Incentives</span>
                        <span style="font-weight: 600; color: var(--success-text);">+{{ currencySymbol() }}{{ selectedRow()?.allowances?.toLocaleString() }}</span>
                      </div>
                    }
                  </div>
                  <div style="background: var(--surface-2); padding: 8px 14px; border-top: 1px solid var(--border); font-weight: 800; font-size: 12px; display: flex; justify-content: space-between;">
                    <span>Total Gross Earnings</span>
                    <span style="color: var(--success-text);">{{ currencySymbol() }}{{ selectedRow()?.grossEarnings?.toLocaleString() ?? '0' }}.00</span>
                  </div>
                </div>

                <!-- Deductions Column -->
                <div>
                  <div style="background: var(--surface-3); padding: 7px 14px; font-weight: 800; font-size: 12px; color: var(--text); display: flex; justify-content: space-between;">
                    <span>Deductions</span>
                    <span>Amount ({{ currencySymbol() }})</span>
                  </div>
                  <div style="padding: 10px 14px; font-size: 12px; min-height: 85px;">
                    @if (selectedRow()?.unpaidLeave && selectedRow()!.unpaidLeave > 0) {
                      <div style="display: flex; justify-content: space-between; padding: 4px 0;">
                        <span>Unpaid Leave (LOP) ({{ selectedRow()?.unpaidLeave }} days)</span>
                        <span style="font-weight: 600; color: var(--danger);">
                          -{{ currencySymbol() }}{{ ((selectedRow()!.unpaidLeave * selectedRow()!.basicSalary) / (selectedRow()!.fullDay || 22)).toFixed(2) }}
                        </span>
                      </div>
                    }
                    @if (selectedRow()?.reductionPercent && selectedRow()!.reductionPercent! > 0) {
                      <div style="display: flex; justify-content: space-between; padding: 4px 0;">
                        <span>Salary Reduction ({{ selectedRow()?.reductionPercent }}%)</span>
                        <span style="font-weight: 600; color: var(--danger);">
                          -{{ currencySymbol() }}{{ (selectedRow()!.deductions - ((selectedRow()?.unpaidLeave || 0) * selectedRow()!.basicSalary) / (selectedRow()!.fullDay || 22)).toFixed(2) }}
                        </span>
                      </div>
                    }
                    @if (!selectedRow()?.unpaidLeave && (!selectedRow()?.reductionPercent || selectedRow()?.reductionPercent === 0)) {
                      <div style="display: flex; justify-content: space-between; padding: 4px 0; color: var(--muted);">
                        <span>No deductions applied</span>
                        <span>{{ currencySymbol() }}0.00</span>
                      </div>
                    }
                  </div>
                  <div style="background: var(--surface-2); padding: 8px 14px; border-top: 1px solid var(--border); font-weight: 800; font-size: 12px; display: flex; justify-content: space-between;">
                    <span>Total Deductions</span>
                    <span style="color: var(--danger);">
                      -{{ currencySymbol() }}{{ selectedRow()?.deductions?.toLocaleString() ?? '0' }}.00
                      @if (selectedRow()?.reductionPercent && selectedRow()!.reductionPercent! > 0) {
                        <span style="font-size: 11px; margin-left: 3px;">({{ selectedRow()?.reductionPercent }}% cut)</span>
                      }
                    </span>
                  </div>
                </div>
              </div>

              <!-- Total Net Payable Emerald Banner -->
              <div style="background: var(--success-soft); border: 1.5px solid var(--success); margin: 14px; border-radius: 8px; padding: 12px 16px;">
                <div style="display: flex; justify-content: space-between; align-items: baseline; flex-wrap: wrap; gap: 8px;">
                  <div style="font-size: 14px; font-weight: 800; color: var(--success-text);">
                    Total Net Payable: <span style="font-size: 17px; font-weight: 900; color: var(--success-text);">{{ currencySymbol() }}{{ selectedRow()?.netPay?.toLocaleString() ?? '0' }}.00</span>
                  </div>
                  <div style="font-size: 11px; color: var(--success-text); font-weight: 600;">
                    Total Net Payable = Gross Earnings - Total Deductions
                  </div>
                </div>
                <div style="font-size: 11.5px; color: var(--success-text); margin-top: 6px; font-weight: 600;">
                  Amount in Words: <i>{{ getNetPayInWords(selectedRow()?.netPay ?? 0) }}</i>
                </div>
              </div>

              <!-- Disclaimer Footer -->
              <div style="text-align: center; padding: 10px; font-size: 10.5px; color: var(--muted); border-top: 1px solid var(--border);">
                This PDF is system-generated, no signature required.
              </div>
            </div>
          </div>

          <div class="modal-footer" style="display: flex; justify-content: space-between; align-items: center; gap: 8px;">
            <button class="btn btn-outline" (click)="selectedRow.set(null)">Close</button>
            <div style="display: flex; gap: 8px;">
              <button class="btn btn-outline" (click)="openFullPayslip(selectedRow()!)">View Full Payslip</button>
              <button class="btn btn-primary" (click)="downloadModalPayslip()">Download PDF</button>
            </div>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      input[type="search"]::-webkit-search-decoration,
      input[type="search"]::-webkit-search-cancel-button,
      input[type="search"]::-webkit-search-results-button,
      input[type="search"]::-webkit-search-results-decoration {
        -webkit-appearance: none;
        appearance: none;
        display: none !important;
      }
      input[type="search"]::-ms-clear,
      input[type="search"]::-ms-reveal {
        display: none !important;
        width: 0 !important;
        height: 0 !important;
      }
      .payroll-scroll-container {
        scrollbar-width: thin;
        scrollbar-color: rgba(148, 163, 184, 0.6) var(--surface-2);
      }
      .payroll-scroll-container::-webkit-scrollbar {
        width: 6px;
        height: 6px;
      }
      .payroll-scroll-container::-webkit-scrollbar-track {
        background: var(--surface-2);
        border-radius: 4px;
      }
      .payroll-scroll-container::-webkit-scrollbar-thumb {
        background: #cbd5e1;
        border-radius: 4px;
      }
      .payroll-scroll-container::-webkit-scrollbar-thumb:hover {
        background: #94a3b8;
      }
      .payroll-kpis-grid {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 16px;
        margin-bottom: 20px;
      }
      .payroll-kpi-val {
        font-size: 1.35rem;
      }
      @media (max-width: 768px) {
        .payroll-kpis-grid {
          gap: 8px;
          margin-bottom: 14px;
        }
        .payroll-kpi-card {
          padding: 10px 8px !important;
          border-radius: 8px !important;
        }
        .payroll-kpi-card .kpi-icon {
          width: 30px !important;
          height: 30px !important;
          margin-bottom: 4px !important;
        }
        .payroll-kpi-val {
          font-size: 1.05rem !important;
          font-weight: 800 !important;
          line-height: 1.2 !important;
          white-space: nowrap !important;
          overflow: hidden !important;
          text-overflow: ellipsis !important;
        }
        .payroll-kpi-lbl {
          font-size: 11px !important;
          line-height: 1.2 !important;
          margin-top: 2px !important;
          white-space: nowrap !important;
          overflow: hidden !important;
          text-overflow: ellipsis !important;
        }
      }
      @media (max-width: 440px) {
        .payroll-kpis-grid {
          gap: 6px;
        }
        .payroll-kpi-card {
          padding: 8px 6px !important;
        }
        .payroll-kpi-card .kpi-icon {
          width: 26px !important;
          height: 26px !important;
        }
        .payroll-kpi-val {
          font-size: 0.92rem !important;
          letter-spacing: -0.02em !important;
        }
        .payroll-kpi-lbl {
          font-size: 10px !important;
        }
      }
    `,
  ],
})
export class PayrollComponent implements OnInit, AfterViewInit {
  protected readonly ui = inject(UiService);
  protected readonly toast = inject(ToastService);
  protected readonly perms = inject(PermissionService);
  protected readonly currencyService = inject(CurrencyService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  private readonly notifState = inject(NotificationStateService);
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);

  protected readonly tab = signal<'monthly'>('monthly');
  protected readonly activeTab = signal<'groups' | 'monthly' | 'history'>('groups');
  protected readonly payrollRuns = signal<PayrollRun[]>([]);
  protected readonly payrollGroups = signal<PayrollGroup[]>([]);
  protected readonly showGroupModal = signal(false);
  protected readonly editingGroupId = signal<string | null>(null);
  protected readonly groupEmployees = signal<EmployeeListItem[]>([]);
  protected readonly groupSelectedEmpIds = signal<string[]>([]);
  protected readonly groupEmpSearch = signal('');
  protected readonly filteredGroupEmployees = computed(() => {
    const q = this.groupEmpSearch().trim().toLowerCase();
    const list = this.groupEmployees();
    if (!q) return list;
    return list.filter((e) =>
      `${e.fullName} ${e.employeeCode} ${e.jobTitle}`.toLowerCase().includes(q)
    );
  });
  protected groupForm: SavePayrollGroupRequest = {
    name: '',
    code: '',
    description: '',
    deductionPercent: 0,
    defaultBasicSalary: 0,
    payFrequency: 'Monthly',
    isActive: true,
  };
  protected readonly historyYearFilter = signal('all');
  protected readonly runToDelete = signal<PayrollRun | null>(null);
  protected readonly deletingRun = signal(false);
  protected readonly showRunModal = signal(false);
  protected readonly runningPayroll = signal(false);
  protected readonly isLoadingPreview = signal(false);
  protected readonly previewData = signal<PayrollRunPreview | null>(null);
  protected readonly previewRows = signal<PayrollRunPreviewRow[]>([]);
  protected readonly previewTotals = computed(() => {
    const rows = this.previewRows();
    return {
      gross: rows.reduce((s, r) => s + r.basicSalary + r.bonus, 0),
      bonus: rows.reduce((s, r) => s + r.bonus, 0),
      deductions: rows.reduce((s, r) => s + r.totalDeductions, 0),
      net: rows.reduce((s, r) => s + r.netSalary, 0),
    };
  });
  protected readonly selectedRow = signal<ComprehensivePayrollRow | null>(null);

  protected readonly isCheckingPreflight = signal(false);
  protected readonly preflightResult = signal<{
    canRun: boolean;
    pendingLeavesCount: number;
    message: string;
    pendingEmployeeNames: string[];
    missingBankDetailsCount?: number;
    missingBankEmployeeNames?: string[];
  } | null>(null);

  protected readonly isSearchReadonly = signal(true);
  private userInteracted = false;

  @ViewChild('searchInput') set searchInputSetter(ref: ElementRef<HTMLInputElement> | undefined) {
    this.searchInputRef = ref;
    if (ref?.nativeElement && !this.userInteracted) {
      ref.nativeElement.value = '';
    }
  }
  private searchInputRef?: ElementRef<HTMLInputElement>;

  protected readonly searchKeyword = signal('');
  protected readonly selectedDept = signal('');
  protected readonly selectedMonth = signal(new Date().toISOString().slice(0, 7));

  protected runForm = {
    month: previousMonthIso(),
    method: 'wps',
  };

  protected readonly company = signal<CompanySettings | null>(null);
  protected readonly companyAddress = computed(() => {
    const c = this.company();
    if (!c) return 'Corporate Headquarters';
    const parts = [c.address, c.city, c.country].filter(Boolean);
    return parts.length > 0 ? parts.join(', ') : 'Corporate Headquarters';
  });

  protected readonly currencySymbol = computed(() => {
    return this.currencyService.currencySymbol();
  });

  protected readonly kpis = signal([
    { l: 'Gross Payroll', v: '0', c: 'var(--p)' },
    { l: 'Total Deductions', v: '0', c: 'var(--danger)' },
    { l: 'Net Payable', v: '0', c: 'var(--success)' },
  ]);

  protected readonly rows = signal<ComprehensivePayrollRow[]>([]);

  protected readonly activeMonthLabel = computed(() => {
    const parts = this.selectedMonth().split('-');
    const year = parts[0];
    const month = parseInt(parts[1], 10) || 1;
    const name = new Date(parseInt(year, 10), month - 1, 1).toLocaleDateString('en-US', { month: 'long' });
    return `${name} ${year}`;
  });

  protected readonly isCurrentOngoingMonth = computed(() => {
    const [yearStr, monthStr] = this.selectedMonth().split('-');
    const selYear = parseInt(yearStr, 10);
    const selMonth = parseInt(monthStr, 10);
    const now = new Date();
    return selYear === now.getFullYear() && selMonth === (now.getMonth() + 1);
  });

  protected readonly daysLeftInMonth = computed(() => {
    if (!this.isCurrentOngoingMonth()) return 0;
    const [yearStr, monthStr] = this.selectedMonth().split('-');
    const year = parseInt(yearStr, 10);
    const month = parseInt(monthStr, 10);
    const now = new Date();
    const today = now.getDate();
    const daysInMonth = new Date(year, month, 0).getDate();

    // Remaining working days in the month from tomorrow to end of month
    let remaining = 0;
    for (let day = today + 1; day <= daysInMonth; day++) {
      const d = new Date(year, month - 1, day);
      const dow = d.getDay();
      if (dow !== 0 && dow !== 6) {
        remaining++;
      }
    }
    return remaining;
  });

  protected readonly filteredRows = computed(() => {
    const q = this.searchKeyword().toLowerCase().trim();
    const d = this.selectedDept();
    return this.rows().filter((r) => {
      const matchQ =
        !q ||
        r.name.toLowerCase().includes(q) ||
        r.empId.toLowerCase().includes(q) ||
        r.department.toLowerCase().includes(q) ||
        r.designation.toLowerCase().includes(q);
      const matchD = !d || r.department === d;
      return matchQ && matchD;
    });
  });

  protected readonly historyYears = computed<string[]>(() => {
    const years = Array.from(new Set(this.payrollRuns().map((r) => String(r.year)))).sort((a, b) => b.localeCompare(a));
    return years;
  });

  protected readonly historyYearOptions = computed<SelectOption[]>(() => [
    { v: 'all', l: 'All Years' },
    ...this.historyYears().map((y) => ({ v: y, l: y })),
  ]);

  protected readonly deptFilterOptions: SelectOption[] = [
    { v: '', l: 'All Departments' },
    { v: 'Engineering', l: 'Engineering' },
    { v: 'Finance', l: 'Finance' },
    { v: 'HR', l: 'HR' },
    { v: 'Sales', l: 'Sales' },
    { v: 'Marketing', l: 'Marketing' },
    { v: 'Design', l: 'Design' },
  ];

  protected readonly paymentMethodOptions: SelectOption[] = [
    { v: 'wps', l: 'Bank Direct Deposit (WPS)' },
    { v: 'bank', l: 'Direct Bank Transfer (NEFT/RTGS)' },
    { v: 'cheque', l: 'Corporate Cheque' },
    { v: 'cash', l: 'Petty Cash Disbursement' },
  ];

  protected readonly filteredHistoryRuns = computed(() => {
    const yr = this.historyYearFilter();
    const list = this.payrollRuns();
    if (!yr || yr === 'all') return list;
    return list.filter((r) => String(r.year) === yr);
  });

  protected readonly historyTotals = computed(() => {
    const list = this.filteredHistoryRuns();
    return {
      gross: list.reduce((s, r) => s + r.totalGross, 0),
      deductions: list.reduce((s, r) => s + r.totalDeductions, 0),
      net: list.reduce((s, r) => s + r.totalNet, 0),
    };
  });

  protected readonly payrollPage = signal(1);
  protected readonly historyPage = signal(1);
  protected readonly paginatedRows = computed(() => paginateSlice(this.filteredRows(), this.payrollPage()));
  protected readonly paginatedRuns = computed(() => paginateSlice(this.filteredHistoryRuns(), this.historyPage()));

  protected enableSearchEdit(): void {
    this.isSearchReadonly.set(false);
    this.userInteracted = true;
  }

  protected onSearchKeydown(): void {
    this.isSearchReadonly.set(false);
    this.userInteracted = true;
  }

  protected onSearchInput(val: string, event?: Event): void {
    // If browser autofills an email or credential without user interaction
    if (!this.userInteracted && (val.includes('@') || !event?.isTrusted)) {
      this.searchKeyword.set('');
      if (this.searchInputRef?.nativeElement) {
        this.searchInputRef.nativeElement.value = '';
      }
      return;
    }
    this.userInteracted = true;
    this.searchKeyword.set(val || '');
    this.payrollPage.set(1);
  }

  protected clearSearch(): void {
    this.searchKeyword.set('');
    this.payrollPage.set(1);
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
  }

  ngOnInit(): void {
    this.api.company().subscribe({
      next: (c) => this.company.set(c),
      error: () => { },
    });
    this.loadBackendPayroll();
    this.loadPayrollGroups();
  }

  ngAfterViewInit(): void {
    const clearIfAutofilled = () => {
      if (this.searchInputRef?.nativeElement && !this.userInteracted) {
        this.searchInputRef.nativeElement.value = '';
        this.searchKeyword.set('');
      }
    };
    setTimeout(clearIfAutofilled, 50);
    setTimeout(clearIfAutofilled, 150);
    setTimeout(clearIfAutofilled, 300);
    setTimeout(clearIfAutofilled, 600);
    setTimeout(clearIfAutofilled, 1200);
  }

  protected onMonthChange(newMonth: string): void {
    this.selectedMonth.set(newMonth);
    this.payrollPage.set(1);
    this.loadBackendPayroll();
    this.toast.show(`Loaded payroll register for ${this.activeMonthLabel()}`);
  }

  protected formatRunMonth(r: PayrollRun): string {
    const d = new Date(r.year, r.month - 1, 1);
    return d.toLocaleDateString('en-US', { month: 'long', year: 'numeric' });
  }

  protected viewRunMonth(r: PayrollRun): void {
    const m = `${r.year}-${String(r.month).padStart(2, '0')}`;
    this.selectedMonth.set(m);
    this.activeTab.set('monthly');
    this.loadBackendPayroll();
    this.toast.show(`Switched to payroll register for ${this.formatRunMonth(r)}`);
  }

  protected promptReopenRun(run: PayrollRun, event?: Event): void {
    event?.stopPropagation();
    const reason = window.prompt(`Enter mandatory reason to reopen payroll for ${this.formatRunMonth(run)}:`)?.trim();
    if (!reason) {
      this.toast.show('A reason is required to reopen a finalized payroll run.', 'warning');
      return;
    }
    this.api.reopenPayrollRun(run.id, reason).subscribe({
      next: () => {
        this.toast.show(`Payroll for ${this.formatRunMonth(run)} reopened to Draft.`, 'success');
        this.loadPayrollRuns();
        this.loadBackendPayroll();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Failed to reopen payroll run'), 'danger'),
    });
  }

  protected promptDeleteRun(run: PayrollRun, event?: Event): void {
    event?.stopPropagation();
    this.runToDelete.set(run);
  }

  protected confirmDeleteRun(): void {
    const run = this.runToDelete();
    if (!run) return;
    this.deletingRun.set(true);
    this.api.deletePayrollRun(run.id).subscribe({
      next: () => {
        this.deletingRun.set(false);
        const monthLabel = this.formatRunMonth(run);
        this.runToDelete.set(null);
        this.toast.show(`Payroll run for ${monthLabel} removed successfully.`, 'success');
        try {
          localStorage.removeItem('hrms_payroll_' + `${run.year}-${String(run.month).padStart(2, '0')}`);
        } catch { }
        this.loadPayrollRuns();
        this.loadBackendPayroll();
      },
      error: () => {
        this.deletingRun.set(false);
        this.toast.show('Failed to remove payroll run.', 'danger');
      }
    });
  }

  protected loadPayrollRuns(): void {
    this.api.payrollRuns().subscribe({
      next: (runs) => this.payrollRuns.set(runs || []),
      error: () => { }
    });
  }

  protected goToPayslipsForMonth(): void {
    this.router.navigate(['/payslips'], { queryParams: { month: this.selectedMonth() } });
  }

  private loadBackendPayroll(): void {
    const [yearStr, monthStr] = this.selectedMonth().split('-');
    const year = parseInt(yearStr, 10) || new Date().getFullYear();
    const month = parseInt(monthStr, 10) || (new Date().getMonth() + 1);

    // Check if payroll runs exist for this selected month
    this.api.payrollRuns().subscribe({
      next: (runs) => {
        this.payrollRuns.set(runs || []);
        const match = runs.find((r) => r.year === year && r.month === month);
        if (match) {
          this.api.payslipsForRun(match.id).subscribe({
            next: (payslips) => {
              if (payslips && payslips.length > 0) {
                this.applyPayslips(payslips);
              } else {
                this.loadEmployeesOrFallback('Processed');
              }
            },
            error: () => this.loadEmployeesOrFallback('Processed'),
          });
        } else {
          // Check localStorage for offline processed run
          const local = localStorage.getItem('hrms_payroll_' + this.selectedMonth());
          if (local) {
            try {
              const parsed = JSON.parse(local);
              if (Array.isArray(parsed) && parsed.length > 0) {
                this.rows.set(parsed);
                this.updateKpisFromRows(parsed);
                return;
              }
            } catch { }
          }
          // Not processed yet -> show active employees with status 'Pending' for this month
          this.loadEmployeesOrFallback('Pending');
        }
      },
      error: () => {
        const local = localStorage.getItem('hrms_payroll_' + this.selectedMonth());
        if (local) {
          try {
            const parsed = JSON.parse(local);
            if (Array.isArray(parsed) && parsed.length > 0) {
              this.rows.set(parsed);
              this.updateKpisFromRows(parsed);
              return;
            }
          } catch { }
        }
        this.loadEmployeesOrFallback('Pending');
      },
    });
  }

  private applyPayslips(payslips: Payslip[]): void {
    const daysInMonth = payslips[0]?.workingDays || 22;
    const mapped: ComprehensivePayrollRow[] = payslips.map((p, idx) => {
      const basic = p.basicSalary;
      const bonus = p.allowances || 0;
      const unpaidLeave = p.unpaidDays !== undefined ? p.unpaidDays : 0;
      const paidLeave = p.paidLeaveDays !== undefined ? p.paidLeaveDays : 0;
      const fullDay = p.workingDays || daysInMonth;
      const deductions = p.deductions;
      const netPay = p.netPay !== undefined ? p.netPay : Math.max(0, Math.round((basic + bonus - deductions) * 100) / 100);
      return {
        empId: p.employeeCode || (p.employeeId ? p.employeeId.slice(0, 8).toUpperCase() : `EMP-10${idx + 1}`),
        fullEmpId: p.employeeId,
        name: p.employeeName || 'Employee',
        department: p.department || 'Operations',
        designation: p.designation || 'Specialist',
        fullDay,
        halfDay: 0,
        offDay: 8,
        paidLeave,
        unpaidLeave,
        overtimeHours: 0,
        loanAdvance: 0,
        basicSalary: basic,
        allowances: bonus,
        deductions,
        grossEarnings: basic + bonus,
        netPay,
        status: 'Processed',
        bankName: p.bankName,
        accountNumber: p.accountNumber,
        ifscCode: p.ifscCode,
        reductionPercent: p.reductionPercent || 0,
      };
    });
    this.rows.set(mapped);
    this.updateKpisFromRows(mapped);
  }

  private loadEmployeesOrFallback(status: 'Pending' | 'Processed'): void {
    const [yearStr, monthStr] = this.selectedMonth().split('-');
    const year = parseInt(yearStr, 10) || new Date().getFullYear();
    const month = parseInt(monthStr, 10) || (new Date().getMonth() + 1);
    const daysInMonth = new Date(year, month, 0).getDate();
    const startStr = `${year}-${String(month).padStart(2, '0')}-01`;
    const endStr = `${year}-${String(month).padStart(2, '0')}-${String(daysInMonth).padStart(2, '0')}`;

    forkJoin({
      empRes: this.api.employees({ pageSize: 500 }).pipe(catchError(() => of({ items: [], total: 0 }))),
      leavesRes: this.api.leaveRequests({ pageSize: 500 }).pipe(catchError(() => of({ items: [], total: 0 }))),
      typesRes: this.api.leaveTypes().pipe(catchError(() => of([]))),
      holidaysRes: this.api.holidays().pipe(catchError(() => of([]))),
      companyRes: this.api.company().pipe(catchError(() => of(null))),
    }).subscribe({
      next: ({ empRes, leavesRes, typesRes, holidaysRes, companyRes }) => {
        if (empRes?.items && empRes.items.length > 0) {
          const wpw = companyRes?.workingDaysPerWeek ?? 5.0;

          // Calculate monthly working days minus single or multi-day holidays
          const holidayDates = new Set<string>();
          for (const h of holidaysRes || []) {
            if (!h.date) continue;
            const endIso = h.endDate && h.endDate >= h.date ? h.endDate : h.date;
            const cur = new Date(h.date + 'T00:00:00');
            const last = new Date(endIso + 'T00:00:00');
            while (cur <= last) {
              holidayDates.add(cur.toISOString().slice(0, 10));
              cur.setDate(cur.getDate() + 1);
            }
          }
          let monthlyWorkingDays = 0;
          for (let d = 1; d <= daysInMonth; d++) {
            const dt = new Date(year, month - 1, d);
            const dateStr = `${year}-${String(month).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
            if (holidayDates.has(dateStr)) continue; // Minus holiday in month!

            const dow = dt.getDay();
            if (dow >= 1 && dow <= 5) monthlyWorkingDays += 1;
            else if (dow === 6) {
              if (wpw >= 6.0) monthlyWorkingDays += 1;
              else if (wpw >= 5.5) monthlyWorkingDays += 0.5;
            } else if (dow === 0) {
              if (wpw >= 7.0) monthlyWorkingDays += 1;
            }
          }
          if (monthlyWorkingDays <= 0) monthlyWorkingDays = 21;

          const typePaidMap = new Map((typesRes || []).map((t) => [t.name.toLowerCase(), t.isPaid]));
          const approvedLeaves = (leavesRes?.items || []).filter(
            (l) => l.status === 'Approved' && l.fromDate <= endStr && l.toDate >= startStr
          );

          const mapped: ComprehensivePayrollRow[] = empRes.items.map((e, idx) => {
            const basic = e.salary || (5000 + (idx % 5) * 800);
            const dailyRate = monthlyWorkingDays > 0 ? basic / monthlyWorkingDays : 0;

            // Calculate paid and unpaid leaves for this employee
            const empLeaves = approvedLeaves.filter((l) => l.employeeId === e.id);
            let paidLeave = 0;
            let unpaidLeave = 0;

            for (const l of empLeaves) {
              const isUnpaid =
                (typePaidMap.has(l.leaveType.toLowerCase()) && !typePaidMap.get(l.leaveType.toLowerCase())) ||
                (l.leaveType && l.leaveType.toLowerCase().includes('unpaid')) ||
                (l.reason && l.reason.toLowerCase().includes('unpaid'));
              const fromD = l.fromDate > startStr ? l.fromDate : startStr;
              const toD = l.toDate < endStr ? l.toDate : endStr;
              const d1 = new Date(fromD).getTime();
              const d2 = new Date(toD).getTime();
              const days = Math.round((d2 - d1) / (1000 * 60 * 60 * 24)) + 1;
              if (days > 0) {
                if (isUnpaid) unpaidLeave += days;
                else paidLeave += days;
              }
            }

            const fullDay = Math.round(monthlyWorkingDays); // Standard monthly working days (not minus leaves taken)
            const deductions = Math.round(unpaidLeave * dailyRate * 100) / 100;
            const netPay = Math.round((basic - deductions) * 100) / 100;

            return {
              empId: e.employeeCode || `EMP-10${idx + 1}`,
              fullEmpId: e.id,
              name: e.fullName,
              department: e.department || 'Engineering',
              designation: e.jobTitle || 'Software Engineer',
              fullDay,
              halfDay: 0,
              offDay: 8,
              paidLeave,
              unpaidLeave,
              overtimeHours: (idx % 3) * 2,
              loanAdvance: idx === 2 ? 150 : 0,
              basicSalary: basic,
              allowances: 0,
              deductions,
              grossEarnings: basic,
              netPay,
              status,
              bankName: '—',
              accountNumber: '—',
              ifscCode: '—',
              reductionPercent: 0,
            };
          });
          this.rows.set(mapped);
          this.updateKpisFromRows(mapped);
        } else {
          this.loadDefaultDemoRows(status);
        }
      },
      error: () => this.loadDefaultDemoRows(status),
    });
  }

  private loadDefaultDemoRows(_status: 'Pending' | 'Processed'): void {
    this.rows.set([]);
    this.updateKpisFromRows([]);
  }

  protected loadPayrollGroups(): void {
    this.api.payrollGroups().subscribe({
      next: (groups) => this.payrollGroups.set(groups || []),
      error: () => { },
    });
  }

  private loadGroupEmployees(): void {
    this.api.employees({ pageSize: 500 }).subscribe({
      next: (res) =>
        this.groupEmployees.set(
          (res?.items || []).filter((e) => e.status !== 'Terminated' && e.status !== 'Resigned')
        ),
      error: () => { },
    });
  }

  protected openPayrollGroupModal(): void {
    this.editingGroupId.set(null);
    this.groupEmpSearch.set('');
    this.groupSelectedEmpIds.set([]);
    this.groupForm = {
      name: '',
      code: '',
      description: '',
      deductionPercent: 0,
      deductionType: 'Percentage',
      deductionAmount: 0,
      percentageBase: 'Gross',
      effectiveFrom: '',
      defaultBasicSalary: 0,
      payFrequency: 'Monthly',
      isActive: true,
    };
    this.loadGroupEmployees();
    this.showGroupModal.set(true);
  }

  protected editPayrollGroup(g: PayrollGroup): void {
    this.editingGroupId.set(g.id);
    this.groupEmpSearch.set('');
    this.groupSelectedEmpIds.set([...(g.employeeIds || [])]);
    this.groupForm = {
      name: g.name,
      code: g.code,
      description: g.description ?? '',
      deductionPercent: g.deductionPercent ?? 0,
      deductionType: g.deductionType || 'Percentage',
      deductionAmount: g.deductionAmount ?? 0,
      percentageBase: g.percentageBase || 'Gross',
      effectiveFrom: g.effectiveFrom || '',
      defaultBasicSalary: g.defaultBasicSalary,
      payFrequency: g.payFrequency,
      isActive: g.isActive,
    };
    this.loadGroupEmployees();
    this.showGroupModal.set(true);
  }

  protected toggleGroupEmployee(empId: string, checked: boolean): void {
    const current = this.groupSelectedEmpIds();
    if (checked) {
      if (!current.includes(empId)) {
        this.groupSelectedEmpIds.set([...current, empId]);
      }
    } else {
      this.groupSelectedEmpIds.set(current.filter((id) => id !== empId));
    }
  }

  protected savePayrollGroup(): void {
    const name = (this.groupForm.name || '').trim();
    const code = (this.groupForm.code || '').trim().toUpperCase();
    const pct = Number(this.groupForm.deductionPercent ?? 0);
    if (!name || !code) {
      this.toast.show('Group Name and Code are required.', 'warning');
      return;
    }
    if (Number.isNaN(pct) || pct < 0 || pct > 100) {
      this.toast.show('Reduction % must be between 0 and 100.', 'warning');
      return;
    }
    const payload: SavePayrollGroupRequest = {
      name,
      code,
      description: this.groupForm.description?.trim() || null,
      deductionPercent: Math.round(pct * 100) / 100,
      deductionType: this.groupForm.deductionType || 'Percentage',
      deductionAmount: Math.max(0, Number(this.groupForm.deductionAmount ?? 0)),
      percentageBase: this.groupForm.percentageBase || 'Gross',
      effectiveFrom: this.groupForm.effectiveFrom || null,
      defaultBasicSalary: 0,
      payFrequency: 'Monthly',
      isActive: this.groupForm.isActive ?? true,
      employeeIds: this.groupSelectedEmpIds(),
    };
    const editId = this.editingGroupId();
    const req$ = editId ? this.api.updatePayrollGroup(editId, payload) : this.api.createPayrollGroup(payload);
    req$.subscribe({
      next: () => {
        this.toast.show(editId ? 'Payroll group updated!' : 'Payroll group added!', 'success');
        this.showGroupModal.set(false);
        this.loadPayrollGroups();
        this.loadBackendPayroll();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Failed to save payroll group'), 'danger'),
    });
  }

  protected async deletePayrollGroup(g: PayrollGroup): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Payroll Group',
      message: `Are you sure you want to delete payroll group "${g.name}" (${g.code})?`,
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;
    this.api.deletePayrollGroup(g.id).subscribe({
      next: () => {
        this.toast.show('Payroll group deleted.', 'success');
        this.loadPayrollGroups();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Could not delete payroll group.'), 'danger'),
    });
  }

  protected exportHistoryCsv(): void {
    const list = this.filteredHistoryRuns();
    if (list.length === 0) {
      this.toast.show('No finalized payroll runs to export.', 'warning');
      return;
    }
    const headers = ['Pay Period', 'Pay Date', 'Employees', 'Gross Payroll', 'Total Deductions', 'Net Payable', 'Status'];
    const rows = list.map((r) =>
      [
        `"${this.formatRunMonth(r)}"`,
        r.payDate,
        r.employeeCount,
        r.totalGross,
        r.totalDeductions,
        r.totalNet,
        r.status,
      ].join(',')
    );
    const csv = [headers.join(','), ...rows].join('\n');
    const blob = new Blob([csv], { type: 'text/csv' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `Payroll_History_${this.historyYearFilter()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
    this.toast.show('Payroll history exported to CSV.', 'success');
  }

  private updateKpisFromRows(rows: ComprehensivePayrollRow[]): void {
    const gross = rows.reduce((s, r) => s + r.grossEarnings, 0);
    const deductions = rows.reduce((s, r) => s + r.deductions, 0);
    const net = rows.reduce((s, r) => s + r.netPay, 0);
    const sym = this.currencySymbol();

    this.kpis.set([
      { l: 'Gross Payroll', v: `${sym}${gross.toLocaleString()}`, c: 'var(--p)' },
      { l: 'Total Deductions', v: `-${sym}${deductions.toLocaleString()}`, c: 'var(--danger)' },
      { l: 'Net Payable', v: `${sym}${net.toLocaleString()}`, c: 'var(--success)' },
    ]);
  }

  protected statusClass(s: ComprehensivePayrollRow['status']): string {
    return s === 'Processed' ? 'badge-success' : s === 'Pending' ? 'badge-warning' : 'badge-danger';
  }

  protected openRunModal(): void {
    const curSel = this.selectedMonth();
    const now = new Date();
    const curMonthStart = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}`;
    this.runForm.month = curSel && curSel < curMonthStart ? curSel : previousMonthIso();
    this.showRunModal.set(true);
    this.loadRunPreview();
  }

  protected loadRunPreview(): void {
    const [yearStr, monthStr] = this.runForm.month.split('-');
    const year = parseInt(yearStr, 10) || new Date().getFullYear();
    const month = parseInt(monthStr, 10) || (new Date().getMonth() + 1);

    this.isLoadingPreview.set(true);
    this.checkPreflight();

    this.api.payrollRunPreview(month, year, 0).subscribe({
      next: (res) => {
        this.isLoadingPreview.set(false);
        this.previewData.set(res);
        this.previewRows.set((res.rows || []).map((r) => ({ ...r })));
      },
      error: (err) => {
        this.isLoadingPreview.set(false);
        this.previewData.set(null);
        this.previewRows.set([]);
        this.toast.show(extractApiError(err, 'Failed to load payroll preview'), 'danger');
      },
    });
  }

  protected blockInvalidPercentKey(event: KeyboardEvent): void {
    if (['-', '+', 'e', 'E'].includes(event.key)) {
      event.preventDefault();
    }
  }

  private normalizePercentInput(input: HTMLInputElement, normalizeEmpty: boolean): number {
    const raw = input.value.trim();
    if (raw === '') {
      if (normalizeEmpty) input.value = '0';
      return 0;
    }
    const parsed = Number(raw);
    if (Number.isNaN(parsed) || parsed < 0) {
      input.value = '0';
      this.toast.show('Reduction % must be between 0 and 100.', 'warning');
      return 0;
    }
    if (parsed > 100) {
      input.value = '100';
      this.toast.show('Reduction % must be between 0 and 100.', 'warning');
      return 100;
    }
    const rounded = Math.round(parsed * 100) / 100;
    if (normalizeEmpty) {
      input.value = String(rounded);
    }
    return rounded;
  }

  protected onGroupReductionInput(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.groupForm.deductionPercent = this.normalizePercentInput(input, false);
  }

  protected onGroupReductionBlur(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.groupForm.deductionPercent = this.normalizePercentInput(input, true);
  }

  protected onPreviewReductionInput(empId: string, event: Event): void {
    const input = event.target as HTMLInputElement;
    const val = this.normalizePercentInput(input, false);
    this.updatePreviewRow(empId, 'reductionPercent', val);
  }

  protected onPreviewReductionBlur(empId: string, event: Event): void {
    const input = event.target as HTMLInputElement;
    const val = this.normalizePercentInput(input, true);
    this.updatePreviewRow(empId, 'reductionPercent', val);
  }

  protected updatePreviewRow(
    empId: string,
    field: 'basicSalary' | 'reductionPercent' | 'bonus' | 'extraDeductions',
    rawVal: unknown
  ): void {
    let val = Number(rawVal);
    if (Number.isNaN(val) || val < 0) val = 0;
    if (field === 'reductionPercent' && val > 100) val = 100;

    this.previewRows.update((rows) =>
      rows.map((r) => {
        if (r.employeeId !== empId) return r;
        const updated = { ...r, [field]: val };
        const workingDays = updated.workingDays > 0 ? updated.workingDays : 22;
        const dailyRate = updated.basicSalary / workingDays;
        const unpaidDeduction = Math.round(updated.unpaidLeaveDays * dailyRate * 100) / 100;
        const afterUnpaid = Math.max(0, updated.basicSalary - unpaidDeduction);
        const groupReductionAmount = Math.round(afterUnpaid * (updated.reductionPercent / 100) * 100) / 100;
        const totalDeductions = Math.round((unpaidDeduction + groupReductionAmount + updated.extraDeductions) * 100) / 100;
        const netSalary = Math.max(0, Math.round((updated.basicSalary + updated.bonus - totalDeductions) * 100) / 100);
        return {
          ...updated,
          unpaidDeduction,
          groupReductionAmount,
          totalDeductions,
          netSalary,
        };
      })
    );
  }

  protected checkPreflight(): void {
    this.isCheckingPreflight.set(true);
    const [yearStr, monthStr] = this.runForm.month.split('-');
    const year = parseInt(yearStr, 10) || new Date().getFullYear();
    const month = parseInt(monthStr, 10) || (new Date().getMonth() + 1);

    this.api.payrollPreflightCheck(month, year).subscribe({
      next: (res) => {
        this.isCheckingPreflight.set(false);
        this.preflightResult.set(res);
      },
      error: () => {
        this.isCheckingPreflight.set(false);
        this.preflightResult.set({ canRun: true, pendingLeavesCount: 0, message: 'All checks clear.', pendingEmployeeNames: [] });
      },
    });
  }

  protected getNetPayInWords(amount: number): string {
    return amountInWords(amount, 'Rupees');
  }

  protected openPayslip(r: ComprehensivePayrollRow): void {
    this.selectedRow.set(r);
  }

  protected openFullPayslip(r: ComprehensivePayrollRow): void {
    const targetId = r.fullEmpId || r.empId;
    this.selectedRow.set(null);
    this.router.navigate(['/payslips'], { queryParams: { employeeId: targetId } });
  }

  protected downloadModalPayslip(): void {
    const r = this.selectedRow();
    if (!r) return;

    const doc = new jsPDF({ orientation: 'portrait', unit: 'mm', format: 'a4' });

    // Header Background Bar (Navy / Dark Slate)
    doc.setFillColor(15, 23, 42); // #0f172a
    doc.rect(0, 0, 210, 30, 'F');

    doc.setTextColor(255, 255, 255);
    doc.setFont('helvetica', 'bold');
    doc.setFontSize(18);
    doc.text(this.company()?.companyName || 'HRNexus Corp', 14, 13);

    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8.5);
    doc.text(this.companyAddress(), 14, 20);

    doc.setFont('helvetica', 'bold');
    doc.setFontSize(12);
    doc.text('PAYSLIP', 196, 13, { align: 'right' });
    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8.5);
    doc.text(`Period: ${this.activeMonthLabel()}`, 196, 20, { align: 'right' });
    doc.text(`Status: ${r.status}`, 196, 25, { align: 'right' });

    // Employee & Bank Details in 2 Columns
    doc.setDrawColor(229, 231, 235);
    doc.setFillColor(249, 250, 251);
    doc.roundedRect(14, 35, 182, 38, 2, 2, 'FD');

    doc.setTextColor(17, 24, 39);
    doc.setFont('helvetica', 'bold');
    doc.setFontSize(9);
    doc.text('EMPLOYEE DETAILS', 18, 41);
    doc.text('PAYMENT DETAILS', 110, 41);

    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8);
    doc.setTextColor(107, 114, 128);
    doc.text('Employee Name:', 18, 48);
    doc.text('Employee Code:', 18, 54);
    doc.text('Designation:', 18, 60);
    doc.text('Department:', 18, 66);

    doc.text('Bank Name:', 110, 48);
    doc.text('Bank A/c No:', 110, 54);
    doc.text('IFSC Code:', 110, 60);
    doc.text('Work Location:', 110, 66);

    doc.setTextColor(17, 24, 39);
    doc.setFont('helvetica', 'bold');
    doc.text(r.name, 48, 48);
    doc.text(r.empId, 48, 54);
    doc.text(r.designation, 48, 60);
    doc.text(r.department, 48, 66);

    doc.text(r.bankName || '—', 138, 48);
    doc.text(r.accountNumber || '—', 138, 54);
    doc.text(r.ifscCode || '—', 138, 60);
    doc.text(this.company()?.city || '—', 138, 66);

    // Attendance & Working Days Summary Box
    doc.setFillColor(243, 244, 246);
    doc.roundedRect(14, 76, 182, 14, 2, 2, 'F');
    doc.setFont('helvetica', 'bold');
    doc.setFontSize(8.5);
    doc.setTextColor(17, 24, 39);
    doc.text(`Total Payable Days: ${r.fullDay}`, 18, 84.5);

    doc.setFont('helvetica', 'normal');
    doc.setTextColor(75, 85, 99);
    doc.text(`Worked: ${r.fullDay}  |  Weekly Off: ${r.offDay}  |  Holiday: 0  |  Unpaid: ${r.unpaidLeave}  |  Paid Leave: ${r.paidLeave}`, 75, 84.5);

    // Earnings & Deductions Tables (Side by Side)
    let y = 94;
    doc.setFillColor(243, 244, 246);
    doc.rect(14, y, 91, 8, 'F');
    doc.rect(105, y, 91, 8, 'F');

    doc.setFont('helvetica', 'bold');
    doc.setFontSize(8.5);
    doc.setTextColor(31, 41, 55);
    doc.text('EARNINGS', 18, y + 5.5);
    doc.text('AMOUNT (INR)', 101, y + 5.5, { align: 'right' });
    doc.text('DEDUCTIONS', 109, y + 5.5);
    doc.text('AMOUNT (INR)', 192, y + 5.5, { align: 'right' });

    y += 13;
    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8.5);
    doc.setTextColor(75, 85, 99);

    const pdfSym = this.currencyService.currencyPdfSymbol();

    // Row 1 & Bonus row in PDF
    doc.text('Basic Salary', 18, y);
    doc.text(`${pdfSym}${r.basicSalary.toLocaleString()}.00`, 101, y, { align: 'right' });
    doc.text('Total Deductions', 109, y);
    doc.text(`${pdfSym}${r.deductions.toLocaleString()}.00`, 192, y, { align: 'right' });
    if ((r.allowances || 0) > 0) {
      y += 6;
      doc.text('Bonus / Incentives', 18, y);
      doc.text(`${pdfSym}${r.allowances.toLocaleString()}.00`, 101, y, { align: 'right' });
    }

    // Totals Box
    y += 14;
    doc.setFillColor(249, 250, 251);
    doc.rect(14, y, 91, 8, 'F');
    doc.rect(105, y, 91, 8, 'F');

    doc.setFont('helvetica', 'bold');
    doc.setTextColor(17, 24, 39);
    doc.text('Total Gross Earnings', 18, y + 5.5);
    doc.text(`${pdfSym}${r.grossEarnings.toLocaleString()}.00`, 101, y + 5.5, { align: 'right' });
    doc.text('Total Deductions', 109, y + 5.5);
    doc.text(`${pdfSym}${r.deductions.toLocaleString()}.00`, 192, y + 5.5, { align: 'right' });

    // Net Pay Callout (Emerald Green)
    y += 18;
    doc.setFillColor(236, 253, 245); // #ecfdf5
    doc.setDrawColor(16, 185, 129); // #10b981
    doc.roundedRect(14, y, 182, 22, 2, 2, 'FD');

    doc.setTextColor(6, 95, 70); // #065f46
    doc.setFont('helvetica', 'bold');
    doc.setFontSize(10.5);
    doc.text('TOTAL NET PAYABLE:', 20, y + 8);
    doc.setFontSize(13);
    doc.text(`${pdfSym}${r.netPay.toLocaleString()}.00`, 190, y + 8, { align: 'right' });

    doc.setFont('helvetica', 'normal');
    doc.setFontSize(8);
    doc.setTextColor(4, 120, 87);
    doc.text(`Amount in Words: ${this.getNetPayInWords(r.netPay)}`, 20, y + 15);
    doc.text('Total Net Payable = Gross Earnings - Total Deductions', 190, y + 19, { align: 'right' });

    // Disclaimer
    doc.setFont('helvetica', 'normal');
    doc.setFontSize(7.5);
    doc.setTextColor(156, 163, 175);
    doc.text('This PDF is system-generated, no signature required.', 105, 275, { align: 'center' });

    // Save and download file
    const safeName = r.name.replace(/[^a-zA-Z0-9]/g, '_');
    doc.save(`Payslip_${safeName}_${this.selectedMonth()}.pdf`);
    this.toast.show(`Payslip downloaded for ${r.name}!`, 'success');
  }

  protected executeRunPayroll(): void {
    const pv = this.previewData();
    if (pv && !pv.canRun) {
      this.toast.show(pv.blockReason || 'Payroll cannot be finalized for this period yet.', 'danger');
      return;
    }

    if (this.preflightResult() && (this.preflightResult()!.missingBankDetailsCount || 0) > 0) {
      this.toast.show(
        `Cannot run payroll: Compulsory bank details (Bank A/c No. & IFSC Code) are missing for: ${this.preflightResult()!.missingBankEmployeeNames?.join(', ')}. Please fill them first.`,
        'danger'
      );
      return;
    }

    if (this.preflightResult() && this.preflightResult()!.pendingLeavesCount > 0) {
      this.toast.show(
        `Cannot run payroll: Please approve or reject pending leaves for: ${this.preflightResult()!.pendingEmployeeNames.join(', ')} first.`,
        'danger'
      );
      return;
    }

    if (this.previewRows().some((r) => Number(r.reductionPercent) < 0 || Number(r.reductionPercent) > 100)) {
      this.toast.show('Reduction % must be between 0 and 100.', 'warning');
      return;
    }

    this.runningPayroll.set(true);
    const [yearStr, monthStr] = this.runForm.month.split('-');
    const year = parseInt(yearStr, 10) || new Date().getFullYear();
    const month = parseInt(monthStr, 10) || (new Date().getMonth() + 1);

    const modeMap: Record<string, string> = {
      wps: 'Wps',
      bank: 'BankTransfer',
      cheque: 'Cheque',
      cash: 'Cash',
    };
    const paymentMethod = modeMap[this.runForm.method.toLowerCase()] || 'Wps';

    const overrides = this.previewRows().map((row) => ({
      employeeId: row.employeeId,
      basicSalary: Number(row.basicSalary) || 0,
      reductionPercent: Math.min(100, Math.max(0, Number(row.reductionPercent) || 0)),
      bonus: Number(row.bonus) || 0,
      extraDeductions: Number(row.extraDeductions) || 0,
    }));

    this.api.runPayroll({
      month,
      year,
      paymentMethod,
      reductionPercent: 0,
      overrides,
    }).subscribe({
      next: (run) => {
        this.runningPayroll.set(false);
        this.showRunModal.set(false);
        this.selectedMonth.set(this.runForm.month);
        this.toast.show(`Payroll for ${this.runForm.month} finalized successfully! Payslips & notifications dispatched.`, 'success');
        this.notifState.refresh();

        this.api.payslipsForRun(run.id).subscribe({
          next: (slips) => {
            if (slips && slips.length > 0) {
              this.applyPayslips(slips);
            } else {
              this.markCurrentRowsProcessed();
            }
          },
          error: () => this.markCurrentRowsProcessed(),
        });
        this.loadPayrollRuns();
      },
      error: (err) => {
        this.runningPayroll.set(false);
        if (err?.status === 409) {
          this.showRunModal.set(false);
          this.toast.show(`Payroll for ${this.runForm.month} was already finalized in database.`, 'info');
          this.loadBackendPayroll();
        } else {
          this.toast.show(extractApiError(err, 'Failed to finalize payroll.'), 'danger');
        }
        this.loadPayrollRuns();
      },
    });
  }

  private markCurrentRowsProcessed(): void {
    const updated = this.rows().map((r) => ({ ...r, status: 'Processed' as const }));
    this.rows.set(updated);
    this.updateKpisFromRows(updated);
    try {
      localStorage.setItem('hrms_payroll_' + this.selectedMonth(), JSON.stringify(updated));
    } catch { }
  }

  protected exportCsv(): void {
    const headers = [
      'Emp ID',
      'Name',
      'Department',
      'Designation',
      'Full Day',
      'Half Day',
      'Paid Leave',
      'Unpaid Leave',
      'Basic Salary',
      'Bonus',
      'Deductions',
      'Net Pay',
      'Status',
    ];
    const rows = this.filteredRows().map((r) =>
      [
        r.empId,
        `"${r.name}"`,
        `"${r.department}"`,
        `"${r.designation}"`,
        r.fullDay,
        r.halfDay,
        r.paidLeave,
        r.unpaidLeave,
        r.basicSalary,
        r.allowances,
        r.deductions,
        r.netPay,
        r.status,
      ].join(',')
    );
    const csv = [headers.join(','), ...rows].join('\n');
    const blob = new Blob([csv], { type: 'text/csv' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `Payroll_${this.selectedMonth()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
    this.toast.show('Payroll Register exported to CSV');
  }
}

function previousMonthIso(): string {
  const d = new Date();
  d.setDate(1);
  d.setMonth(d.getMonth() - 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
}
