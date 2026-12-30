import { UnchangedDirective } from '../../shared/unchanged.directive';
import { CommonModule } from '@angular/common';
import { AfterViewInit, Component, ElementRef, OnDestroy, OnInit, ViewChild, computed, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterModule } from '@angular/router';
import { ApiService } from '../../core/api/api.service';
import { AttendancePerson, AttendanceRecord, EmployeeListItem, EmployeePunch, MonthlyMusterDay, ShiftTemplateDto, TodayAttendanceOverview } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { PermissionService } from '../../core/services/permission.service';
import { SessionService } from '../../core/services/session.service';
import { ToastService } from '../../core/services/toast.service';
import { UiService } from '../../core/services/ui.service';
import { extractApiError } from '../../core/utils/validation.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { NoAutofillDirective } from '../../shared/no-autofill.directive';
import { BulkAttendanceComponent } from './bulk-attendance.component';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { Time12hPickerComponent, normalizeTime24h } from '../../shared/time-12h-picker.component';
import { serverPage } from '../../core/server-page';
import { serverSearch } from '../../core/server-search';
import { SavedForm } from '../../core/utils/form-changes.util';
import { map, tap } from 'rxjs';

interface Regularization {
  id: string;
  employeeId?: string;
  employeeName: string;
  n?: string;
  date: string;
  inTime: string;
  outTime: string;
  reason: string;
  status: 'Pending' | 'Approved' | 'Rejected' | string;
  dayType?: string | null;
}

interface DynamicAttendanceRow {
  id: string;
  employeeCode: string;
  employeeName: string;
  department: string;
  date: string;
  checkIn: string;
  checkOut: string;
  workHours: number;
  breakMinutes?: number;
  status: string;
  device?: string;
  dayStatusBadge: 'FD' | 'HD' | 'WK' | 'AB' | 'LV' | 'HL' | 'OD' | '—';
  dayStatusColor: string;
  dayStatusBg: string;
}

interface TimelineSegment {
  type: 'work' | 'break' | 'overtime' | 'late' | 'dayoff' | 'absent' | 'scheduled';
  label: string;
  timeRange: string;
  durationLabel: string;
  leftPercent: number;
  widthPercent: number;
  tooltip: string;
}

interface MusterDay {
  day: number;
  dateStr: string;
  dateFormatted: string;
  dayLabel: string;
  dayOfWeek: string;
  isWeekend: boolean;
  isToday: boolean;
  isFuture: boolean;
  dayStatusBadge: 'FD' | 'HD' | 'WK' | 'AB' | 'LV' | 'HL' | 'OD' | '—';
  dayStatusColor: string;
  dayStatusBg: string;
  attendanceIcon: 'P' | 'A' | 'L' | '⚠️' | '—';
  attendanceIconClass: string;
  actionStatus: string;
  inTime: string;
  inTimeRaw: string;
  outTime: string;
  outTimeRaw: string;
  durationStr: string;
  isEarlyOut: boolean;
  isLateIn: boolean;
  totalTimeStr: string;
  breakHoursStr: string;
  productiveHoursStr: string;
  extraTimeStr: string;
  shiftName: string;
  locationName: string;
  jobRole: string;
  workHoursRaw: number;
  status: string;
  color: string;
  hours: string;
  timelineSegments: TimelineSegment[];
  breakMinutes?: number;
  punches?: EmployeePunch[];
}

@Component({
  selector: 'app-attendance',
  imports: [CommonModule, FormsModule, IconDirective, RouterModule, TablePaginationComponent, NoAutofillDirective, SelectComponent, Time12hPickerComponent, BulkAttendanceComponent, UnchangedDirective],
  template: `
    <!-- Top Action Header -->
    @if (tab() !== 'muster') {
      <div class="flex justify-end items-center" style="margin-bottom: 14px; flex-wrap: wrap; gap: 10px;">
        <div class="flex gap-2" style="flex-wrap: wrap;">
          <button class="btn btn-outline btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="exportCsv()">
            <span [appIcon]="'download'"></span> Export CSV
          </button>
          @if (canRecord()) {
            <button class="btn btn-outline btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="openManualAttendanceModal()">
              <span [appIcon]="'plus'"></span> + Manual Attendance
            </button>
            <button class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="openQuickPunchModal()">
              <span [appIcon]="'clock'"></span> + Record Punch
            </button>
            <a class="btn btn-outline btn-sm" routerLink="/kiosk" target="_blank" style="display: flex; align-items: center; gap: 6px; border-color: #38bdf8; color: #0284c7; font-weight: 700;">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm0 3c1.66 0 3 1.34 3 3s-1.34 3-3 3-3-1.34-3-3 1.34-3 3-3zm0 14.2c-2.5 0-4.71-1.28-6-3.22.03-1.99 4-3.08 6-3.08 1.99 0 5.97 1.09 6 3.08-1.29 1.94-3.5 3.22-6 3.22z"/></svg>
              Face Kiosk ⛶
            </a>
          }
        </div>
      </div>
    }

    <!-- Daily KPIs (when on daily or reg tab) -->
    @if (tab() !== 'muster') {
      <div class="grid-4 attendance-kpis-grid" style="margin-bottom: 14px; gap: 14px;">
        @for (k of kpis(); track k.l) {
          <div class="kpi-card">
            <div class="kpi-icon" [style.background]="k.c + '18'" [style.color]="k.c">
              <span [appIcon]="'clock'"></span>
            </div>
            <div class="kpi-value">{{ k.v }}</div>
            <div class="kpi-label">{{ k.l }}</div>
          </div>
        }
      </div>
    }

    <!-- Main Navigation Tabs -->
    <div class="tabs-nav-bar" style="display: flex; gap: 10px; border-bottom: 1px solid var(--border); margin-bottom: 16px; flex-wrap: wrap;">
      <button
        class="tab-btn"
        [class.active]="tab() === 'daily'"
        (click)="tab.set('daily')"
        style="padding: 10px 18px; font-weight: 700; font-size: 13px; border: none; background: transparent; cursor: pointer; border-bottom: 2.5px solid transparent;"
        [style.border-bottom-color]="tab() === 'daily' ? 'var(--p)' : 'transparent'"
        [style.color]="tab() === 'daily' ? 'var(--p)' : 'var(--muted)'"
      >
        Daily Punch Log
      </button>
      <button
        class="tab-btn"
        [class.active]="tab() === 'muster'"
        (click)="openMusterTab()"
        style="padding: 10px 18px; font-weight: 700; font-size: 13px; border: none; background: transparent; cursor: pointer; border-bottom: 2.5px solid transparent;"
        [style.border-bottom-color]="tab() === 'muster' ? 'var(--p)' : 'transparent'"
        [style.color]="tab() === 'muster' ? 'var(--p)' : 'var(--muted)'"
      >
        Monthly Muster (Employee View)
      </button>
      @if (canReg() || session.isTeamManager()) {
        <button
          class="tab-btn"
          [class.active]="tab() === 'reg'"
          (click)="tab.set('reg')"
          style="padding: 10px 18px; font-weight: 700; font-size: 13px; border: none; background: transparent; cursor: pointer; border-bottom: 2.5px solid transparent;"
          [style.border-bottom-color]="tab() === 'reg' ? 'var(--p)' : 'transparent'"
          [style.color]="tab() === 'reg' ? 'var(--p)' : 'var(--muted)'"
        >
          Regularization Requests
          <span style="background: var(--p); color: #fff; font-size: 11px; font-weight: 700; padding: 2px 7px; border-radius: 20px; margin-left: 6px;">
            {{ pendingCount() }}
          </span>
        </button>
      }
    </div>

    <!-- TAB 1: DAILY PUNCH LOG WIDGET -->
    @if (tab() === 'daily') {
      <div class="card daily-punch-widget">
        <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; flex-shrink: 0;">
          <div style="display: flex; align-items: center; gap: 8px;">
            <div class="card-title">Daily Punch Records</div>
            <span class="badge badge-success" style="display: inline-flex; align-items: center; gap: 6px; padding: 4px 10px;">
              <span class="pulse-indicator"></span>
              Live Records
            </span>
            <span style="font-size: 12px; color: var(--muted); font-weight: 600; margin-left: 6px;">
              ({{ daily.total() }} {{ daily.total() === 1 ? 'record' : 'records' }})
            </span>
          </div>

          <div style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
            <!-- Instant Search Input with Icon and Clear Button -->
            <div style="position: relative; display: flex; align-items: center;">
              <span style="position: absolute; left: 10px; color: var(--muted); pointer-events: none; display: flex;">
                <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/></svg>
              </span>
              <input 
                #searchInput
                type="search" 
                id="attendance_search_filter_query"
                name="attendance_search_filter_query"
                class="form-control" 
                placeholder="Search employee, ID, dept..." 
                style="width: 220px; font-size: 12px; padding: 6px 28px 6px 30px;"
                [ngModel]="searchKeyword()"
                (ngModelChange)="onSearchInput($event)"
                (search)="onSearchInput($any($event.target).value)"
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
                <button aria-label="Clear" 
                  type="button" 
                  (click)="clearSearch()"
                  style="position: absolute; right: 8px; background: none; border: none; font-size: 13px; cursor: pointer; color: var(--muted); padding: 2px 4px; display: flex; align-items: center;"
                  title="Clear search"
                >
                  ✕
                </button>
              }
            </div>

            <!-- Date Picker Filter -->
            <input 
              type="date" 
              class="form-control" 
              style="width: 140px; font-size: 12px; padding: 6px 10px;"
              [ngModel]="filterDate()"
              (ngModelChange)="onFilterDateChange($event)"
            />

            <!-- Status Dropdown Filter -->
            <app-select
              width="140px"
              [options]="dailyStatusOptions"
              [value]="filterStatus()"
              (valueChange)="onFilterStatusChange($event)"
            />

            <!-- Refresh Button -->
            <button 
              class="btn btn-outline btn-sm" 
              style="display: flex; align-items: center; gap: 5px; padding: 6px 12px;"
              (click)="refreshDailyAttendance()"
              title="Refresh live attendance"
            >
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M21 12a9 9 0 0 0-9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M3 12a9 9 0 0 0 9 9 9.75 9.75 0 0 0 6.74-2.74L21 16"/><path d="M16 21h5v-5"/></svg>
              Refresh
            </button>
          </div>
        </div>

        <div class="mobile-scroll-hint" style="margin: 0 16px 10px 16px;">
          <span [appIcon]="'chevron-right'"></span> Swipe horizontally to view all employee punch records
        </div>

        <div class="table-wrap custom-scroll daily-punch-table-wrap">
          <table class="daily-punch-table" style="width: 100%; min-width: 960px;">
            <thead>
              <tr>
                <th class="pin-1">Employee</th>
                <th class="pin-2">Date</th>
                <th style="min-width: 110px;">Department</th>
                <th style="min-width: 90px;">Check In</th>
                <th style="min-width: 90px;">Check Out</th>
                <th style="min-width: 95px;">Work Hours</th>
                <th style="min-width: 90px;">Status</th>
                <th style="min-width: 130px; text-align: center; padding-right: 16px;">Action</th>
              </tr>
            </thead>
            <tbody>
              @for (row of daily.rows(); track row.id) {
                <tr>
                  <td class="pin-1">
                    <div class="table-avatar" style="cursor: pointer;" (click)="viewEmployeeMuster(row.id)">
                      <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p); font-weight: 700;">
                        {{ row.employeeName.charAt(0) }}
                      </div>
                      <div>
                        <div style="font-weight: 700; font-size: 13px; color: var(--p);">{{ row.employeeName }}</div>
                        <div style="font-size: 11px; color: var(--muted);">{{ row.employeeCode }}</div>
                      </div>
                    </div>
                  </td>
                  <td class="pin-2" style="font-size: 13px; font-weight: 600;">{{ row.date }}</td>
                  <td style="font-size: 13px; color: var(--muted);">{{ row.department }}</td>
                  <td style="font-size: 13px; font-weight: 700; color: var(--text);">
                    {{ row.checkIn || '—' }}
                  </td>
                  <td style="font-size: 13px; font-weight: 700; color: var(--text);">
                    {{ row.checkOut || '—' }}
                  </td>
                  <td style="font-size: 13px; font-weight: 600;">
                    {{ row.workHours ? (row.workHours + ' hrs') : '—' }}
                  </td>
                  <td>
                    <span class="badge" [class]="statusClass(row.status)">
                      {{ row.status }}
                    </span>
                  </td>
                  <td style="text-align: center; padding: 8px 16px; white-space: nowrap;">
                    <button class="btn-view-muster" (click)="viewEmployeeMuster(row.id)">
                      View Muster ›
                    </button>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="8" style="text-align: center; padding: 36px 20px; color: var(--muted);">
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px;">
                      <div style="font-size: 13px; font-weight: 500;">
                        @if (!daily.loaded()) {
                          Loading attendance records…
                        } @else if (searchKeyword() || filterStatus()) {
                          No attendance records found matching filters: "{{ searchKeyword() || filterStatus() }}".
                        } @else {
                          No attendance records found for {{ filterDate() }}.
                        }
                      </div>
                      @if (searchKeyword() || filterStatus()) {
                        <button 
                          type="button" 
                          class="btn btn-outline btn-sm btn-auto" 
                          style="width: auto !important; height: auto !important; padding: 6px 14px !important; font-size: 12px; margin-top: 4px; display: inline-flex; align-items: center; gap: 6px;"
                          (click)="clearFilters()"
                        >
                          <span [appIcon]="'x'"></span> Clear Filters
                        </button>
                      }
                    </div>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <app-table-pagination [total]="daily.total()" [page]="dailyPage()" (pageChange)="dailyPage.set($event)" />
      </div>
    }

    <!-- TAB 2: MONTHLY MUSTER REGISTER (IMAGE 2 DESIGN & LOGIC) -->
    @if (tab() === 'muster') {
      <div class="time-mgmt-layout">
        <!-- ── LEFT PANE: PRESENT SUMMARY & EMPLOYEE ROSTER ── -->
        <div class="time-mgmt-sidebar">
          <div class="sidebar-header-box">
            <div class="sidebar-main-title">Attendance</div>
            <div class="date-switcher-pill">
              <button type="button" class="nav-arrow-mini" (click)="prevDay()" title="Previous day">‹</button>
              <label class="switcher-date-wrapper" title="Click to choose a date">
                <span class="switcher-date-text">{{ filterDateFormatted() }}</span>
                <input
                  type="date"
                  class="pill-date-native"
                  [ngModel]="filterDate()"
                  (ngModelChange)="onFilterDateChange($event)"
                />
              </label>
              <button type="button" class="nav-arrow-mini" (click)="nextDay()" title="Next day">›</button>
            </div>
          </div>

          <!-- Present Summary Card -->
          <div class="present-summary-card">
            <div class="summary-top">
              <span class="sum-icon">📋</span>
              <span class="sum-title">Present Summary</span>
            </div>
            <div class="summary-grid-three">
              <div class="sum-col">
                <div class="sum-lbl">On time</div>
                <div class="sum-val">{{ onTimeCount() }}</div>
              </div>
              <div class="sum-col">
                <div class="sum-lbl">Late clock-in</div>
                <div class="sum-val" [class.text-warning]="lateInCount() > 0">{{ lateInCount() }}</div>
              </div>
              <div class="sum-col">
                <div class="sum-lbl">Early clock-out</div>
                <div class="sum-val" [class.text-danger]="earlyOutCount() > 0">{{ earlyOutCount() }}</div>
              </div>
            </div>
          </div>

          <!-- Search Bar for Sidebar -->
          <div class="sidebar-search-container">
            <span class="search-mini-icon">🔍</span>
            <input 
              type="text" 
              appNoAutofill
              class="sidebar-search-field" 
              placeholder="Search employee..." 
              [ngModel]="sidebarSearch()" 
              (ngModelChange)="sidebarSearch.set($event)"
            />
          </div>

          <!-- Employee Roster Header -->
          <div class="roster-header-row">
            <span>Employee Name</span>
            <span>Clock-in &amp; Out</span>
          </div>

          <!-- Employee List -->
          <div class="roster-scroll-container">
            @for (emp of filteredSidebarEmployees(); track emp.id) {
              <div 
                class="roster-item-card" 
                [class.active]="emp.id === selectedMusterEmpId()"
                [id]="'roster-emp-' + emp.id"
                (click)="selectEmployeeFromSidebar(emp.id)"
              >
                <div class="roster-user-left">
                  <div class="roster-avatar-circle" [style.background]="emp.id === selectedMusterEmpId() ? 'var(--p)' : 'var(--p-soft)'" [style.color]="emp.id === selectedMusterEmpId() ? '#fff' : 'var(--p)'">
                    {{ emp.fullName.charAt(0) }}
                  </div>
                  <div class="roster-names">
                    <div class="roster-name-title">{{ emp.fullName }}</div>
                    <div class="roster-code-sub">{{ emp.employeeCode }}</div>
                  </div>
                </div>

                <div class="roster-clock-right">
                  <span class="roster-time-tag">{{ getEmpTodayCheckIn(emp.id) }}</span>
                  <span 
                    class="status-indicator-dot" 
                    [class.dot-active]="isEmpActive(emp.id)"
                    [class.dot-on-time]="!isEmpActive(emp.id) && isEmpOnTime(emp.id)" 
                    [class.dot-late]="!isEmpActive(emp.id) && isEmpLate(emp.id)" 
                    [class.dot-absent]="!isEmpPresent(emp.id)"
                    [title]="getEmpStatusTooltip(emp.id)"
                  ></span>
                </div>
              </div>
            }
          </div>
        </div>

        <!-- ── RIGHT PANE: EMPLOYEE TIME MANAGEMENT & TIMELINE ── -->
        <div class="time-mgmt-detail">
          <!-- Employee Profile Banner (Top of Right Pane) -->
          <div class="emp-profile-banner">
            <div class="profile-left">
              <div class="profile-avatar">
                {{ selectedEmployee()?.fullName?.charAt(0) || 'E' }}
              </div>
              <div class="profile-texts">
                <div class="profile-name-row">
                  <span class="profile-name">{{ selectedEmployee()?.fullName }}</span>
                </div>
                <div class="profile-meta-row">
                  <span class="meta-label">Role:</span>
                  <span class="meta-val">{{ selectedEmployee()?.jobTitle || selectedEmployee()?.department || 'Executive' }}</span>
                  <span class="meta-divider">•</span>
                  <span class="meta-label">Employee ID:</span>
                  <span class="emp-id-badge">#{{ selectedEmployee()?.employeeCode }}</span>
                  <span class="meta-divider">•</span>
                  <span class="meta-label">Email:</span>
                  <span class="phone-badge">{{ selectedEmployee()?.email || '—' }}</span>
                </div>
              </div>
            </div>

            <div class="profile-actions">
              <button 
                type="button" 
                class="btn btn-outline btn-sm" 
                (click)="exportCsv()" 
                style="display: inline-flex; align-items: center; gap: 6px; font-weight: 600;"
                title="Export Monthly Muster CSV for {{ selectedEmployee()?.fullName }}"
              >
                <span [appIcon]="'download'"></span> Export CSV
              </button>
              <button 
                type="button"
                class="btn btn-outline btn-sm" 
                (click)="viewEmployeeProfile()" 
                style="display: inline-flex; align-items: center; gap: 5px; cursor: pointer; font-weight: 600;"
                title="View full profile for {{ selectedEmployee()?.fullName }}"
              >
                View Details
              </button>
              @if (canBulkEdit()) {
                <button type="button" class="btn btn-outline btn-sm" (click)="showBulk.set(true)" style="font-weight: 600;" title="Change many days or employees at once">
                  Change Many Days
                </button>
              }
              @if (canRecord()) {
                <button type="button" class="btn btn-primary btn-sm" (click)="openQuickPunchModal()" style="display: inline-flex; align-items: center; gap: 6px; font-weight: 600;">
                  + Add Attendance
                </button>
              }
              <button aria-label="Close" 
                type="button" 
                class="detail-close-btn" 
                (click)="tab.set('daily')" 
                title="Close and return to Daily Punch Log"
              >✕</button>
            </div>
          </div>

          <!-- 6 Stat Summary Cards -->
          <div class="six-stats-grid">
            <div class="stat-box">
              <div class="stat-title">Day off</div>
              <div class="stat-num">{{ musterSummary().dayOff }}</div>
            </div>
            <div class="stat-box">
              <div class="stat-title">Late clock-in</div>
              <div class="stat-num" [class.text-warning]="musterSummary().lateIn > 0">{{ musterSummary().lateIn }}</div>
            </div>
            <div class="stat-box">
              <div class="stat-title">Late clock-out</div>
              <div class="stat-num">{{ musterSummary().lateOut }}</div>
            </div>
            <div class="stat-box">
              <div class="stat-title">No clock-out</div>
              <div class="stat-num" [class.text-danger]="musterSummary().noClockOut > 0">{{ musterSummary().noClockOut }}</div>
            </div>
            <div class="stat-box">
              <div class="stat-title">Available leaves</div>
              <div class="stat-num">{{ musterSummary().offTimeQuota }}</div>
            </div>
            <div class="stat-box">
              <div class="stat-title">Absent</div>
              <div class="stat-num" [class.text-danger]="musterSummary().absent > 0">{{ musterSummary().absent }}</div>
            </div>
          </div>

          <!-- ── TIMELINE MAIN WIDGET CARD WITH INTERNAL SCROLLBAR ── -->
          <div class="timeline-widget-card">
            <!-- Widget Header: Month Selector & Controls -->
            <div class="timeline-widget-header">
              <div class="month-nav-cluster">
                <label class="month-heading-wrapper" title="Click to choose a month">
                  <span class="current-month-heading">{{ selectedMonthFormatted() }}</span>
                  <input
                    type="month"
                    class="month-native-picker"
                    [ngModel]="selectedMusterMonth()"
                    (ngModelChange)="onMusterMonthChange($event)"
                  />
                </label>
                <div class="month-arrows">
                  <button type="button" class="m-arrow-btn" (click)="prevMonth()" title="Previous month">‹</button>
                  <button type="button" class="m-arrow-btn" (click)="nextMonth()" title="Next month">›</button>
                </div>
              </div>

              <div class="toolbar-right-cluster">
                <!-- Search box -->
                <div class="search-box-pill">
                  <span class="pill-search-icon">🔍</span>
                  <input 
                    type="text" 
                    appNoAutofill
                    placeholder="Search day..." 
                    [ngModel]="timelineSearch()" 
                    (ngModelChange)="timelineSearch.set($event); musterPage.set(1)"
                  />
                  @if (timelineSearch()) {
                    <button aria-label="Clear" type="button" class="search-clear-mini" (click)="timelineSearch.set(''); musterPage.set(1)" title="Clear search">✕</button>
                  }
                </div>

                <!-- Status select filter -->
                <app-select
                  [pill]="true"
                  width="126px"
                  [options]="timelineStatusOptions"
                  [value]="timelineStatusFilter()"
                  (valueChange)="timelineStatusFilter.set($event); musterPage.set(1)"
                />

                <!-- Quick jump to Today button -->
                <button
                  type="button"
                  class="btn-today-pill"
                  (click)="scrollToToday()"
                  title="Jump to Today's timeline"
                >
                  Today
                </button>

                <!-- View mode toggle (Timeline vs Table) -->
                <div class="view-mode-toggle">
                  <button 
                    type="button"
                    class="toggle-btn" 
                    [class.active]="musterViewMode() === 'timeline'" 
                    (click)="musterViewMode.set('timeline')"
                    title="Gantt Timeline View"
                  >
                    ▤ Timeline
                  </button>
                  <button 
                    type="button"
                    class="toggle-btn" 
                    [class.active]="musterViewMode() === 'table'" 
                    (click)="musterViewMode.set('table')"
                    title="Muster Table View"
                  >
                    ▦ Table
                  </button>
                </div>
              </div>
            </div>

            <!-- Scrollable Widget Body with Dedicated Scrollbar -->
            <div class="timeline-widget-scroll">
              <!-- ── VIEW 1: TIMELINE CARDS (IMAGE 2 STYLE) ── -->
              @if (musterViewMode() === 'timeline') {
                <div class="timeline-cards-list">
                  @for (day of filteredMusterDays(); track day.dateStr) {
                    <div class="day-gantt-card" [class.is-today-card]="day.isToday" [id]="day.isToday ? 'muster-day-today' : null">
                      <div class="gantt-card-header">
                        <div class="gantt-day-name">
                          {{ day.dayLabel }}
                        </div>

                        <div class="gantt-header-right">
                          @if (day.workHoursRaw > 8) {
                            @if (isOvertimeApproved(day.dateStr)) {
                              <span class="ot-badge-approved">✓ Approved</span>
                            } @else {
                              <div class="ot-approval-box">
                                <span class="ot-approval-txt">Overtime approval</span>
                                <button aria-label="Reject" type="button" class="btn-ot-reject" (click)="rejectOvertime(day.dateStr, $event)" title="Reject Overtime">✕</button>
                                <button type="button" class="btn-ot-approve" (click)="approveOvertime(day.dateStr, $event)" title="Approve Overtime">✓ Approve</button>
                              </div>
                            }
                          } @else if (day.status === 'OnLeave') {
                            <span class="badge-requested-off">Requested day off</span>
                          } @else if (day.status === 'Weekend' && !day.inTimeRaw && !day.workHoursRaw) {
                            <span class="badge-weekend-pill">Weekend</span>
                          } @else if (day.status === 'Present') {
                            <span class="badge-present-pill">✓ Present</span>
                          } @else if (day.status === 'HalfDay') {
                            <span class="badge-present-pill" style="background: var(--warning-soft); color: var(--warning-text);">Half Day</span>
                          } @else if (day.status === 'Late') {
                            <span class="badge-present-pill" style="background: var(--warning-soft); color: var(--warning-text);">Late</span>
                          }
                        </div>
                      </div>

                      <!-- Timeline Gantt Bar Track -->
                      <div class="gantt-bar-row">
                        <!-- Left: Clock-in -->
                        <div class="gantt-time-col in-col">
                          <span class="col-lbl">Clock-in</span>
                          <span class="col-val">{{ day.inTime }}</span>
                        </div>

                        <!-- Center: Timeline visualization -->
                        <div class="gantt-track-center">
                          <!-- Scale hours (mathematically mapped to 09:00 - 24:00) -->
                          <div class="gantt-scale-hours">
                            <span style="position: absolute; left: 0%;">09:00</span>
                            <span style="position: absolute; left: 13.33%; transform: translateX(-50%);">11:00</span>
                            <span style="position: absolute; left: 26.67%; transform: translateX(-50%);">13:00</span>
                            <span style="position: absolute; left: 40.00%; transform: translateX(-50%);">15:00</span>
                            <span style="position: absolute; left: 53.33%; transform: translateX(-50%);">17:00</span>
                            <span style="position: absolute; left: 66.67%; transform: translateX(-50%);">19:00</span>
                            <span style="position: absolute; left: 80.00%; transform: translateX(-50%);">21:00</span>
                            <span style="position: absolute; right: 0%;">23:59</span>
                          </div>

                          <!-- The visual bar container -->
                          <div class="gantt-bar-track">
                            @for (seg of day.timelineSegments; track seg.label + seg.leftPercent) {
                              <div 
                                class="gantt-segment" 
                                [class]="'seg-kind-' + seg.type"
                                [style.left.%]="seg.leftPercent"
                                [style.width.%]="seg.widthPercent"
                              >
                                @if (seg.widthPercent >= 8.0) {
                                  <span class="seg-label-txt">{{ seg.label }}</span>
                                } @else if (seg.widthPercent >= 4.0) {
                                  <span class="seg-label-txt">{{ seg.type === 'late' ? 'Late' : (seg.type === 'work' ? 'Work' : seg.label) }}</span>
                                }

                                <!-- Hover Tooltip -->
                                <div class="seg-popup-tooltip">
                                  <div class="tip-heading">{{ seg.label }}</div>
                                  <div class="tip-body">{{ seg.timeRange }} ({{ seg.durationLabel }})</div>
                                </div>
                              </div>
                            }
                          </div>
                        </div>

                        <!-- Right: Clock-out & Duration -->
                        <div class="gantt-time-col out-col">
                          <div class="time-block">
                            <span class="col-lbl">Clock-out</span>
                            <span class="col-val" [class.early-out-alert]="day.isEarlyOut">{{ day.outTime }}</span>
                          </div>
                          <div class="dur-block">
                            <span class="col-lbl">Duration</span>
                            <span class="col-val">{{ day.durationStr }}</span>
                          </div>
                        </div>
                      </div>
                    </div>
                  } @empty {
                    <div style="text-align: center; padding: 40px; background: var(--bg); border: 1px dashed var(--border); border-radius: 12px; color: var(--muted); font-weight: 500;">
                      No attendance records found matching filters for this period.
                    </div>
                  }
                </div>
              }

              <!-- ── VIEW 2: MUSTER TABLE (TABLE MODE) ── -->
              @if (musterViewMode() === 'table') {
                <div class="table-wrap muster-table-wrap">
                  <table class="muster-data-table">
                    <thead>
                      <tr>
                        <th class="pin-1">Employee</th>
                        <th class="pin-2">Date</th>
                        <th>Status</th>
                        <th>Clock In</th>
                        <th>Clock Out</th>
                        <th>Worked</th>
                        <th>Break</th>
                        <th>Extra Time</th>
                        <th>Shift</th>
                        <th style="text-align: center;">Actions</th>
                      </tr>
                    </thead>
                    <tbody>
                      @for (day of paginatedMusterDays(); track day.dateStr) {
                        <tr [class.row-weekend]="day.isWeekend" [class.row-today]="day.isToday">
                          <td class="pin-1 cell-name"><span class="name-text">{{ selectedEmployee()?.fullName || '—' }}</span></td>
                          <td class="pin-2 cell-date">{{ day.dateFormatted }}</td>
                          <td>
                            <span class="day-status-pill" [style.background]="day.dayStatusBg" [style.color]="day.dayStatusColor">{{ day.actionStatus }}</span>
                          </td>
                          <td class="cell-clock-in">
                            @if (day.inTime !== '—') {
                              <span class="time-with-icon">{{ day.inTime }}</span>
                            } @else { <span class="dash">—</span> }
                          </td>
                          <td class="cell-clock-out">
                            @if (day.outTime !== '—') {
                              <span class="time-with-icon" [class.early-out-text]="day.isEarlyOut">{{ day.outTime }}</span>
                            } @else { <span class="dash">—</span> }
                          </td>
                          <td class="cell-total-time" [class.time-short]="day.workHoursRaw > 0 && day.workHoursRaw < 8" [class.time-good]="day.workHoursRaw >= 8">{{ day.productiveHoursStr }}</td>
                          <td>
                            @if (day.breakHoursStr !== '00 H : 00 M') { {{ day.breakHoursStr }} } @else { <span class="dash">—</span> }
                          </td>
                          <td [class.extra-positive]="day.extraTimeStr !== '—'">{{ day.extraTimeStr }}</td>
                          <td>
                            @if (day.shiftName && day.shiftName !== '—') {
                              <span class="shift-name">{{ day.shiftName }}</span>
                            } @else {
                              <span class="dash">—</span>
                            }
                          </td>
                          <td style="text-align: center;">
                            <div class="row-actions-group">
                              <button type="button" class="action-icon-btn" (click)="openDayDetails(day)" title="View punches" aria-label="View punches"><span [appIcon]="'eye'"></span></button>
                              <button type="button" class="action-icon-btn" [hidden]="!canCorrectSelected()" (click)="openRegularizeForDay(day)" title="Correct attendance" aria-label="Correct attendance"><span [appIcon]="'edit'"></span></button>
                            </div>
                          </td>
                        </tr>
                      }
                    </tbody>
                  </table>
                </div>
                <app-table-pagination [total]="filteredMusterDays().length" [page]="musterPage()" (pageChange)="musterPage.set($event)" />
              }
            </div>
          </div>
        </div>
      </div>
    }

    @if (showBulk()) {
      <app-bulk-attendance
        [employees]="employees()"
        [startMonth]="selectedMusterMonth()"
        [startEmployeeId]="selectedMusterEmpId()"
        (closed)="showBulk.set(false)"
        (applied)="reloadAfterBulk()"
      />
    }

    <!-- TAB 3: REGULARIZATION REQUESTS -->
    @if ((canReg() || session.isTeamManager()) && tab() === 'reg') {
      <div class="card">
        <div class="card-header" style="display: flex; justify-content: space-between; align-items: center;">
          <div class="card-title">Regularization Requests</div>
          @if (canReg()) { <button class="btn btn-primary btn-sm" (click)="openRegModal()">+ New Request</button> }
        </div>
        <div class="table-wrap" style="max-height: 460px; overflow-y: auto; overflow-x: auto;">
          <table>
            <thead style="position: sticky; top: 0; z-index: 3; background: var(--surface, #fff);">
              <tr>
                <th>Employee</th>
                <th>Date</th>
                <th>In Time</th>
                <th>Out Time</th>
                <th>Reason</th>
                <th>Status</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (r of corrections.rows(); track r.id) {
                <tr>
                  <td>
                    <div class="table-avatar">
                      <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p); font-weight: 700;">
                        {{ (r.employeeName || r.n || 'E').charAt(0) }}
                      </div>
                      <span style="font-weight: 700; font-size: 13px;">{{ r.employeeName || r.n }}</span>
                    </div>
                  </td>
                  <td style="font-size: 13px; font-weight: 600;">{{ r.date }}</td>
                  <td style="font-size: 13px; font-weight: 700;">{{ r.inTime }}</td>
                  <td style="font-size: 13px; font-weight: 700;">{{ r.outTime }}</td>
                  <td style="font-size: 13px; color: var(--muted);">{{ r.reason }}</td>
                  <td>
                    <span class="badge" [class]="regClass(r.status)">
                      {{ r.status }}
                    </span>
                  </td>
                  <td>
                    @if (r.status === 'Pending' && perms.canDecideFor(r.employeeId)) {
                      <div class="flex gap-1">
                        @if (!session.isOwnRequest(r.employeeId)) {
                          <button class="btn btn-outline btn-xs" style="color: var(--success); border-color: var(--success);" (click)="regAction(r, 'Approved')">Approve</button>
                        } @else {
                          <span class="own-request" style="font-size: 12px; color: var(--muted)">Someone else must approve this</span>
                        }
                        <button class="btn btn-outline btn-xs" style="color: var(--danger); border-color: var(--danger);" (click)="regAction(r, 'Rejected')">Reject</button>
                      </div>
                    } @else {
                      <span style="font-size: 12px; color: var(--muted);">—</span>
                    }
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="7" style="text-align: center; padding: 24px; color: var(--muted);">No regularization requests found.</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <app-table-pagination [total]="corrections.total()" [page]="regPage()" (pageChange)="regPage.set($event)" />
      </div>
    }

    <!-- Modal: Day Punch Details -->
    @if (showDayDetailModal() && selectedDetailDay()) {
      <div class="modal-overlay open" (click)="showDayDetailModal.set(false)">
        <div class="modal" style="max-width: 500px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">Attendance Day Details</div>
            <button class="btn btn-ghost btn-sm" (click)="showDayDetailModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div style="display: flex; align-items: center; gap: 12px; padding: 12px; background: var(--bg); border-radius: 8px; margin-bottom: 16px;">
              <div class="avatar-placeholder avatar-md" style="background: var(--p-soft); color: var(--p); font-weight: 800; font-size: 16px;">
                {{ selectedEmployee()?.fullName?.charAt(0) || 'E' }}
              </div>
              <div>
                <div style="font-weight: 800; font-size: 14px;">{{ selectedEmployee()?.fullName }}</div>
                <div style="font-size: 12px; color: var(--muted);">{{ selectedEmployee()?.employeeCode }} · {{ selectedEmployee()?.department }}</div>
              </div>
            </div>

            <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 12px; font-size: 13px;">
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Date</div>
                <div style="font-weight: 700; margin-top: 3px;">{{ selectedDetailDay()?.dateFormatted }}</div>
              </div>
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Shift &amp; Location</div>
                <div style="font-weight: 700; margin-top: 3px;">{{ selectedDetailDay()?.shiftName }} · {{ selectedDetailDay()?.locationName }}</div>
              </div>
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Clock IN</div>
                <div style="font-weight: 800; color: #16a34a; margin-top: 3px;">{{ selectedDetailDay()?.inTime }}</div>
              </div>
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Clock OUT</div>
                <div style="font-weight: 800; margin-top: 3px;" [class.early-out-text]="selectedDetailDay()?.isEarlyOut">
                  {{ selectedDetailDay()?.outTime }}
                  @if (selectedDetailDay()?.isEarlyOut) { <span style="font-size: 10px; font-weight: 700;">(Early Out)</span> }
                </div>
              </div>
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Total Hours</div>
                <div style="font-weight: 800; color: #0284c7; margin-top: 3px;">{{ selectedDetailDay()?.totalTimeStr }}</div>
              </div>
              <div style="padding: 10px; border: 1px solid var(--border); border-radius: 8px;">
                <div style="font-size: 11px; color: var(--muted); font-weight: 600; text-transform: uppercase;">Productive Hours</div>
                <div style="font-weight: 800; margin-top: 3px;">{{ selectedDetailDay()?.productiveHoursStr }}</div>
              </div>
            </div>
          </div>
          <div class="modal-footer">
            <button class="btn btn-outline" (click)="showDayDetailModal.set(false)">Close</button>
            <button class="btn btn-primary" [hidden]="!canCorrectSelected()" (click)="showDayDetailModal.set(false); openRegularizeForDay(selectedDetailDay()!)">
              ✏️ Regularize This Day
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Regularization Request -->
    @if (showRegModal()) {
      <div class="modal-overlay open" (click)="showRegModal.set(false)">
        <div class="modal" style="max-width: 480px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">{{ canReg() ? 'Update Attendance Timing' : 'Request Attendance Regularization' }}</div>
            <button class="btn btn-ghost btn-sm" (click)="showRegModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group">
              <label class="form-label">Employee <span style="color: var(--danger)">*</span></label>
              <app-select
                width="100%"
                placeholder="Select Employee"
                [options]="employeeDeptOptions()"
                [(ngModel)]="newReg.employeeId"
                (ngModelChange)="onRegEmpChange($event)"
              />
            </div>
            <div class="grid-2" style="gap: 12px;">
              <div class="form-group">
                <label class="form-label">Date <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="date" [(ngModel)]="newReg.date" />
              </div>
              <div class="form-group">
                <label class="form-label">Shift <span style="color: var(--danger)">*</span></label>
                <app-select
                  width="100%"
                  [options]="regShiftModeOptions"
                  [(ngModel)]="newReg.shiftMode"
                  (ngModelChange)="onRegShiftModeChange($event)"
                />
              </div>
            </div>
            <div style="font-size: 11.5px; color: var(--muted); margin: -4px 0 12px 0;">
              {{ activeRegShiftInfo() }}
            </div>
            @if (newReg.shiftMode === 'Weekend') {
              <div style="padding: 10px 12px; border-radius: 8px; border: 1px solid rgba(59, 130, 246, 0.3); background: rgba(59, 130, 246, 0.08); color: var(--text); font-size: 12px; margin-bottom: 14px;">
                Weekend / Day Off selected — Check-In &amp; Check-Out timings will be cleared and this date marked as <strong>Weekend</strong>.
              </div>
            } @else if (newReg.shiftMode === 'Absent') {
              <div style="padding: 10px 12px; border-radius: 8px; border: 1px solid rgba(239, 68, 68, 0.3); background: rgba(239, 68, 68, 0.08); color: var(--text); font-size: 12px; margin-bottom: 14px;">
                Absent selected — Check-In &amp; Check-Out timings will be cleared and this date marked as <strong>Absent</strong>.
              </div>
            } @else {
              <div class="grid-2" style="gap: 12px;">
                <div class="form-group">
                  <label class="form-label">Check-In Time <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="newReg.inTime" />
                </div>
                <div class="form-group">
                  <label class="form-label">Check-Out Time <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="newReg.outTime" />
                </div>
              </div>
            }
            <div class="form-group">
              <label class="form-label">Reason <span style="color: var(--danger)">*</span></label>
              <textarea class="form-control" rows="3" [(ngModel)]="newReg.reason" placeholder="Reason for missed punch or regularization..."></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button class="btn btn-outline" (click)="showRegModal.set(false)">Cancel</button>
            <button class="btn btn-primary" [unchanged]="regUnchanged()" (click)="submitNewReg()">{{ canReg() ? 'Apply Update' : 'Submit Request' }}</button>
          </div>
        </div>
      </div>
    }

    <!-- Modal: Quick Live Punch -->
    @if (showManualModal()) {
      <div class="modal-overlay open" (click)="showManualModal.set(false)">
        <div class="modal" style="max-width: 520px; width: 100%;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div>
              <div style="font-size: 1.15rem; font-weight: 700; color: var(--text, #0f172a);">Add Manual Attendance</div>
              <div style="font-size: 12px; color: var(--muted, #64748b); margin-top: 2px;">Record or update daily attendance for an employee (reason required)</div>
            </div>
            <button class="btn btn-ghost btn-sm" (click)="showManualModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="padding: 18px 24px;">
            <div class="form-group" style="margin-bottom: 14px;">
              <label class="form-label" style="font-size: 13px; font-weight: 600;">Employee <span style="color: var(--danger)">*</span></label>
              <app-select
                width="100%"
                placeholder="Select Employee"
                [options]="employeeDeptOptions()"
                [(ngModel)]="manualForm.employeeId"
              />
            </div>

            <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-bottom: 14px;">
              <div class="form-group" style="margin: 0;">
                <label class="form-label" style="font-size: 13px; font-weight: 600;">Date <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="date" [(ngModel)]="manualForm.date" />
              </div>
              <div class="form-group" style="margin: 0;">
                <label class="form-label" style="font-size: 13px; font-weight: 600;">Status <span style="color: var(--danger)">*</span></label>
                <select class="form-control" [(ngModel)]="manualForm.status">
                  <option value="Present">Present</option>
                  <option value="HalfDay">Half Day</option>
                  <option value="Late">Late</option>
                  <option value="Absent">Absent</option>
                  <option value="Weekend">Week Off</option>
                </select>
              </div>
            </div>

            @if (manualForm.status !== 'Absent' && manualForm.status !== 'Weekend') {
              <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-bottom: 14px;">
                <div class="form-group" style="margin: 0;">
                  <label class="form-label" style="font-size: 13px; font-weight: 600;">Check In <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="manualForm.checkIn" />
                </div>
                <div class="form-group" style="margin: 0;">
                  <label class="form-label" style="font-size: 13px; font-weight: 600;">Check Out <span style="color: var(--danger)">*</span></label>
                  <app-time-picker [(ngModel)]="manualForm.checkOut" />
                </div>
              </div>
            }

            <div class="form-group" style="margin-bottom: 4px;">
              <label class="form-label" style="font-size: 13px; font-weight: 600;">Reason <span style="color: var(--danger)">*</span></label>
              <textarea class="form-control" rows="2" [(ngModel)]="manualForm.reason" placeholder="Enter reason for manual attendance entry..."></textarea>
            </div>
          </div>
          <div class="modal-footer" style="padding: 14px 24px; background: var(--surface-2); border-top: 1px solid var(--border);">
            <button class="btn btn-outline" (click)="showManualModal.set(false)" [disabled]="savingManual()">Cancel</button>
            <button class="btn btn-primary" (click)="submitManualAttendance()" [disabled]="savingManual()">
              @if (savingManual()) {
                Saving...
              } @else {
                Save Attendance
              }
            </button>
          </div>
        </div>
      </div>
    }

    @if (showPunchModal()) {
      <div class="modal-overlay open" (click)="showPunchModal.set(false)">
        <div class="modal" style="max-width: 520px; width: 100%;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div>
              <div style="font-size: 1.15rem; font-weight: 700; color: var(--text, #0f172a);">Record Manual / Live Punch</div>
              <div style="font-size: 12px; color: var(--muted, #64748b); margin-top: 2px;">Log a punch for the current time or specify a past/manual date &amp; time</div>
            </div>
            <button class="btn btn-ghost btn-sm" (click)="showPunchModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="padding: 18px 24px;">
            <div class="form-group" style="margin-bottom: 14px;">
              <label class="form-label" style="font-size: 13px; font-weight: 600;">Employee <span style="color: var(--danger)">*</span></label>
              <app-select
                width="100%"
                placeholder="Select Employee"
                [options]="employeeDeptOptions()"
                [(ngModel)]="punchForm.employeeId"
                (ngModelChange)="updateDefaultPunchTypeForSelected()"
              />
            </div>

            <!-- Employee Live Tracking Summary Card -->
            <div class="emp-tracking-card">
              <!-- Top Row: Status badge & Shift Info -->
              <div class="tracking-top-row">
                <div class="tracking-status-chip" [style.color]="currentEmpTracking().badgeColor" [style.borderColor]="currentEmpTracking().badgeColor + '40'" [style.background]="currentEmpTracking().badgeColor + '12'">
                  <span class="tracking-pulse-dot" [style.background]="currentEmpTracking().badgeColor"></span>
                  {{ currentEmpTracking().badgeText }}
                </div>
                <div class="tracking-shift-pill" title="Shift Schedule">
                  <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/></svg>
                  <span>{{ currentEmpTracking().shiftName }} ({{ currentEmpTracking().shiftTiming }})</span>
                </div>
              </div>

              <!-- 3-Column Metrics Grid -->
              <div class="tracking-metrics-grid">
                <div class="tracking-metric-item">
                  <span class="t-label">First In</span>
                  <span class="t-value">{{ currentEmpTracking().firstCheckIn }}</span>
                </div>
                <div class="tracking-metric-item">
                  <span class="t-label">Total Worked</span>
                  <span class="t-value highlight">{{ currentEmpTracking().workedHours }}</span>
                </div>
                <div class="tracking-metric-item">
                  <span class="t-label">Break Time</span>
                  <span class="t-value">{{ currentEmpTracking().breakTime }}</span>
                </div>
              </div>

              <!-- Bottom Row: Last Punch & Punches Today -->
              <div class="tracking-bottom-row">
                <div class="t-last-punch">
                  <span class="t-sublabel">Last Punch:</span>
                  <span class="t-last-val">{{ currentEmpTracking().lastPunch }}</span>
                </div>
                <div class="t-punch-count">
                  {{ currentEmpTracking().punchesCount }} {{ currentEmpTracking().punchesCount === 1 ? 'punch' : 'punches' }} today
                </div>
              </div>
            </div>

            <div style="display: grid; grid-template-columns: 1fr 1fr auto; gap: 10px; align-items: end; margin-top: 14px; margin-bottom: 4px;">
              <div class="form-group" style="margin: 0;">
                <label class="form-label" style="font-size: 13px; font-weight: 600;">Punch Date <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="date" [(ngModel)]="punchForm.punchDate" />
              </div>
              <div class="form-group" style="margin: 0;">
                <label class="form-label" style="font-size: 13px; font-weight: 600;">Punch Time <span style="color: var(--danger)">*</span></label>
                <app-time-picker [(ngModel)]="punchForm.punchTime" />
              </div>
              <button type="button" class="btn btn-outline btn-sm" (click)="setPunchNow()" style="height: 38px;">
                Use Now
              </button>
            </div>

            <div class="form-group" style="margin-top: 14px; margin-bottom: 14px;">
              <label class="form-label" style="font-size: 13px; font-weight: 600; margin-bottom: 8px; display: block;">Punch Type <span style="color: var(--danger)">*</span></label>
              <div class="punch-type-selector">
                <label class="punch-type-option" [class.selected]="punchForm.punchType === 'ClockIn'">
                  <input type="radio" [(ngModel)]="punchForm.punchType" value="ClockIn" name="punchType" />
                  <span class="punch-type-icon in">
                    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><path d="M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4"/><polyline points="10 17 15 12 10 7"/><line x1="15" y1="12" x2="3" y2="12"/></svg>
                  </span>
                  <span class="punch-type-text">Clock In</span>
                </label>
                <label class="punch-type-option" [class.selected]="punchForm.punchType === 'ClockOut'">
                  <input type="radio" [(ngModel)]="punchForm.punchType" value="ClockOut" name="punchType" />
                  <span class="punch-type-icon out">
                    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5"><path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" y1="12" x2="9" y2="12"/></svg>
                  </span>
                  <span class="punch-type-text">Clock Out</span>
                </label>
                <label class="punch-type-option" [class.selected]="punchForm.punchType === 'BreakIn'">
                  <input type="radio" [(ngModel)]="punchForm.punchType" value="BreakIn" name="punchType" />
                  <span class="punch-type-icon" style="background: var(--warning-soft); color: var(--warning-text); font-size:12px;">☕</span>
                  <span class="punch-type-text">Start Break</span>
                </label>
                <label class="punch-type-option" [class.selected]="punchForm.punchType === 'BreakOut'">
                  <input type="radio" [(ngModel)]="punchForm.punchType" value="BreakOut" name="punchType" />
                  <span class="punch-type-icon" style="background: var(--info-soft); color: var(--info-text); font-size:12px;">⚡</span>
                  <span class="punch-type-text">End Break</span>
                </label>
              </div>
            </div>
            <div class="form-group" style="margin-bottom: 4px;">
              <label class="form-label" style="font-size: 13px; font-weight: 600; margin-bottom: 6px; display: block;">Note / Reason</label>
              <input class="form-control" type="text" [(ngModel)]="punchForm.note" placeholder="Optional punch note or reason..." style="border-radius: 8px; border: 1px solid #cbd5e1; padding: 9px 12px; font-size: 13.5px;" />
            </div>
          </div>
          <div class="modal-footer" style="padding: 14px 24px; background: var(--surface-2); border-top: 1px solid var(--border);">
            <button class="btn btn-outline" (click)="showPunchModal.set(false)" [disabled]="recordingPunch()">Cancel</button>
            <button class="btn btn-primary" (click)="submitQuickPunch()" [disabled]="recordingPunch()">
              @if (recordingPunch()) {
                Recording...
              } @else {
                Record Punch
              }
            </button>
          </div>
        </div>
      </div>
    }

    <style>
      /* The page scrolls when it is taller than the window. Hiding the overflow cut off the tabs, names and menus. */
      :host {
        display: flex;
        flex-direction: column;
        flex: 1 0 auto;
        min-width: 0;
      }

      .daily-punch-widget .card-header {
        padding: 14px 18px;
      }
      .daily-punch-table th,
      .daily-punch-table td {
        padding: 10px 14px;
        vertical-align: middle;
      }

      /* ── Employee Live Tracking Summary Card in Quick Punch Modal ── */
      .emp-tracking-card {
        background: var(--surface-2);
        border: 1px solid var(--border);
        border-radius: 12px;
        padding: 14px 16px;
        margin-bottom: 16px;
        display: flex;
        flex-direction: column;
        gap: 12px;
      }
      .tracking-top-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 10px;
        flex-wrap: wrap;
      }
      .tracking-status-chip {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 4px 10px;
        border-radius: 20px;
        font-size: 11px;
        font-weight: 700;
        border: 1px solid currentColor;
      }
      .tracking-pulse-dot {
        width: 7px;
        height: 7px;
        border-radius: 50%;
        display: inline-block;
      }
      .tracking-shift-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        font-size: 11px;
        color: var(--muted);
        background: var(--surface);
        border: 1px solid var(--border);
        padding: 3px 10px;
        border-radius: 6px;
        font-weight: 500;
      }
      .tracking-metrics-grid {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 10px;
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 10px;
        padding: 10px 14px;
      }
      .tracking-metric-item {
        display: flex;
        flex-direction: column;
        gap: 2px;
      }
      .tracking-metric-item .t-label {
        font-size: 10px;
        font-weight: 600;
        text-transform: uppercase;
        color: var(--muted);
        letter-spacing: 0.04em;
      }
      .tracking-metric-item .t-value {
        font-size: 13px;
        font-weight: 700;
        color: var(--text);
      }
      .tracking-metric-item .t-value.highlight {
        color: var(--p);
      }
      .tracking-bottom-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        font-size: 11px;
        color: var(--muted);
        border-top: 1px dashed var(--border-strong);
        padding-top: 8px;
      }
      .t-last-punch {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .t-sublabel {
        font-weight: 500;
      }
      .t-last-val {
        font-weight: 600;
        color: var(--text-2);
      }
      .t-punch-count {
        background: var(--surface-3);
        color: var(--text-2);
        font-size: 10px;
        font-weight: 700;
        padding: 2px 8px;
        border-radius: 10px;
        white-space: nowrap;
      }

      /* ── Quick Punch Modal Punch Type Selector ── */
      .punch-type-selector {
        display: grid;
        grid-template-columns: repeat(2, 1fr);
        gap: 10px;
      }
      .punch-type-option {
        flex: 1;
        display: flex;
        align-items: center;
        justify-content: center;
        gap: 8px;
        padding: 10px 16px;
        border-radius: 8px;
        border: 1.5px solid var(--border-strong);
        background: var(--surface);
        cursor: pointer;
        font-weight: 600;
        font-size: 13.5px;
        color: var(--text-2);
        transition: all 0.15s ease-in-out;
        user-select: none;
      }
      .punch-type-option:hover {
        border-color: var(--border-strong);
        background: var(--surface-2);
      }
      .punch-type-option.selected {
        border-color: var(--p);
        background: var(--p-soft);
        color: var(--info-text);
        box-shadow: 0 1px 3px rgba(37, 99, 235, 0.12);
      }
      .punch-type-option input[type="radio"] {
        accent-color: var(--p);
        cursor: pointer;
        margin: 0;
      }
      .punch-type-icon {
        display: inline-flex;
        align-items: center;
        justify-content: center;
      }
      .punch-type-icon.in {
        color: #10b981;
      }
      .punch-type-icon.out {
        color: #ef4444;
      }

      .pulse-indicator {
        width: 8px;
        height: 8px;
        background: #16a34a;
        border-radius: 50%;
        display: inline-block;
        box-shadow: 0 0 0 0 rgba(22, 163, 74, 0.7);
        animation: pulseLive 2s infinite;
      }
      @keyframes pulseLive {
        0% { box-shadow: 0 0 0 0 rgba(22, 163, 74, 0.7); }
        70% { box-shadow: 0 0 0 6px rgba(22, 163, 74, 0); }
        100% { box-shadow: 0 0 0 0 rgba(22, 163, 74, 0); }
      }

      /* ── Daily Records Action Button (Fix Image 1 Overlap) ── */
      .btn-view-muster {
        background: var(--info-soft);
        color: var(--p);
        border: 1px solid rgba(59, 130, 246, 0.3);
        font-size: 11px;
        font-weight: 700;
        padding: 5px 12px;
        border-radius: 6px;
        white-space: nowrap;
        display: inline-flex;
        align-items: center;
        justify-content: center;
        gap: 4px;
        cursor: pointer;
        transition: all 0.15s ease;
      }
      .btn-view-muster:hover {
        background: var(--p);
        color: #ffffff;
        border-color: var(--p);
        transform: translateY(-1px);
      }

      /* ── Daily Records Widget & Scrollbar (Fill Viewport without Outer Page Scroll) ── */
      .daily-punch-widget {
        box-shadow: 0 1px 3px rgba(0, 0, 0, 0.05);
      }
      .custom-scroll::-webkit-scrollbar {
        width: 6px;
        height: 6px;
      }
      .custom-scroll::-webkit-scrollbar-track {
        background: var(--surface-3);
        border-radius: 4px;
      }
      .custom-scroll::-webkit-scrollbar-thumb {
        background: var(--border-strong);
        border-radius: 4px;
      }
      .custom-scroll::-webkit-scrollbar-thumb:hover {
        background: var(--muted);
      }

      /* ── Time Management & Muster Split View (Image 2) ── */
      .time-mgmt-layout {
        display: flex;
        gap: 20px;
        align-items: flex-start;
      }

      /* ── Left Sidebar (Attendance & Employee Roster) ── */
      .time-mgmt-sidebar {
        width: 340px;
        flex-shrink: 0;
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 14px;
        padding: 16px;
        box-shadow: 0 2px 8px rgba(0,0,0,0.02);
      }
      .sidebar-header-box {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 14px;
      }
      .sidebar-main-title {
        font-size: 18px;
        font-weight: 800;
        color: var(--text);
      }
      .date-switcher-pill {
        display: inline-flex;
        align-items: center;
        gap: 4px;
        background: var(--bg);
        border: 1px solid var(--border);
        border-radius: 20px;
        padding: 3px 8px;
      }
      .nav-arrow-mini {
        background: none;
        border: none;
        font-size: 14px;
        font-weight: 800;
        color: var(--muted);
        cursor: pointer;
        padding: 0 2px;
        line-height: 1;
      }
      .nav-arrow-mini:hover { color: var(--p); }
      .switcher-date-text {
        font-size: 11px;
        font-weight: 700;
        color: var(--text);
        user-select: none;
      }
      .switcher-date-wrapper {
        position: relative;
        display: inline-flex;
        align-items: center;
        cursor: pointer;
      }
      .pill-date-native {
        position: absolute;
        top: 0;
        left: 0;
        width: 100%;
        height: 100%;
        opacity: 0;
        cursor: pointer;
      }

      /* Present Summary Card */
      .present-summary-card {
        background: var(--bg);
        border: 1px solid var(--border);
        border-radius: 10px;
        padding: 12px;
        margin-bottom: 14px;
      }
      .summary-top {
        display: flex;
        align-items: center;
        gap: 6px;
        font-size: 12px;
        font-weight: 700;
        color: var(--text);
        margin-bottom: 10px;
      }
      .sum-icon { font-size: 13px; }
      .summary-grid-three {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 8px;
      }
      .sum-col { display: flex; flex-direction: column; }
      .sum-lbl {
        font-size: 10px;
        font-weight: 600;
        color: var(--muted);
        white-space: nowrap;
      }
      .sum-val {
        font-size: 18px;
        font-weight: 800;
        color: var(--text);
        margin: 2px 0;
      }
      .sum-diff {
        font-size: 9px;
        font-weight: 600;
        white-space: nowrap;
      }

      /* Sidebar Search */
      .sidebar-search-container {
        position: relative;
        display: flex;
        align-items: center;
        margin-bottom: 14px;
      }
      .search-mini-icon {
        position: absolute;
        left: 10px;
        font-size: 11px;
        color: var(--muted);
        pointer-events: none;
      }
      .sidebar-search-field {
        width: 100%;
        background: var(--bg);
        border: 1px solid var(--border);
        border-radius: 8px;
        font-size: 12px;
        padding: 6px 10px 6px 28px;
        color: var(--text);
        outline: none;
      }

      /* Roster List */
      .roster-header-row {
        display: flex;
        justify-content: space-between;
        font-size: 10px;
        font-weight: 700;
        color: var(--muted);
        text-transform: uppercase;
        letter-spacing: 0.4px;
        margin-bottom: 8px;
        padding: 0 4px;
      }
      .roster-scroll-container {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: calc(100vh - 360px);
        min-height: 280px;
        overflow-y: auto;
        padding-right: 4px;
        scrollbar-width: thin;
        scrollbar-color: var(--muted) var(--surface-3);
      }
      .roster-scroll-container::-webkit-scrollbar {
        width: 6px;
      }
      .roster-scroll-container::-webkit-scrollbar-track {
        background: var(--surface-3);
        border-radius: 4px;
      }
      .roster-scroll-container::-webkit-scrollbar-thumb {
        background: var(--border-strong);
        border-radius: 4px;
      }
      .roster-scroll-container::-webkit-scrollbar-thumb:hover {
        background: var(--muted);
      }
      .roster-item-card {
        display: flex;
        justify-content: space-between;
        align-items: center;
        padding: 8px 10px;
        border-radius: 8px;
        border: 1px solid transparent;
        cursor: pointer;
        transition: all 0.15s ease;
      }
      .roster-item-card:hover {
        background: var(--bg);
      }
      .roster-item-card.active {
        background: var(--success-soft);
        border-color: rgba(16, 185, 129, 0.35);
      }
      .roster-user-left {
        display: flex;
        align-items: center;
        gap: 8px;
        min-width: 0;
        flex: 1;
      }
      .roster-avatar-circle {
        width: 30px;
        height: 30px;
        border-radius: 50%;
        font-size: 12px;
        font-weight: 800;
        display: flex;
        align-items: center;
        justify-content: center;
        flex-shrink: 0;
      }
      .roster-names {
        display: flex;
        flex-direction: column;
        min-width: 0;
      }
      .roster-name-title {
        font-size: 12px;
        font-weight: 700;
        color: var(--text);
        overflow-wrap: anywhere;
      }
      .roster-code-sub {
        font-size: 10px;
        color: var(--muted);
        overflow-wrap: anywhere;
      }
      .roster-clock-right {
        display: flex;
        align-items: center;
        gap: 6px;
        flex-shrink: 0;
        white-space: nowrap;
      }
      .roster-time-tag {
        font-size: 11px;
        font-weight: 700;
        color: var(--text);
        white-space: nowrap;
        display: inline-block;
      }
      .status-indicator-dot {
        width: 8px;
        height: 8px;
        border-radius: 50%;
        display: inline-block;
        flex-shrink: 0;
      }
      .dot-active { background: #22c55e; box-shadow: 0 0 0 2px rgba(34, 197, 94, 0.25); }
      .dot-on-time { background: #16a34a; box-shadow: 0 0 0 2px rgba(22, 163, 74, 0.2); }
      .dot-late { background: #ea580c; box-shadow: 0 0 0 2px rgba(234, 88, 12, 0.2); }
      .dot-absent { background: #94a3b8; }

      /* ── Right Detail Area (Image 2) ── */
      .time-mgmt-detail {
        flex: 1;
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: 12px;
      }

      /* Close Button */
      .detail-close-btn {
        width: 32px;
        height: 32px;
        border-radius: 8px;
        border: 1px solid var(--border);
        background: var(--bg);
        display: inline-flex;
        align-items: center;
        justify-content: center;
        cursor: pointer;
        font-size: 14px;
        font-weight: 700;
        color: var(--muted);
        transition: all 0.15s ease;
      }
      .detail-close-btn:hover {
        background: var(--danger-soft);
        color: var(--danger-text);
        border-color: rgba(239, 68, 68, 0.4);
      }

      /* Employee Profile Banner */
      .emp-profile-banner {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 12px;
        padding: 12px 18px;
        box-shadow: 0 1px 3px rgba(0,0,0,0.02);
      }
      .profile-left {
        min-width: 0;
        display: flex;
        align-items: center;
        gap: 14px;
      }
      .profile-avatar {
        width: 48px;
        height: 48px;
        border-radius: 50%;
        background: var(--p-soft);
        color: var(--info-text);
        font-size: 18px;
        font-weight: 800;
        display: flex;
        align-items: center;
        justify-content: center;
      }
      .profile-texts { min-width: 0; overflow-wrap: anywhere; display: flex; flex-direction: column; gap: 4px; }
      .profile-name {
        font-size: 17px;
        font-weight: 800;
        color: var(--text);
      }
      .profile-meta-row {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 6px;
        font-size: 11px;
      }
      .meta-label { color: var(--muted); font-weight: 500; }
      .meta-val { color: var(--text); font-weight: 700; }
      .meta-divider { color: var(--muted); opacity: 0.6; }
      .emp-id-badge {
        background: var(--surface-3);
        color: var(--text-2);
        font-weight: 700;
        padding: 2px 7px;
        border-radius: 4px;
      }
      .phone-badge {
        background: var(--success-soft);
        color: var(--success-text);
        font-weight: 700;
        padding: 2px 7px;
        border-radius: 4px;
      }
      .profile-actions {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 8px;
      }

      /* 6 Stat Summary Cards Grid (Image 2) */
      .six-stats-grid {
        display: grid;
        grid-template-columns: repeat(6, 1fr);
        gap: 10px;
      }
      .stat-box {
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 10px;
        padding: 10px 12px;
        display: flex;
        flex-direction: column;
        box-shadow: 0 1px 3px rgba(0,0,0,0.02);
      }
      .stat-title {
        font-size: 11px;
        font-weight: 600;
        color: var(--muted);
        white-space: nowrap;
      }
      .stat-num {
        font-size: 19px;
        font-weight: 800;
        color: var(--text);
        margin: 2px 0 1px 0;
      }
      .stat-foot {
        font-size: 10px;
        font-weight: 600;
        white-space: nowrap;
      }

      /* ── Timeline Widget Card with Dedicated Internal Scrollbar ── */
      .timeline-widget-card {
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 12px;
        box-shadow: 0 1px 3px rgba(0, 0, 0, 0.03);
        overflow: hidden;
        display: flex;
        flex-direction: column;
      }
      .timeline-widget-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        padding: 10px 16px;
        background: var(--surface);
        border-bottom: 1px solid var(--border);
      }
      .timeline-widget-scroll {
        max-height: calc(100vh - 330px);
        min-height: 380px;
        overflow-y: auto;
        padding: 12px 16px;
        scrollbar-width: thin;
        scrollbar-color: var(--muted) var(--surface-3);
      }
      .timeline-widget-scroll::-webkit-scrollbar {
        width: 7px;
      }
      .timeline-widget-scroll::-webkit-scrollbar-track {
        background: var(--surface-3);
        border-radius: 6px;
      }
      .timeline-widget-scroll::-webkit-scrollbar-thumb {
        background: var(--border-strong);
        border-radius: 6px;
      }
      .timeline-widget-scroll::-webkit-scrollbar-thumb:hover {
        background: var(--muted);
      }
      .search-clear-mini {
        border: none;
        background: none;
        font-size: 11px;
        color: var(--muted);
        cursor: pointer;
        padding: 0 2px;
        display: inline-flex;
        align-items: center;
      }
      .search-clear-mini:hover { color: var(--text); }

      /* Timeline Toolbar */
      .timeline-toolbar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
      }
      .month-nav-cluster {
        display: flex;
        align-items: center;
        gap: 8px;
      }
      .month-heading-wrapper {
        position: relative;
        display: inline-flex;
        align-items: center;
        cursor: pointer;
      }
      .month-native-picker {
        position: absolute;
        top: 0;
        left: 0;
        width: 100%;
        height: 100%;
        opacity: 0;
        cursor: pointer;
      }
      .current-month-heading {
        font-size: 16px;
        font-weight: 800;
        color: var(--text);
        user-select: none;
      }
      .month-arrows {
        display: inline-flex;
        align-items: center;
        gap: 3px;
        position: relative;
        z-index: 2;
      }
      .m-arrow-btn {
        width: 24px;
        height: 24px;
        border-radius: 6px;
        border: 1px solid var(--border);
        background: var(--surface);
        font-size: 14px;
        font-weight: 800;
        color: var(--muted);
        display: inline-flex;
        align-items: center;
        justify-content: center;
        cursor: pointer;
        position: relative;
        z-index: 2;
      }
      .m-arrow-btn:hover { background: var(--bg); color: var(--text); }

      .toolbar-right-cluster {
        display: flex;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
      }
      .search-box-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 20px;
        padding: 4px 10px;
      }
      .search-box-pill input {
        border: none;
        background: transparent;
        font-size: 12px;
        color: var(--text);
        outline: none;
        width: 110px;
      }
      .pill-search-icon { font-size: 11px; opacity: 0.6; }
      .status-dropdown-pill {
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 20px;
        padding: 4px 10px;
        font-size: 12px;
        font-weight: 600;
        color: var(--text);
        outline: none;
        cursor: pointer;
      }
      .view-mode-toggle {
        display: inline-flex;
        background: var(--bg);
        border: 1px solid var(--border);
        border-radius: 8px;
        padding: 2px;
      }
      .toggle-btn {
        border: none;
        background: transparent;
        font-size: 11px;
        font-weight: 700;
        color: var(--muted);
        padding: 3px 8px;
        border-radius: 6px;
        cursor: pointer;
      }
      .toggle-btn.active {
        background: var(--surface);
        color: var(--text);
        box-shadow: 0 1px 2px rgba(0,0,0,0.06);
      }

      /* ── Gantt Day Cards (Image 2) ── */
      .timeline-cards-list {
        display: flex;
        flex-direction: column;
        gap: 10px;
      }
      .day-gantt-card {
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 12px;
        padding: 14px 18px;
        box-shadow: 0 1px 3px rgba(0,0,0,0.02);
        transition: box-shadow 0.15s ease;
      }
      .day-gantt-card:hover {
        box-shadow: 0 3px 10px rgba(0,0,0,0.04);
      }
      .is-today-card {
        border-color: var(--p);
        background: var(--p-soft);
        box-shadow: 0 0 0 2px rgba(59, 130, 246, 0.2);
      }
      .btn-today-pill {
        display: inline-flex;
        align-items: center;
        gap: 4px;
        padding: 5px 12px;
        background: var(--info-soft);
        color: var(--info-text);
        border: 1px solid rgba(59, 130, 246, 0.35);
        border-radius: 8px;
        font-size: 11px;
        font-weight: 700;
        cursor: pointer;
        transition: all 0.15s ease;
      }
      .btn-today-pill:hover {
        background: var(--p-mid);
        border-color: var(--p);
      }

      .gantt-card-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 10px;
      }
      .gantt-day-name {
        font-size: 14px;
        font-weight: 800;
        color: var(--text);
      }
      .gantt-header-right {
        display: flex;
        align-items: center;
        gap: 8px;
      }

      /* Overtime Approval Controls */
      .ot-approval-box {
        display: inline-flex;
        align-items: center;
        gap: 6px;
      }
      .ot-approval-txt {
        font-size: 11px;
        font-weight: 600;
        color: var(--muted);
      }
      .btn-ot-reject {
        background: none;
        border: 1px solid var(--border-strong);
        color: var(--danger);
        width: 22px;
        height: 22px;
        border-radius: 5px;
        font-size: 11px;
        font-weight: 800;
        display: inline-flex;
        align-items: center;
        justify-content: center;
        cursor: pointer;
      }
      .btn-ot-approve {
        background: var(--p);
        color: #ffffff;
        border: none;
        border-radius: 6px;
        padding: 3px 10px;
        font-size: 11px;
        font-weight: 700;
        cursor: pointer;
        transition: background 0.15s ease;
      }
      .btn-ot-approve:hover { background: var(--p-dark); }
      .ot-badge-approved {
        background: var(--success-soft);
        color: var(--success-text);
        font-size: 11px;
        font-weight: 700;
        padding: 3px 8px;
        border-radius: 6px;
      }
      .badge-requested-off {
        background: var(--warning-soft);
        color: var(--warning-text);
        font-size: 11px;
        font-weight: 700;
        padding: 3px 8px;
        border-radius: 6px;
      }
      .badge-weekend-pill {
        background: var(--info-soft);
        color: var(--info-text);
        font-size: 11px;
        font-weight: 700;
        padding: 3px 8px;
        border-radius: 6px;
      }
      .badge-present-pill {
        background: var(--success-soft);
        color: var(--success-text);
        font-size: 11px;
        font-weight: 700;
        padding: 3px 8px;
        border-radius: 6px;
      }

      /* Gantt Track Row */
      .gantt-bar-row {
        display: flex;
        align-items: center;
        gap: 16px;
      }
      .gantt-time-col {
        display: flex;
        flex-direction: column;
        flex-shrink: 0;
      }
      .in-col {
        width: 85px;
        min-width: 85px;
        flex-shrink: 0;
        display: flex;
        flex-direction: column;
        align-items: flex-start;
        white-space: nowrap;
      }
      .out-col {
        width: 175px;
        min-width: 175px;
        flex-shrink: 0;
        display: flex;
        flex-direction: row;
        justify-content: flex-end;
        align-items: center;
        gap: 16px;
        text-align: right;
      }
      .time-block, .dur-block {
        display: flex;
        flex-direction: column;
        align-items: flex-end;
        white-space: nowrap;
      }
      .time-block {
        min-width: 80px;
      }
      .dur-block {
        min-width: 65px;
      }
      .col-lbl {
        font-size: 10.5px;
        font-weight: 600;
        color: #64748b;
        white-space: nowrap;
        text-transform: capitalize;
        letter-spacing: 0.02em;
        line-height: 1.2;
      }
      .col-val {
        font-size: 13px;
        font-weight: 700;
        color: var(--text);
        white-space: nowrap;
        margin-top: 2px;
        line-height: 1.25;
      }
      .early-out-alert { color: var(--danger) !important; }

      /* Center Visual Track */
      .gantt-track-center {
        flex: 1;
        position: relative;
        min-width: 0;
      }
      .gantt-scale-hours {
        position: relative;
        height: 16px;
        font-size: 9.5px;
        font-weight: 600;
        color: var(--muted);
        margin-bottom: 5px;
        padding: 0;
      }
      .gantt-bar-track {
        position: relative;
        height: 24px;
        background: var(--surface-3);
        border-radius: 6px;
        overflow: visible;
      }
      .gantt-segment {
        position: absolute;
        top: 0;
        height: 100%;
        display: flex;
        align-items: center;
        justify-content: center;
        border-radius: 4px;
        cursor: pointer;
        transition: opacity 0.15s ease;
      }
      .gantt-segment:hover {
        opacity: 0.92;
      }
      .seg-label-txt {
        font-size: 10px;
        font-weight: 700;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
        padding: 0 4px;
      }

      /* Segment Styles matching Image 2 */
      .seg-kind-work {
        background: #2563eb;
        color: #ffffff;
      }
      .seg-kind-break {
        background: #38bdf8;
        color: #082f49;
      }
      .seg-kind-overtime {
        background: #f97316;
        color: #ffffff;
      }
      .seg-kind-late {
        background: #ea580c;
        color: #ffffff;
      }
      .seg-kind-dayoff {
        background: #eab308;
        color: #713f12;
      }
      .seg-kind-absent {
        background: #fca5a5;
        color: #7f1d1d;
      }
      .seg-kind-scheduled {
        background: var(--surface-3);
        color: var(--text-2);
        border: 1px dashed var(--border-strong);
      }

      /* Tooltip Popup on Segment Hover */
      .seg-popup-tooltip {
        position: absolute;
        bottom: 115%;
        left: 50%;
        transform: translateX(-50%);
        background: #1e293b;
        color: #f8fafc;
        border: 1px solid rgba(148, 163, 184, 0.25);
        padding: 6px 10px;
        border-radius: 6px;
        font-size: 11px;
        white-space: nowrap;
        pointer-events: none;
        opacity: 0;
        visibility: hidden;
        transition: opacity 0.15s ease;
        z-index: 30;
        box-shadow: 0 4px 12px rgba(0,0,0,0.22);
      }
      .seg-popup-tooltip::after {
        content: '';
        position: absolute;
        top: 100%;
        left: 50%;
        transform: translateX(-50%);
        border-width: 5px;
        border-style: solid;
        border-color: #1e293b transparent transparent transparent;
      }
      .gantt-segment:hover .seg-popup-tooltip {
        opacity: 1;
        visibility: visible;
      }
      .tip-heading { font-weight: 800; font-size: 11px; }
      .tip-sub { font-size: 10px; opacity: 0.85; margin-top: 2px; }

      /* Table View in Muster Mode */
      .muster-table-card {
        background: var(--surface);
        border: 1px solid var(--border);
        border-radius: 12px;
        overflow: hidden;
        box-shadow: 0 1px 3px rgba(0,0,0,0.02);
      }
      /* Header, employee and date stay in place while the table scrolls. */
      .daily-punch-table,
      .muster-data-table {
        border-collapse: separate;
        border-spacing: 0;
      }
      .daily-punch-table thead th,
      .muster-data-table thead th {
        position: sticky;
        top: 0;
        z-index: 4;
        background: var(--surface-2, var(--surface));
      }
      .pin-1,
      .pin-2 {
        position: sticky;
        z-index: 2;
        background: var(--surface) !important;
      }
      .pin-1 {
        left: 0;
        width: 210px;
        min-width: 210px;
        max-width: 210px;
        white-space: normal !important;
        overflow-wrap: anywhere;
      }
      .pin-2 {
        left: 210px;
        min-width: 116px;
        box-shadow: 1px 0 0 var(--border);
      }
      thead .pin-1,
      thead .pin-2 {
        z-index: 6 !important;
      }
      @media (max-width: 768px) {
        .pin-1 {
          width: 124px;
          min-width: 124px;
          max-width: 124px;
          padding-left: 8px !important;
          padding-right: 6px !important;
        }
        .pin-1 .avatar-placeholder {
          display: none;
        }
        .pin-2 {
          left: 124px;
          min-width: 92px;
          padding-left: 6px !important;
          padding-right: 6px !important;
        }
      }
      .muster-table-wrap {
        overflow: auto;
        max-height: max(320px, calc(100vh - 430px));
      }
      .muster-data-table {
        width: 100%;
        font-size: 13px;
        font-variant-numeric: tabular-nums;
      }
      .muster-data-table th {
        background: var(--bg);
        color: var(--muted);
        font-size: 11px;
        font-weight: 700;
        text-transform: uppercase;
        letter-spacing: 0.4px;
        padding: 13px 14px;
        border-bottom: 1px solid var(--border);
        text-align: left;
        white-space: nowrap;
      }
      .muster-data-table td {
        padding: 8px 14px;
        border-bottom: 1px solid var(--border);
        vertical-align: middle;
        white-space: nowrap;
      }
      .muster-data-table tbody tr:last-child td { border-bottom: none; }
      .muster-data-table .row-weekend td { background: var(--bg) !important; }
      .muster-data-table tbody tr:hover td,
      .muster-data-table .row-today td { background: var(--info-soft) !important; }
      .muster-data-table .row-today .pin-1 { box-shadow: inset 3px 0 0 var(--p); }

      .cell-date { font-weight: 700; color: var(--text); }
      .name-text { color: var(--muted); font-weight: 500; }
      .day-status-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        font-size: 11.5px;
        font-weight: 700;
        padding: 4px 11px;
        border-radius: 999px;
      }
      .day-status-pill::before {
        content: '';
        width: 6px;
        height: 6px;
        border-radius: 50%;
        background: currentColor;
      }
      .status-icon-box {
        width: 22px;
        height: 22px;
        border-radius: 5px;
        display: inline-flex;
        align-items: center;
        justify-content: center;
        font-size: 11px;
        font-weight: 800;
      }
      .status-icon-box.success { background: var(--success-soft); color: var(--success-text); }
      .status-icon-box.danger { background: var(--danger-soft); color: var(--danger-text); }
      .status-icon-box.warn { background: var(--warning-soft); color: var(--warning-text); }
      .status-icon-dash { color: var(--muted); font-weight: 700; }

      .action-select-box {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        background: var(--bg);
        border: 1px solid var(--border);
        border-radius: 6px;
        padding: 2px 8px;
      }
      .action-bullet { width: 6px; height: 6px; border-radius: 50%; }
      .bullet-present { background: #16a34a; }
      .bullet-ongoing { background: #0284c7; box-shadow: 0 0 0 2px rgba(2, 132, 199, 0.2); }
      .bullet-weekend { background: #94a3b8; }
      .bullet-absent { background: #dc2626; }
      .action-dropdown {
        border: none;
        background: transparent;
        font-size: 11px;
        font-weight: 600;
        color: var(--text);
        outline: none;
        cursor: pointer;
      }

      .time-with-icon { display: inline-flex; align-items: center; gap: 5px; font-weight: 700; }
      .early-out-text { color: #dc2626 !important; font-weight: 800; }
      .cell-total-time { font-weight: 700; }
      .time-short { color: #0284c7; }
      .time-good { color: var(--text); }
      .extra-positive { color: #16a34a; font-weight: 700; }
      .shift-name { color: var(--text); font-weight: 500; }
      .row-actions-group { display: inline-flex; gap: 6px; align-items: center; }
      .action-icon-btn {
        display: inline-grid;
        place-items: center;
        width: 28px;
        height: 28px;
        background: var(--surface);
        color: var(--muted);
        border: 1px solid var(--border);
        border-radius: 8px;
        cursor: pointer;
        transition: color 0.15s ease, border-color 0.15s ease;
      }
      .action-icon-btn:hover { color: var(--p); border-color: var(--p); }
      .dash { color: var(--muted); }

      .daily-punch-widget {
        display: flex;
        flex-direction: column;
        margin-bottom: 20px;
        min-height: 480px;
        overflow: visible;
      }
      .daily-punch-table-wrap {
        width: 100%;
        overflow-x: auto !important;
        overflow-y: auto !important;
        -webkit-overflow-scrolling: touch !important;
        min-height: 380px;
        max-height: max(380px, calc(100vh - 420px));
        flex: 1;
        scrollbar-width: thin;
        scrollbar-color: var(--p) rgba(0, 0, 0, 0.08);
      }
      .daily-punch-table-wrap::-webkit-scrollbar {
        height: 7px;
        width: 7px;
        display: block;
      }
      .daily-punch-table-wrap::-webkit-scrollbar-track {
        background: rgba(0, 0, 0, 0.05);
        border-radius: 4px;
      }
      .daily-punch-table-wrap::-webkit-scrollbar-thumb {
        background: var(--p);
        border-radius: 4px;
      }
      .mobile-scroll-hint {
        display: none;
      }

      /* Responsive rules */
      @media (max-width: 1024px) {
        .time-mgmt-layout {
          flex-direction: column;
        }
        .time-mgmt-sidebar,
        .time-mgmt-detail {
          width: 100%;
        }
        .six-stats-grid {
          grid-template-columns: repeat(3, 1fr);
        }
      }
      @media (max-width: 768px) {
        .attendance-kpis-grid {
          display: grid !important;
          grid-template-columns: repeat(2, 1fr) !important;
          gap: 8px !important;
          margin-bottom: 12px !important;
        }
        .attendance-kpis-grid .kpi-card {
          padding: 8px 10px !important;
          border-radius: 8px !important;
        }
        .attendance-kpis-grid .kpi-icon {
          width: 28px !important;
          height: 28px !important;
          margin-bottom: 4px !important;
        }
        .attendance-kpis-grid .kpi-value {
          font-size: 1.15rem !important;
        }
        .attendance-kpis-grid .kpi-label {
          font-size: 11px !important;
        }
        .daily-punch-widget {
          min-height: 450px !important;
          height: auto !important;
          overflow: visible !important;
        }
        .daily-punch-table-wrap {
          min-height: 380px !important;
          max-height: calc(100vh - 200px) !important;
          overflow-y: auto !important;
          overflow-x: auto !important;
        }
        .daily-punch-table {
          min-width: 960px !important;
        }
        .mobile-scroll-hint {
          display: flex !important;
          align-items: center;
          gap: 6px;
          font-size: 11px;
          color: var(--p);
          background: rgba(37, 99, 235, 0.07);
          padding: 6px 12px;
          border-radius: 6px;
          font-weight: 600;
        }
      }
      @media (max-width: 640px) {
        .six-stats-grid {
          grid-template-columns: repeat(2, 1fr);
        }
      }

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
    </style>
  `
})
export class AttendanceComponent implements OnInit, AfterViewInit, OnDestroy {
  @ViewChild('searchInput') set searchInputSetter(ref: ElementRef<HTMLInputElement> | undefined) {
    this.searchInputRef = ref;
    if (ref?.nativeElement && !this.searchKeyword()) {
      ref.nativeElement.value = '';
      setTimeout(() => {
        if (ref?.nativeElement && !this.searchKeyword()) {
          ref.nativeElement.value = '';
        }
      }, 50);
      setTimeout(() => {
        if (ref?.nativeElement && !this.searchKeyword()) {
          ref.nativeElement.value = '';
        }
      }, 250);
    }
  }
  searchInputRef?: ElementRef<HTMLInputElement>;

  protected readonly ui = inject(UiService);
  protected readonly toast = inject(ToastService);
  protected readonly perms = inject(PermissionService);
  protected readonly session = inject(SessionService);
  private readonly api = inject(ApiService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  protected readonly tab = signal<'daily' | 'muster' | 'reg'>('daily');
  protected readonly canReg = signal(this.session.activeRole() !== 'Employee');

  // Reactive signals for instant search & filtering
  protected readonly searchKeyword = signal('');
  protected readonly filterStatus = signal('');
  protected readonly filterDate = signal<string>(new Date().toISOString().slice(0, 10));

  // Time Management split-view & muster signals
  protected readonly selectedMusterEmpId = signal<string>('');
  protected readonly selectedMusterMonth = signal<string>(new Date().toISOString().slice(0, 7));
  protected musterViewMode = signal<'timeline' | 'table'>('timeline');
  protected sidebarSearch = signal('');
  protected timelineSearch = signal('');
  protected timelineStatusFilter = signal('');
  protected approvedOvertimes = signal<Set<string>>(new Set());

  protected readonly employees = signal<EmployeeListItem[]>([]);
  protected readonly shiftTemplates = signal<ShiftTemplateDto[]>([]);
  protected readonly regShiftModeOptions: SelectOption[] = [
    { v: 'FullDay', l: 'Full Day (Shift Timing)' },
    { v: 'HalfDay', l: 'Half Day' },
    { v: 'Present', l: 'Present' },
    { v: 'Absent', l: 'Absent' },
    { v: 'Weekend', l: 'Weekend (Day Off)' },
  ];
  protected readonly employeeDeptOptions = computed<SelectOption[]>(() =>
    this.employees().map((e) => ({ v: e.id, l: `${e.fullName} (${e.department})` })),
  );
  protected readonly dailyStatusOptions: SelectOption[] = [
    { v: '', l: 'All Statuses' },
    { v: 'Present', l: 'Present' },
    { v: 'Late', l: 'Late' },
    { v: 'HalfDay', l: 'Half Day' },
    { v: 'Absent', l: 'Absent' },
    { v: 'OnLeave', l: 'On Leave' },
  ];
  protected readonly timelineStatusOptions: SelectOption[] = [
    { v: '', l: 'All Status' },
    { v: 'present', l: 'Present' },
    { v: 'late', l: 'Late' },
    { v: 'dayoff', l: 'Day Off' },
    { v: 'overtime', l: 'Overtime' },
    { v: 'absent', l: 'Absent' },
  ];
  protected readonly dailyRows = signal<DynamicAttendanceRow[]>([]);
  protected readonly musterDays = signal<MusterDay[]>([]);
  protected readonly showRegModal = signal(false);
  protected readonly showBulk = signal(false);
  protected readonly showPunchModal = signal(false);
  protected readonly showManualModal = signal(false);
  protected readonly savingManual = signal(false);
  protected readonly showDayDetailModal = signal(false);
  protected readonly selectedDetailDay = signal<MusterDay | null>(null);
  protected readonly recordingPunch = signal(false);
  protected readonly currentEmpTracking = signal<{
    badgeText: string;
    badgeColor: string;
    shiftName: string;
    shiftTiming: string;
    firstCheckIn: string;
    workedHours: string;
    breakTime: string;
    lastPunch: string;
    punchesCount: number;
    canClockIn: boolean;
    canClockOut: boolean;
    loading: boolean;
  }>({
    badgeText: 'Not Clocked In',
    badgeColor: '#64748b',
    shiftName: 'General Shift',
    shiftTiming: '09:00 AM – 06:00 PM',
    firstCheckIn: '—',
    workedHours: '00h 00m',
    breakTime: '00m',
    lastPunch: '—',
    punchesCount: 0,
    canClockIn: true,
    canClockOut: true,
    loading: false,
  });
  protected readonly currentEmpPunchState = this.currentEmpTracking;

  private pollInterval: any = null;

  protected newReg = {
    employeeId: '',
    employeeName: '',
    date: new Date().toISOString().slice(0, 10),
    shiftMode: 'FullDay' as 'FullDay' | 'HalfDay' | 'Present' | 'Absent' | 'Weekend',
    inTime: '09:00',
    outTime: '18:00',
    reason: '',
  };

  protected punchForm = {
    employeeId: '',
    punchType: 'ClockIn',
    punchDate: new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date()),
    punchTime: '',
    note: '',
  };

  protected manualForm = {
    employeeId: '',
    date: new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date()),
    checkIn: '09:00',
    checkOut: '18:00',
    status: 'Present',
    reason: '',
  };

  protected readonly kpis = signal([
    { l: 'Present Today', v: '0', c: 'var(--success)' },
    { l: 'Absent', v: '0', c: 'var(--danger)' },
    { l: 'Late Arrivals', v: '0', c: 'var(--warning)' },
    { l: 'On Leave', v: '0', c: 'var(--p)' },
  ]);

  protected readonly dailyPage = signal(1);
  protected readonly musterPage = signal(1);
  protected readonly regPage = signal(1);
  protected readonly pendingCount = signal(0);

  // Selected Employee object computed
  protected readonly selectedEmployee = computed(() => {
    const id = this.selectedMusterEmpId();
    return this.employees().find((e) => e.id === id) || this.employees()[0] || null;
  });

  protected readonly currentEmployeeIndex = computed(() => {
    const empList = this.employees();
    const id = this.selectedMusterEmpId();
    const idx = empList.findIndex((e) => e.id === id);
    return idx >= 0 ? idx : 0;
  });

  protected viewEmployeeProfile(): void {
    const emp = this.selectedEmployee();
    if (emp?.id) {
      this.router.navigate(['/employee-profile'], { queryParams: { id: emp.id } });
    } else {
      this.router.navigate(['/employee-profile']);
    }
  }

  // Filtered sidebar roster items
  private readonly foundSidebarEmployees = serverSearch(
    this.sidebarSearch,
    (search) => this.api.employees({ search, page: 1, pageSize: 500 }).pipe(map((res) => res.items)),
  );
  protected readonly filteredSidebarEmployees = computed(() => this.foundSidebarEmployees() ?? this.employees());

  // Sidebar Present Summary counts
  protected readonly onTimeCount = computed(() => {
    return this.dailyRows().filter(
      (r) => r.status === 'Present' && r.checkIn && r.checkIn !== '—' && !this.isLateCheckIn(r.checkIn)
    ).length;
  });

  protected readonly lateInCount = computed(() => {
    return this.dailyRows().filter(
      (r) => r.status === 'Late' || (r.checkIn && this.isLateCheckIn(r.checkIn))
    ).length;
  });

  protected readonly earlyOutCount = computed(() => {
    return this.dailyRows().filter(
      (r) => r.checkOut && r.checkOut !== '—' && this.isEarlyCheckOut(r.checkOut)
    ).length;
  });

  protected readonly filterDateFormatted = computed(() => {
    const cur = this.filterDate();
    if (!cur) return '';
    const [y, m, d] = cur.split('-').map(Number);
    const dateObj = new Date(y, m - 1, d);
    return dateObj.toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' });
  });

  protected readonly selectedMonthFormatted = computed(() => {
    const parts = this.selectedMusterMonth().split('-');
    const y = parseInt(parts[0], 10) || new Date().getFullYear();
    const m = parseInt(parts[1], 10) || new Date().getMonth() + 1;
    const d = new Date(y, m - 1, 1);
    return d.toLocaleDateString('en-US', { month: 'long', year: 'numeric' });
  });

  // 6 Stats Summary for Selected Employee Month
  protected readonly musterSummary = computed(() => {
    const days = this.musterDays();
    let dayOffCount = 0;
    let lateInCount = 0;
    let lateOutCount = 0;
    let noClockOutCount = 0;
    let absentCount = 0;

    for (const d of days) {
      if ((d.isWeekend || d.status === 'OnLeave') && !d.inTimeRaw && !d.workHoursRaw && d.status !== 'Present' && d.status !== 'Late') {
        dayOffCount++;
      }
      if (d.isLateIn) lateInCount++;
      if (d.workHoursRaw > 8 || (d.outTime && d.outTime !== '—' && this.isLateCheckOut(d.outTimeRaw))) {
        lateOutCount++;
      }
      if (d.inTime !== '—' && (d.outTime === '—' || !d.outTime)) {
        noClockOutCount++;
      }
      if (d.status === 'Absent') {
        absentCount++;
      }
    }

    return {
      dayOff: dayOffCount,
      lateIn: lateInCount,
      lateOut: lateOutCount,
      noClockOut: noClockOutCount,
      offTimeQuota: 14,
      absent: absentCount,
    };
  });

  // Filtered Muster Days for Timeline
  private readonly foundMusterDates = serverSearch(
    this.timelineSearch,
    (search) => {
      const [year, month] = this.selectedMusterMonth().split('-').map(Number);
      return this.api.muster(this.selectedMusterEmpId(), year, month, search).pipe(map((days) => days.map((d) => d.date)));
    },
    this.musterDays,
  );
  protected readonly filteredMusterDays = computed(() => {
    const found = this.foundMusterDates();
    const st = this.timelineStatusFilter().toLowerCase().trim();
    const days = this.musterDays();
    const todayStr = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());
    const curMonthStr = todayStr.slice(0, 7);
    const isCurrentMonth = this.selectedMusterMonth() === curMonthStr;

    return days.filter((d) => {
      // In current month, only show past dates and today (hide future dates)
      if (isCurrentMonth && d.dateStr > todayStr) {
        return false;
      }

      const matchQ = !found || found.includes(d.dateStr);

      let matchSt = true;
      if (st === 'present') matchSt = d.status === 'Present';
      else if (st === 'late') matchSt = d.status === 'Late' || d.isLateIn;
      else if (st === 'absent') matchSt = d.status === 'Absent';
      else if (st === 'dayoff') matchSt = (d.isWeekend || d.status === 'OnLeave') && !d.inTimeRaw && !d.workHoursRaw;
      else if (st === 'overtime') matchSt = d.workHoursRaw > 8;

      return matchQ && matchSt;
    });
  });

  /** The daily punch log. Search, status filter and paging happen on the server. */
  protected readonly daily = serverPage({
    page: this.dailyPage,
    active: computed(() => this.tab() === 'daily'),
    query: computed(() => ({ date: this.filterDate(), search: this.searchKeyword().trim(), status: this.filterStatus() })),
    fetch: (query, page, pageSize) =>
      this.api.attendanceDaily({ ...query, page, pageSize }).pipe(
        tap((res) => this.showDayCounts(res)),
        map((res) => ({ items: res.items.map((p) => this.toDailyRow(p, query.date)), total: res.total })),
      ),
  });

  protected readonly paginatedMusterDays = computed(() => paginateSlice(this.filteredMusterDays(), this.musterPage()));

  /** Correction requests, newest first. Loaded only while that tab is open. */
  protected readonly corrections = serverPage({
    page: this.regPage,
    active: computed(() => this.tab() === 'reg'),
    query: signal({}),
    fetch: (_query, page, pageSize) =>
      this.api.page<Regularization>('/attendance/regularizations', { page, pageSize }).pipe(
        map((res) => ({ items: res.items.map((r) => ({ ...r, employeeName: r.employeeName || '—' })), total: res.total })),
      ),
  });

  /** The other tabs need today's status of everyone in the side list, so they load the whole day. */
  private readonly loadDayForSideList = effect(() => {
    if (this.tab() === 'daily') return;
    this.filterDate();
    untracked(() => this.loadDayOverview());
  });

  protected onFilterStatusChange(st: string): void {
    this.filterStatus.set(st || '');
    this.dailyPage.set(1);
  }

  ngOnInit(): void {
    this.searchKeyword.set('');
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
    this.route.queryParams.subscribe((params) => {
      if (params['tab'] === 'muster') {
        this.tab.set('muster');
        if (params['month']) {
          this.selectedMusterMonth.set(params['month']);
        }
        if (params['employeeId']) {
          this.selectedMusterEmpId.set(params['employeeId']);
        }
        if (this.selectedMusterEmpId()) {
          this.generateMuster();
        }
      } else if (params['tab'] === 'reg') {
        this.tab.set('reg');
      } else if (params['tab'] === 'daily') {
        this.tab.set('daily');
      }
    });

    this.loadEmployees();
    this.loadShiftTemplates();
    this.loadPendingCount();
    this.startLivePolling();
  }

  ngAfterViewInit(): void {
    const wipeAutofill = () => {
      if (this.searchInputRef?.nativeElement && !this.searchKeyword()) {
        this.searchInputRef.nativeElement.value = '';
      }
    };
    setTimeout(wipeAutofill, 50);
    setTimeout(wipeAutofill, 150);
    setTimeout(wipeAutofill, 300);
    setTimeout(wipeAutofill, 600);
    setTimeout(wipeAutofill, 1200);
  }

  ngOnDestroy(): void {
    this.stopLivePolling();
  }

  private startLivePolling(): void {
    this.pollInterval = setInterval(() => {
      if (document.hidden) return;
      const todayStr = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());
      if (this.tab() === 'daily' && this.filterDate() === todayStr) {
        this.loadDailyAttendance(true);
      }
      if (this.selectedMusterEmpId() && this.musterDays().length > 0) {
        this.generateMuster();
      }
    }, 10000);
  }

  private stopLivePolling(): void {
    if (this.pollInterval) {
      clearInterval(this.pollInterval);
      this.pollInterval = null;
    }
  }

  protected onSearchInput(val: string): void {
    this.searchKeyword.set(val || '');
    this.dailyPage.set(1);
  }

  protected onSearchChange(val: string): void {
    this.searchKeyword.set(val || '');
    this.dailyPage.set(1);
  }

  protected clearSearch(): void {
    this.searchKeyword.set('');
    this.dailyPage.set(1);
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
  }

  protected clearFilters(): void {
    this.searchKeyword.set('');
    this.filterStatus.set('');
    this.dailyPage.set(1);
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
  }

  protected refreshDailyAttendance(): void {
    this.loadDailyAttendance(false);
    this.toast.show('Attendance records refreshed');
  }

  private loadEmployees(): void {
    this.api.employees({ page: 1, pageSize: 500 }).subscribe({
      next: (res) => {
        this.employees.set(res.items);
        const requestedId = this.selectedMusterEmpId();
        if (requestedId) {
          const matched = res.items.find((e) => e.id === requestedId || e.employeeCode === requestedId);
          if (matched && matched.id !== requestedId) {
            this.selectedMusterEmpId.set(matched.id);
          }
          this.generateMuster();
        } else if (res.items.length > 0) {
          this.selectedMusterEmpId.set(res.items[0].id);
          this.newReg.employeeId = res.items[0].id;
          this.newReg.employeeName = res.items[0].fullName;
          this.punchForm.employeeId = res.items[0].id;
          this.generateMuster();
        }
      },
      error: () => {},
    });
  }

  protected loadDailyAttendance(silent: boolean = false): void {
    if (this.tab() === 'daily') this.daily.reload(silent);
    else this.loadDayOverview(silent);
  }

  private showDayCounts(day: { presentCount: number; absentCount: number; lateCount: number; onLeaveCount: number }): void {
    this.kpis.set([
      { l: 'Present Today', v: `${day.presentCount}`, c: 'var(--success)' },
      { l: 'Absent', v: `${day.absentCount}`, c: 'var(--danger)' },
      { l: 'Late Arrivals', v: `${day.lateCount}`, c: 'var(--warning)' },
      { l: 'On Leave', v: `${day.onLeaveCount}`, c: 'var(--p)' },
    ]);
  }

  private loadDayOverview(silent: boolean = false): void {
    const curDate = this.filterDate();
    this.api.todayAttendanceOverview(curDate).subscribe({
      next: (res: TodayAttendanceOverview) => {
        if (res) {
          this.showDayCounts(res);
          const rows = [...(res.present || []), ...(res.onLeave || []), ...(res.absent || [])].map((p) => this.toDailyRow(p, curDate));
          this.dailyRows.set(rows);
        } else {
          this.dailyRows.set([]);
        }
      },
      error: () => {
        if (!silent) {
          this.dailyRows.set([]);
        }
      },
    });
  }

  protected onFilterDateChange(newDate?: string): void {
    if (newDate) {
      this.filterDate.set(newDate);
    }
    this.dailyPage.set(1);
  }

  protected openMusterTab(): void {
    this.tab.set('muster');
    this.musterPage.set(1);
    if (!this.selectedMusterEmpId() && this.employees().length > 0) {
      this.selectedMusterEmpId.set(this.employees()[0].id);
    }
    this.generateMuster();
  }

  protected viewEmployeeMuster(employeeId: string): void {
    this.selectedMusterEmpId.set(employeeId);
    this.tab.set('muster');
    this.musterPage.set(1);
    this.generateMuster();
  }

  protected selectEmployeeFromSidebar(id: string): void {
    this.selectedMusterEmpId.set(id);
    this.musterPage.set(1);
    const emp = this.selectedEmployee();
    if (emp) {
      this.newReg.employeeId = emp.id;
      this.newReg.employeeName = emp.fullName;
      this.punchForm.employeeId = emp.id;
    }
    this.generateMuster();
    setTimeout(() => {
      const rosterEl = document.getElementById('roster-emp-' + id);
      if (rosterEl) {
        this.scrollInside(rosterEl, '.roster-scroll-container', 'smooth');
      }
    }, 60);
  }

  protected prevEmployee(): void {
    const list = this.employees();
    if (list.length === 0) return;
    let idx = this.currentEmployeeIndex() - 1;
    if (idx < 0) idx = list.length - 1;
    this.selectEmployeeFromSidebar(list[idx].id);
  }

  protected nextEmployee(): void {
    const list = this.employees();
    if (list.length === 0) return;
    let idx = this.currentEmployeeIndex() + 1;
    if (idx >= list.length) idx = 0;
    this.selectEmployeeFromSidebar(list[idx].id);
  }

  protected prevDay(): void {
    const cur = this.filterDate();
    const [y, m, d] = cur.split('-').map(Number);
    const dateObj = new Date(y, m - 1, d);
    dateObj.setDate(dateObj.getDate() - 1);
    const newY = dateObj.getFullYear();
    const newM = String(dateObj.getMonth() + 1).padStart(2, '0');
    const newD = String(dateObj.getDate()).padStart(2, '0');
    this.filterDate.set(`${newY}-${newM}-${newD}`);
  }

  protected nextDay(): void {
    const cur = this.filterDate();
    const [y, m, d] = cur.split('-').map(Number);
    const dateObj = new Date(y, m - 1, d);
    dateObj.setDate(dateObj.getDate() + 1);
    const newY = dateObj.getFullYear();
    const newM = String(dateObj.getMonth() + 1).padStart(2, '0');
    const newD = String(dateObj.getDate()).padStart(2, '0');
    this.filterDate.set(`${newY}-${newM}-${newD}`);
  }

  protected prevMonth(): void {
    const parts = this.selectedMusterMonth().split('-');
    let y = parseInt(parts[0], 10) || new Date().getFullYear();
    let m = parseInt(parts[1], 10) || new Date().getMonth() + 1;
    m--;
    if (m < 1) {
      m = 12;
      y--;
    }
    const newMonthStr = `${y}-${String(m).padStart(2, '0')}`;
    this.selectedMusterMonth.set(newMonthStr);
    this.generateMuster();
  }

  protected nextMonth(): void {
    const parts = this.selectedMusterMonth().split('-');
    let y = parseInt(parts[0], 10) || new Date().getFullYear();
    let m = parseInt(parts[1], 10) || new Date().getMonth() + 1;
    m++;
    if (m > 12) {
      m = 1;
      y++;
    }
    const newMonthStr = `${y}-${String(m).padStart(2, '0')}`;
    this.selectedMusterMonth.set(newMonthStr);
    this.generateMuster();
  }

  protected onMusterMonthChange(val: string): void {
    if (val) {
      this.selectedMusterMonth.set(val);
      this.musterPage.set(1);
      this.generateMuster();
    }
  }

  protected scrollToToday(smooth: boolean = true): void {
    const todayEl = document.getElementById('muster-day-today');
    if (todayEl) {
      this.scrollInside(todayEl, '.timeline-widget-scroll', smooth ? 'smooth' : 'auto');
    }
  }

  /** Scrolls only the list the item is in. scrollIntoView also moved the page and hid the tabs and the name. */
  private scrollInside(item: HTMLElement, listSelector: string, behavior: ScrollBehavior): void {
    const list = item.closest(listSelector);
    if (!list) return;
    const box = list.getBoundingClientRect();
    const own = item.getBoundingClientRect();
    if (own.top >= box.top && own.bottom <= box.bottom) return;
    list.scrollBy({ top: own.top - box.top - (box.height - own.height) / 2, behavior });
  }

  protected getEmpTodayCheckIn(employeeId: string): string {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    return row?.checkIn && row.checkIn !== '—' ? row.checkIn : '—';
  }

  protected isEmpOnTime(employeeId: string): boolean {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    return !!(row && row.status === 'Present' && row.checkIn && row.checkIn !== '—' && !this.isLateCheckIn(row.checkIn));
  }

  protected isEmpLate(employeeId: string): boolean {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    return !!(row && (row.status === 'Late' || (row.checkIn && this.isLateCheckIn(row.checkIn))));
  }

  protected isEmpPresent(employeeId: string): boolean {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    return !!(row && (row.status === 'Present' || row.status === 'Late'));
  }

  protected isEmpActive(employeeId: string): boolean {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    if (!row) return false;
    const hasIn = !!(row.checkIn && row.checkIn !== '—');
    const hasOut = !!(row.checkOut && row.checkOut !== '—');
    return hasIn && !hasOut;
  }

  protected getEmpStatusTooltip(employeeId: string): string {
    const row = this.dailyRows().find((r) => r.id === employeeId);
    if (!row || !row.checkIn || row.checkIn === '—') return 'Offline / Not Checked In';
    if (!row.checkOut || row.checkOut === '—') {
      const lateStr = this.isLateCheckIn(row.checkIn) ? ' (Late Arrival)' : '';
      return `Active • Clocked In at ${row.checkIn}${lateStr}`;
    }
    return `Clocked Out at ${row.checkOut}`;
  }

  protected isOvertimeApproved(dateStr: string): boolean {
    return this.approvedOvertimes().has(dateStr);
  }

  protected approveOvertime(dateStr: string, event?: Event): void {
    event?.stopPropagation();
    this.approvedOvertimes.update((set) => {
      const next = new Set(set);
      next.add(dateStr);
      return next;
    });
    this.toast.show(`Overtime approved for ${dateStr}!`);
  }

  protected rejectOvertime(dateStr: string, event?: Event): void {
    event?.stopPropagation();
    this.approvedOvertimes.update((set) => {
      const next = new Set(set);
      next.delete(dateStr);
      return next;
    });
    this.toast.show(`Overtime rejected for ${dateStr}.`, 'warning');
  }

  protected generateMuster(): void {
    const empId = this.selectedMusterEmpId();
    if (!empId) return;

    const parts = this.selectedMusterMonth().split('-');
    const year = parseInt(parts[0], 10) || new Date().getFullYear();
    const month = parseInt(parts[1], 10) || new Date().getMonth() + 1;
    const emp = this.selectedEmployee();
    const todayStr = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());

    this.api.muster(empId, year, month).subscribe({
      next: (data: MonthlyMusterDay[]) => {
        const mapped: MusterDay[] = (data || []).map((d) => {
          const dateObj = new Date(d.date + 'T00:00:00');
          const dayNum = dateObj.getDate();
          const dayOfWeek = dateObj.toLocaleDateString('en-US', { weekday: 'short' });
          const dayLabel = d.date === todayStr ? 'Today' : `${dateObj.toLocaleDateString('en-US', { weekday: 'long' })}, ${dayNum}`;
          const dateFormatted = `${dayOfWeek} ${String(dayNum).padStart(2, '0')} ${dateObj.toLocaleDateString('en-US', { month: 'short' })}, ${dateObj.getFullYear()}`;
          const isWeekendDay = d.isWeekOff ?? (dateObj.getDay() === 0);
          const hasWorkActivity = !!(
            d.checkIn ||
            (d.punches && d.punches.length > 0) ||
            (d.workHours && d.workHours > 0) ||
            d.status === 'Present' ||
            d.status === 'Late' ||
            d.status === 'HalfDay'
          );
          const isWeekend = (d.status === 'Weekend' || isWeekendDay) && !hasWorkActivity;
          const isToday = d.date === todayStr;
          const isFuture = d.date > todayStr;

          const inTime12 = this.formatTime12(d.checkIn);
          const outTime12 = this.formatTime12(d.checkOut);

          const workHours = d.workHours || 0;
          // A half day starts later or ends earlier by nature, so it is neither late nor an early exit.
          const isHalfDay = d.status === 'HalfDay';
          const isLateIn = !isHalfDay && !!(d.checkIn && this.isLateCheckIn(d.checkIn));
          const isEarlyOut = !isHalfDay && !!(d.checkOut && this.isEarlyCheckOut(d.checkOut));

          let dayStatusBadge: 'FD' | 'HD' | 'WK' | 'AB' | 'LV' | 'HL' | 'OD' | '—' = 'FD';
          let dayStatusColor = 'var(--success-text)';
          let dayStatusBg = 'var(--success-soft)';

          if (d.status === 'Weekend' && !hasWorkActivity) {
            dayStatusBadge = 'WK';
            dayStatusColor = 'var(--info-text)';
            dayStatusBg = 'var(--info-soft)';
          } else if (d.status === 'Holiday' && !hasWorkActivity) {
            dayStatusBadge = 'HL';
            dayStatusColor = 'var(--info-text)';
            dayStatusBg = 'var(--info-soft)';
          } else if (d.status === 'OnLeave') {
            dayStatusBadge = 'LV';
            dayStatusColor = '#a855f7';
            dayStatusBg = 'rgba(168, 85, 247, 0.15)';
          } else if (d.status === 'Absent') {
            dayStatusBadge = 'AB';
            dayStatusColor = 'var(--danger-text)';
            dayStatusBg = 'var(--danger-soft)';
          } else if (d.status === 'HalfDay') {
            dayStatusBadge = 'HD';
            dayStatusColor = 'var(--warning-text)';
            dayStatusBg = 'var(--warning-soft)';
          } else if (d.status === 'Scheduled' || isFuture) {
            dayStatusBadge = '—';
            dayStatusColor = 'var(--muted)';
            dayStatusBg = 'var(--surface-3)';
          }

          // Attendance Status Icon
          let attendanceIcon: 'P' | 'A' | 'L' | '⚠️' | '—' = '—';
          let attendanceIconClass = 'status-box-gray';
          if ((d.status === 'Present' || hasWorkActivity) && (!d.checkOut || d.checkOut === '—')) {
            attendanceIcon = '⚠️';
            attendanceIconClass = 'status-box-warn';
          } else if (d.status === 'Present' || hasWorkActivity) {
            attendanceIcon = isLateIn ? 'L' : 'P';
            attendanceIconClass = isLateIn ? 'status-box-warn' : 'status-box-success';
          } else if (d.status === 'Absent') {
            attendanceIcon = 'A';
            attendanceIconClass = 'status-box-danger';
          } else if (d.status === 'Late') {
            attendanceIcon = 'L';
            attendanceIconClass = 'status-box-warn';
          }

          // Action Status
          let actionStatus = 'Present (P)';
          if ((d.status === 'Present' || hasWorkActivity) && (!d.checkOut || d.checkOut === '—')) {
            actionStatus = 'On Going';
          } else if (d.status === 'Present' || (hasWorkActivity && d.status !== 'HalfDay')) {
            actionStatus = d.status === 'Late' || isLateIn ? 'Late' : 'Present (P)';
          } else if (d.status === 'Weekend' && !hasWorkActivity) {
            actionStatus = 'Week Off';
          } else if (d.status === 'Holiday') {
            actionStatus = 'Holiday';
          } else if (d.status === 'Late') {
            actionStatus = 'Late';
          } else if (d.status === 'Absent') {
            actionStatus = 'Absent (A)';
          } else if (d.status === 'HalfDay') {
            actionStatus = 'Half Day';
          } else if (d.status === 'OnLeave') {
            actionStatus = 'On Leave';
          } else {
            // Nothing was recorded, so it must not look like a present day. The server sends past days without
            // a record as Absent, except the ones before the employee joined.
            actionStatus = isFuture ? 'Scheduled' : isToday ? 'No Punch Yet' : 'Before Joining';
          }

          // Durations (calculated dynamically from real punches & break minutes)
          const breakMins = d.breakMinutes ?? 0;
          const breakHoursStr = breakMins > 0 ? this.formatMinutesToHM(breakMins) : (workHours >= 5 ? '01 H : 00 M' : '00 H : 00 M');
          const effectiveWorkHours = workHours > 0 ? workHours : 0;
          const productiveHoursStr = effectiveWorkHours > 0 ? this.formatDuration(effectiveWorkHours) : '—';
          const totalShiftHours = effectiveWorkHours + (breakMins / 60.0);
          const totalTimeStr = totalShiftHours > 0 ? this.formatDuration(totalShiftHours) : '—';
          const extraTimeStr = this.formatExtraTime(effectiveWorkHours);
          const durationStr = effectiveWorkHours > 0 ? this.formatDurationShort(effectiveWorkHours) : '—';

          // Visual Timeline Segments (Dynamic Image 2 Breakdown)
          const timelineSegments = this.computeTimelineSegments(
            d.status,
            d.checkIn,
            d.checkOut,
            effectiveWorkHours,
            isWeekend,
            isFuture,
            d.breakMinutes,
            d.punches,
            isToday
          );

          return {
            day: dayNum,
            dateStr: d.date,
            dateFormatted,
            dayLabel,
            dayOfWeek,
            isWeekend,
            isToday,
            isFuture,
            dayStatusBadge,
            dayStatusColor,
            dayStatusBg,
            attendanceIcon,
            attendanceIconClass,
            actionStatus,
            inTime: inTime12,
            inTimeRaw: d.checkIn || '',
            outTime: outTime12,
            outTimeRaw: d.checkOut || '',
            durationStr,
            isEarlyOut,
            isLateIn,
            totalTimeStr,
            breakHoursStr,
            productiveHoursStr,
            extraTimeStr,
            shiftName: (d.shiftName || '').trim() || '—',
            locationName: (d.locationName || '').trim() || '—',
            jobRole: emp?.jobTitle || emp?.department || 'Executive',
            workHoursRaw: workHours,
            status: d.status,
            color: dayStatusColor,
            hours: totalTimeStr,
            timelineSegments,
            breakMinutes: d.breakMinutes,
            punches: d.punches,
          };
        });
        this.musterDays.set(mapped);
        setTimeout(() => {
          this.scrollToToday(false);
        }, 150);
      },
      error: () => {
        this.musterDays.set([]);
      },
    });
  }

  private computeTimelineSegments(
    status: string,
    checkIn: string | null | undefined,
    checkOut: string | null | undefined,
    workHours: number,
    isWeekend: boolean,
    isFuture: boolean,
    breakMinutes?: number,
    punches?: EmployeePunch[],
    isToday?: boolean
  ): TimelineSegment[] {
    const hasWorkActivity = !!(
      checkIn ||
      (punches && punches.length > 0) ||
      workHours > 0 ||
      status === 'Present' ||
      status === 'Late' ||
      status === 'HalfDay'
    );

    if ((status === 'Weekend' || isWeekend) && !hasWorkActivity) {
      return [
        {
          type: 'dayoff',
          label: 'Weekend',
          timeRange: 'All Day',
          durationLabel: 'Non-working day',
          leftPercent: 0,
          widthPercent: 100,
          tooltip: 'Weekend: Rest day',
        },
      ];
    }

    if (status === 'OnLeave') {
      return [
        {
          type: 'dayoff',
          label: 'Requested day off',
          timeRange: 'All Day',
          durationLabel: 'Approved Leave',
          leftPercent: 0,
          widthPercent: 100,
          tooltip: 'Leave: Requested day off approved',
        },
      ];
    }

    if (status === 'Absent') {
      return [
        {
          type: 'absent',
          label: 'Absent',
          timeRange: '09:00 - 18:00',
          durationLabel: 'No punch recorded',
          leftPercent: 0,
          widthPercent: 60.0,
          tooltip: 'Absent: No check-in record found',
        },
      ];
    }

    if (status === 'Scheduled' || isFuture) {
      return [
        {
          type: 'scheduled',
          label: 'Scheduled shift (09:00 - 18:00)',
          timeRange: '09:00 - 18:00',
          durationLabel: '8h standard shift',
          leftPercent: 0,
          widthPercent: 60.0,
          tooltip: 'Scheduled: Shift upcoming',
        },
      ];
    }

    const segments: TimelineSegment[] = [];
    const scaleStart = 9.0;
    const scaleEnd = 24.0;
    const scaleHours = 15.0; // 09:00 to 24:00 (15 hours scale matching HTML markers)

    const calcLeft = (h: number): number => {
      const clamped = Math.max(scaleStart, Math.min(scaleEnd, h));
      return Math.max(0, Math.min(96.5, ((clamped - scaleStart) / scaleHours) * 100));
    };

    const calcWidth = (sH: number, eH: number): number => {
      const clampedS = Math.max(scaleStart, Math.min(scaleEnd, sH));
      const clampedE = Math.max(clampedS, Math.min(scaleEnd, eH));
      const left = ((clampedS - scaleStart) / scaleHours) * 100;
      const rawWidth = ((clampedE - clampedS) / scaleHours) * 100;
      const maxAvailable = Math.max(0, 100 - left);
      return Math.max(3.0, Math.min(maxAvailable, rawWidth));
    };

    const parseToDecimalHour = (timeVal: string | null | undefined): number => {
      if (!timeVal) return 9.0;
      if (timeVal.includes('T')) {
        let iso = timeVal;
        if (!iso.endsWith('Z') && !iso.includes('+') && !iso.includes('-')) {
          iso += 'Z';
        }
        const d = new Date(iso);
        const parts = new Intl.DateTimeFormat('en-US', {
          timeZone: 'Asia/Kolkata',
          hour: 'numeric',
          minute: 'numeric',
          hour12: false,
        }).formatToParts(d);
        const hPart = parts.find((p) => p.type === 'hour')?.value ?? '9';
        const mPart = parts.find((p) => p.type === 'minute')?.value ?? '0';
        return parseInt(hPart, 10) + parseInt(mPart, 10) / 60.0;
      }
      const match = timeVal.match(/(\d{1,2}):(\d{2})(?::\d{2})?\s*(AM|PM)?/i);
      if (match) {
        let h = parseInt(match[1], 10);
        const m = parseInt(match[2], 10);
        const ampm = match[3] ? match[3].toUpperCase() : null;
        if (ampm === 'PM' && h < 12) h += 12;
        if (ampm === 'AM' && h === 12) h = 0;
        return h + m / 60.0;
      }
      return 9.0;
    };

    // 1. If we have actual raw punches from backend
    if (punches && punches.length > 0) {
      const sorted = [...punches].sort((a, b) => new Date(a.punchTime).getTime() - new Date(b.punchTime).getTime());
      const firstIn = sorted.find((p) => p.punchType === 'ClockIn') || sorted[0];
      const firstInH = parseToDecimalHour(firstIn.punchTime);
      const hasClockOut = sorted.some((p) => p.punchType === 'ClockOut');

      // Check for single unclosed punch on a past day (Fix Image 2 bug where 19:09 punch exploded)
      if (!hasClockOut && !isToday && sorted.length === 1 && firstIn.punchType === 'ClockIn') {
        if (firstInH >= 18.0) {
          // Missed daytime shift and clocked in during evening without clock-out
          segments.push({
            type: 'absent',
            label: 'Shift Missed (09:00 - 18:00)',
            timeRange: '09:00 - 18:00',
            durationLabel: 'Missed',
            leftPercent: 0,
            widthPercent: 60.0,
            tooltip: 'Scheduled shift (09:00 - 18:00) was missed',
          });
          const endPunchH = Math.min(23.5, firstInH + 1.5);
          segments.push({
            type: 'late',
            label: 'Missed Out',
            timeRange: `${this.formatHourDecimal(firstInH)} - No Clock-out`,
            durationLabel: 'Incomplete',
            leftPercent: calcLeft(firstInH),
            widthPercent: calcWidth(firstInH, endPunchH),
            tooltip: `Clocked in at ${this.formatHourDecimal(firstInH)} without Clock-out. Regularization required.`,
          });
          return segments;
        } else {
          // Clocked in during normal hours but forgot to clock out
          if (firstInH > 9.25) {
            segments.push({
              type: 'late',
              label: 'Late',
              timeRange: `09:00 - ${this.formatHourDecimal(firstInH)}`,
              durationLabel: `${Math.round((firstInH - 9.0) * 60)}m late`,
              leftPercent: 0,
              widthPercent: calcWidth(9.0, firstInH),
              tooltip: `Late arrival: arrived at ${this.formatHourDecimal(firstInH)}`,
            });
          }
          segments.push({
            type: 'work',
            label: 'Working Time (Incomplete)',
            timeRange: `${this.formatHourDecimal(firstInH)} - 18:00`,
            durationLabel: 'Incomplete',
            leftPercent: calcLeft(firstInH),
            widthPercent: calcWidth(firstInH, 18.0),
            tooltip: `Working session ended without Clock-out`,
          });
          return segments;
        }
      }

      // Normal multi-punch lifecycle (or today's live shift)
      if (firstInH > 9.25 && firstInH < 14.0) {
        segments.push({
          type: 'late',
          label: 'Late',
          timeRange: `09:00 - ${this.formatHourDecimal(firstInH)}`,
          durationLabel: `${Math.round((firstInH - 9.0) * 60)}m late`,
          leftPercent: 0,
          widthPercent: calcWidth(9.0, firstInH),
          tooltip: `Late arrival: arrived at ${this.formatHourDecimal(firstInH)}`,
        });
      }

      let currentWorkStart: number | null = null;
      let currentBreakStart: number | null = null;
      let lastClockOutH: number | null = null;
      let accumulatedWorkHours = 0;

      for (const p of sorted) {
        const pH = Math.min(23.95, parseToDecimalHour(p.punchTime));

        if (p.punchType === 'ClockIn') {
          // If there was a previous ClockOut, the interval between ClockOut and this ClockIn is a Break/Out interval!
          if (lastClockOutH !== null && pH > lastClockOutH) {
            const bDur = pH - lastClockOutH;
            if (bDur > 0.01) {
              segments.push({
                type: 'break',
                label: 'Break',
                timeRange: `${this.formatHourDecimal(lastClockOutH)} - ${this.formatHourDecimal(pH)}`,
                durationLabel: `${Math.round(bDur * 60)}m break`,
                leftPercent: calcLeft(lastClockOutH),
                widthPercent: calcWidth(lastClockOutH, pH),
                tooltip: `Break: ${this.formatHourDecimal(lastClockOutH)} - ${this.formatHourDecimal(pH)} [${Math.round(bDur * 60)}m Break]`,
              });
            }
            lastClockOutH = null;
          }
          currentWorkStart = pH;
          currentBreakStart = null;
        } else if (p.punchType === 'BreakIn') {
          if (currentWorkStart !== null && pH > currentWorkStart) {
            const dur = pH - currentWorkStart;
            accumulatedWorkHours += dur;
            segments.push({
              type: 'work',
              label: 'Working Time',
              timeRange: `${this.formatHourDecimal(currentWorkStart)} - ${this.formatHourDecimal(pH)}`,
              durationLabel: `${dur.toFixed(1)}h`,
              leftPercent: calcLeft(currentWorkStart),
              widthPercent: calcWidth(currentWorkStart, pH),
              tooltip: `Working time: ${dur.toFixed(1)}h`,
            });
            currentWorkStart = null;
          }
          currentBreakStart = pH;
        } else if (p.punchType === 'BreakOut') {
          if (currentBreakStart !== null && pH > currentBreakStart) {
            const dur = pH - currentBreakStart;
            segments.push({
              type: 'break',
              label: 'Break',
              timeRange: `${this.formatHourDecimal(currentBreakStart)} - ${this.formatHourDecimal(pH)}`,
              durationLabel: `${Math.round(dur * 60)}m break`,
              leftPercent: calcLeft(currentBreakStart),
              widthPercent: calcWidth(currentBreakStart, pH),
              tooltip: `Break: ${this.formatHourDecimal(currentBreakStart)} - ${this.formatHourDecimal(pH)} [${Math.round(dur * 60)}m Break]`,
            });
            currentBreakStart = null;
          }
          currentWorkStart = pH;
        } else if (p.punchType === 'ClockOut') {
          if (currentBreakStart !== null && pH > currentBreakStart) {
            const bDur = pH - currentBreakStart;
            segments.push({
              type: 'break',
              label: 'Break',
              timeRange: `${this.formatHourDecimal(currentBreakStart)} - ${this.formatHourDecimal(pH)}`,
              durationLabel: `${Math.round(bDur * 60)}m break`,
              leftPercent: calcLeft(currentBreakStart),
              widthPercent: calcWidth(currentBreakStart, pH),
              tooltip: `Break: ${this.formatHourDecimal(currentBreakStart)} - ${this.formatHourDecimal(pH)} [${Math.round(bDur * 60)}m Break]`,
            });
            currentBreakStart = null;
          }
          if (currentWorkStart !== null && pH >= currentWorkStart) {
            const wDur = Math.max(0.017, pH - currentWorkStart);
            accumulatedWorkHours += wDur;
            const regularEnd = (accumulatedWorkHours > 8.0 && currentWorkStart < 18.0) ? 18.0 : Math.max(currentWorkStart + 0.05, pH);
            const regularDur = Math.max(0.017, regularEnd - currentWorkStart);
            const durMins = Math.max(1, Math.round(regularDur * 60));
            const durLabel = durMins < 60 ? `${durMins}m` : `${regularDur.toFixed(1)}h`;
            if (regularDur > 0) {
              segments.push({
                type: 'work',
                label: 'Working Time',
                timeRange: `${this.formatHourDecimal(currentWorkStart)} - ${this.formatHourDecimal(regularEnd)}`,
                durationLabel: durLabel,
                leftPercent: calcLeft(currentWorkStart),
                widthPercent: calcWidth(currentWorkStart, regularEnd),
                tooltip: `Working time: ${this.formatHourDecimal(currentWorkStart)} - ${this.formatHourDecimal(regularEnd)} (${durLabel})`,
              });
            }
            if (pH > 18.0 || accumulatedWorkHours > 8.0) {
              const otStart = Math.max(currentWorkStart, 18.0);
              const otDur = pH - otStart;
              if (otDur > 0) {
                segments.push({
                  type: 'overtime',
                  label: 'Overtime',
                  timeRange: `${this.formatHourDecimal(otStart)} - ${this.formatHourDecimal(pH)}`,
                  durationLabel: `${otDur.toFixed(1)}h OT`,
                  leftPercent: calcLeft(otStart),
                  widthPercent: calcWidth(otStart, pH),
                  tooltip: `Overtime: ${this.formatHourDecimal(otStart)} - ${this.formatHourDecimal(pH)} (${otDur.toFixed(1)}h extra work)`,
                });
              }
            }
            currentWorkStart = null;
          }
          lastClockOutH = pH;
        }
      }

      // If ongoing today without clock out
      if (isToday) {
        const nowParts = new Intl.DateTimeFormat('en-US', {
          timeZone: 'Asia/Kolkata',
          hour: 'numeric',
          minute: 'numeric',
          hour12: false,
        }).formatToParts(new Date());
        const curH = parseInt(nowParts.find((p) => p.type === 'hour')?.value ?? '10', 10);
        const curM = parseInt(nowParts.find((p) => p.type === 'minute')?.value ?? '30', 10);
        const nowH = Math.min(23.95, curH + curM / 60.0);

        if (currentBreakStart !== null) {
          const endH = Math.max(currentBreakStart + 0.25, nowH);
          const dur = endH - currentBreakStart;
          segments.push({
            type: 'break',
            label: 'Break (Ongoing)',
            timeRange: `${this.formatHourDecimal(currentBreakStart)} - Now`,
            durationLabel: `${Math.round(dur * 60)}m`,
            leftPercent: calcLeft(currentBreakStart),
            widthPercent: calcWidth(currentBreakStart, endH),
            tooltip: `Currently on break (${Math.round(dur * 60)}m)`,
          });
        } else if (currentWorkStart !== null) {
          const endH = Math.max(currentWorkStart + 0.25, nowH);
          const dur = endH - currentWorkStart;
          segments.push({
            type: 'work',
            label: 'Working Time (Active)',
            timeRange: `${this.formatHourDecimal(currentWorkStart)} - Now`,
            durationLabel: `${dur.toFixed(1)}h`,
            leftPercent: calcLeft(currentWorkStart),
            widthPercent: calcWidth(currentWorkStart, endH),
            tooltip: `Currently working (${dur.toFixed(1)}h)`,
          });
        }
      }

      if (segments.length > 0) {
        // Merge only truly adjacent identical segments (within 0.1% ~ 1 min) so deliberate breaks/intervals are preserved!
        const merged: TimelineSegment[] = [];
        for (const seg of segments) {
          if (merged.length > 0) {
            const prev = merged[merged.length - 1];
            if (prev.type === seg.type && seg.type === 'work') {
              const prevEndPercent = prev.leftPercent + prev.widthPercent;
              if (seg.leftPercent <= prevEndPercent + 0.1) {
                const combinedEnd = Math.min(100, Math.max(prevEndPercent, seg.leftPercent + seg.widthPercent));
                prev.widthPercent = Math.max(prev.widthPercent, combinedEnd - prev.leftPercent);
                const prevStartStr = prev.timeRange.split(' - ')[0];
                const segEndStr = seg.timeRange.split(' - ')[1] || 'Now';
                prev.timeRange = `${prevStartStr} - ${segEndStr}`;
                prev.label = 'Working Time';
                continue;
              }
            }
          }
          merged.push(seg);
        }
        return merged;
      }
    }

    // 2. Fallback when punches array not present (historical seed / mock records)
    let startH = checkIn ? parseToDecimalHour(checkIn) : 9.0;
    let endH = checkOut ? parseToDecimalHour(checkOut) : 18.0;

    // Active ongoing shift today in fallback mode
    if (isToday && (!checkOut || checkOut === '—')) {
      const nowParts = new Intl.DateTimeFormat('en-US', {
        timeZone: 'Asia/Kolkata',
        hour: 'numeric',
        minute: 'numeric',
        hour12: false,
      }).formatToParts(new Date());
      const curH = parseInt(nowParts.find((p) => p.type === 'hour')?.value ?? '10', 10);
      const curM = parseInt(nowParts.find((p) => p.type === 'minute')?.value ?? '30', 10);
      const nowH = Math.min(23.95, curH + curM / 60.0);

      if (startH > 9.25 && startH <= 13.0) {
        segments.push({
          type: 'late',
          label: 'Late',
          timeRange: `09:00 - ${this.formatHourDecimal(startH)}`,
          durationLabel: `${Math.round((startH - 9.0) * 60)}m late`,
          leftPercent: 0,
          widthPercent: calcWidth(9.0, startH),
          tooltip: `Late arrival: arrived at ${this.formatHourDecimal(startH)}`,
        });
      }

      const activeEnd = Math.max(startH + 0.25, nowH);
      const dur = activeEnd - startH;
      segments.push({
        type: 'work',
        label: 'Working Time (Active)',
        timeRange: `${this.formatHourDecimal(startH)} - Now`,
        durationLabel: `${dur.toFixed(1)}h`,
        leftPercent: calcLeft(startH),
        widthPercent: calcWidth(startH, activeEnd),
        tooltip: `Currently working (${dur.toFixed(1)}h)`,
      });
      return segments;
    }

    // Irregular evening punch on a past day with no checkout
    if (startH >= 18.0 && (!checkOut || checkOut === '—' || workHours === 0)) {
      segments.push({
        type: 'absent',
        label: 'Shift Missed (09:00 - 18:00)',
        timeRange: '09:00 - 18:00',
        durationLabel: 'Missed',
        leftPercent: 0,
        widthPercent: 60.0,
        tooltip: 'Scheduled shift (09:00 - 18:00) was missed',
      });
      const endPunchH = Math.min(23.5, startH + 1.5);
      segments.push({
        type: 'late',
        label: 'Missed Out',
        timeRange: `${this.formatHourDecimal(startH)} - No Clock-out`,
        durationLabel: 'Incomplete',
        leftPercent: calcLeft(startH),
        widthPercent: calcWidth(startH, endPunchH),
        tooltip: `Clocked in at ${this.formatHourDecimal(startH)} without Clock-out. Regularization required.`,
      });
      return segments;
    }

    // Standard working day
    const effectiveWork = workHours > 0 ? workHours : 8.0;
    if (startH > 9.25 && startH <= 13.0) {
      segments.push({
        type: 'late',
        label: 'Late',
        timeRange: `09:00 - ${this.formatHourDecimal(startH)}`,
        durationLabel: `${Math.round((startH - 9.0) * 60)}m late`,
        leftPercent: 0,
        widthPercent: calcWidth(9.0, startH),
        tooltip: `Late arrival: arrived at ${this.formatHourDecimal(startH)}`,
      });
    }

    const workStart = Math.max(9.0, startH);
    const breakStart = 13.0; // standard 1:00 PM lunch break
    const breakEnd = 14.0;   // 1 hour break (13:00 - 14:00)
    const regularWorkEnd = 18.0; // 6:00 PM standard shift end
    const effectiveEnd = endH ? Math.min(23.95, endH) : 18.0;

    if (effectiveEnd <= breakStart) {
      const dur = Math.max(0.017, effectiveEnd - workStart);
      const durMins = Math.max(1, Math.round(dur * 60));
      const durLabel = durMins < 60 ? `${durMins}m` : `${dur.toFixed(1)}h`;
      segments.push({
        type: 'work',
        label: 'Working Time',
        timeRange: `${this.formatHourDecimal(workStart)} - ${this.formatHourDecimal(effectiveEnd)}`,
        durationLabel: durLabel,
        leftPercent: calcLeft(workStart),
        widthPercent: calcWidth(workStart, effectiveEnd),
        tooltip: `Working time: ${this.formatHourDecimal(workStart)} - ${this.formatHourDecimal(effectiveEnd)} (${durLabel})`,
      });
      return segments;
    }

    const overtimeEnd = Math.min(23.95, endH > 18.0 ? endH : (effectiveWork > 8.0 ? 18.0 + (effectiveWork - 8.0) : 18.0));

    // Part 1: Morning Working Time
    if (breakStart > workStart) {
      const mDur = breakStart - workStart;
      segments.push({
        type: 'work',
        label: 'Working Time',
        timeRange: `${this.formatHourDecimal(workStart)} - 13:00`,
        durationLabel: `${mDur.toFixed(1)}h`,
        leftPercent: calcLeft(workStart),
        widthPercent: calcWidth(workStart, breakStart),
        tooltip: `Working time: ${this.formatHourDecimal(workStart)} - 13:00 (${mDur.toFixed(1)}h)`,
      });
    }

    // Part 2: Break (13:00 to 14:00)
    segments.push({
      type: 'break',
      label: 'Break',
      timeRange: '13:00 - 14:00',
      durationLabel: '1h 00m',
      leftPercent: calcLeft(breakStart),
      widthPercent: calcWidth(breakStart, breakEnd),
      tooltip: 'Break: 1h meal break (13:00 - 14:00)',
    });

    // Part 3: Afternoon Working Time (14:00 to 18:00)
    const aDur = regularWorkEnd - breakEnd;
    segments.push({
      type: 'work',
      label: 'Working Time',
      timeRange: '14:00 - 18:00',
      durationLabel: `${aDur.toFixed(1)}h`,
      leftPercent: calcLeft(breakEnd),
      widthPercent: calcWidth(breakEnd, regularWorkEnd),
      tooltip: 'Working time: 14:00 - 18:00 (4.0h)',
    });

    // Part 4: Overtime (if overtimeEnd > 18.0)
    if (overtimeEnd > 18.0) {
      const otDur = overtimeEnd - 18.0;
      segments.push({
        type: 'overtime',
        label: 'Overtime',
        timeRange: `18:00 - ${this.formatHourDecimal(overtimeEnd)}`,
        durationLabel: `${otDur.toFixed(1)}h OT`,
        leftPercent: calcLeft(18.0),
        widthPercent: calcWidth(18.0, overtimeEnd),
        tooltip: `Overtime: 18:00 - ${this.formatHourDecimal(overtimeEnd)} (${otDur.toFixed(1)}h extra)`,
      });
    }

    return segments;
  }

  private formatMinutesToHM(totalMinutes: number): string {
    const h = Math.floor(totalMinutes / 60);
    const m = Math.round(totalMinutes % 60);
    return `${String(h).padStart(2, '0')} H : ${String(m).padStart(2, '0')} M`;
  }

  private formatHourDecimal(decimalHour: number): string {
    let h = Math.floor(decimalHour);
    const m = Math.round((decimalHour - h) * 60);
    const ampm = h >= 12 ? 'PM' : 'AM';
    h = h % 12;
    h = h ? h : 12;
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')} ${ampm}`;
  }

  private formatTime12(timeStr?: string | null): string {
    if (!timeStr || timeStr === '—') return '—';
    if (timeStr.includes('T')) {
      const d = new Date(timeStr);
      return d.toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit', hour12: true });
    }
    const parts = timeStr.split(':');
    if (parts.length >= 2) {
      let h = parseInt(parts[0], 10);
      const m = parts[1].padStart(2, '0');
      const ampm = h >= 12 ? 'PM' : 'AM';
      h = h % 12;
      h = h ? h : 12;
      return `${String(h).padStart(2, '0')}:${m} ${ampm}`;
    }
    return timeStr;
  }

  private formatDuration(hoursDecimal: number): string {
    if (!hoursDecimal || hoursDecimal <= 0) return '—';
    const totalMin = Math.round(hoursDecimal * 60);
    const h = Math.floor(totalMin / 60);
    const m = totalMin % 60;
    return `${String(h).padStart(2, '0')} H : ${String(m).padStart(2, '0')} M`;
  }

  private formatDurationShort(hoursDecimal: number): string {
    if (!hoursDecimal || hoursDecimal <= 0) return '—';
    const totalMin = Math.round(hoursDecimal * 60);
    const h = Math.floor(totalMin / 60);
    const m = totalMin % 60;
    return m > 0 ? `${h}h ${m}m` : `${h} hour`;
  }

  private formatExtraTime(hoursDecimal: number): string {
    if (!hoursDecimal || hoursDecimal <= 8) return '—';
    const extraMin = Math.round((hoursDecimal - 8) * 60);
    const h = Math.floor(extraMin / 60);
    const m = extraMin % 60;
    return `${String(h).padStart(2, '0')} H : ${String(m).padStart(2, '0')} M`;
  }

  private isLateCheckIn(timeStr: string): boolean {
    if (!timeStr) return false;
    const parts = timeStr.split(':');
    if (parts.length >= 2) {
      const h = parseInt(parts[0], 10);
      const m = parseInt(parts[1], 10);
      return h > 9 || (h === 9 && m > 30);
    }
    return false;
  }

  private isEarlyCheckOut(timeStr: string): boolean {
    if (!timeStr) return false;
    const parts = timeStr.split(':');
    if (parts.length >= 2) {
      const h = parseInt(parts[0], 10);
      return h < 17;
    }
    return false;
  }

  private isLateCheckOut(timeStr: string): boolean {
    if (!timeStr) return false;
    const parts = timeStr.split(':');
    if (parts.length >= 2) {
      const h = parseInt(parts[0], 10);
      const m = parseInt(parts[1], 10);
      return h > 18 || (h === 18 && m > 30);
    }
    return false;
  }

  protected openDayDetails(day: MusterDay): void {
    this.selectedDetailDay.set(day);
    this.showDayDetailModal.set(true);
  }

  private readonly savedReg = new SavedForm();
  private regLoaded = false;

  /** Only a day that already has both times can be saved as it is. */
  protected regUnchanged(): boolean {
    return this.canReg() && this.regLoaded && !this.savedReg.changed(this.newReg);
  }

  protected openRegularizeForDay(day: MusterDay): void {
    const emp = this.selectedEmployee();
    this.newReg.employeeId = emp?.id || this.selectedMusterEmpId();
    this.newReg.employeeName = emp?.fullName || '';
    this.newReg.date = day.dateStr;
    this.newReg.reason = 'Attendance Regularization';

    const shift = this.getShiftProfileForReg(this.newReg.employeeId);
    if (day.status === 'Weekend' && !day.inTimeRaw) {
      this.applyRegShiftModeTimings('Weekend');
    } else if (day.status === 'Absent' && !day.inTimeRaw) {
      this.applyRegShiftModeTimings('Absent');
    } else if (day.status === 'HalfDay') {
      this.newReg.shiftMode = 'HalfDay';
      this.newReg.inTime = day.inTimeRaw || shift.halfIn;
      this.newReg.outTime = day.outTimeRaw || shift.halfOut;
    } else {
      this.newReg.shiftMode = 'FullDay';
      this.newReg.inTime = day.inTimeRaw || shift.fullIn;
      this.newReg.outTime = day.outTimeRaw || shift.fullOut;
    }
    this.regLoaded = !!day.inTimeRaw && !!day.outTimeRaw && ['Present', 'Late', 'HalfDay'].includes(day.status);
    this.savedReg.set(this.newReg);
    this.showRegModal.set(true);
  }

  protected onAttendanceActionChange(day: MusterDay, newAction: string): void {
    if (newAction === day.actionStatus) return;
    this.openRegularizeForDay(day);
  }

  protected setPunchNow(): void {
    const now = new Date();
    this.punchForm.punchDate = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(now);
    const hh = String(now.getHours()).padStart(2, '0');
    const mm = String(now.getMinutes()).padStart(2, '0');
    this.punchForm.punchTime = `${hh}:${mm}`;
  }

  protected openQuickPunchModal(): void {
    if (this.tab() === 'muster' && this.selectedMusterEmpId()) {
      this.punchForm.employeeId = this.selectedMusterEmpId();
    } else if (this.employees().length > 0 && !this.punchForm.employeeId) {
      this.punchForm.employeeId = this.employees()[0].id;
    }
    this.setPunchNow();
    if (this.tab() === 'daily' && this.filterDate()) {
      this.punchForm.punchDate = this.filterDate();
    }
    this.updateDefaultPunchTypeForSelected();
    this.showPunchModal.set(true);
  }

  protected isPunchTypeAllowed(type: string): boolean {
    return true;
  }

  protected updateDefaultPunchTypeForSelected(): void {
    const targetId = this.punchForm.employeeId;
    if (!targetId) return;

    this.currentEmpTracking.update((prev) => ({ ...prev, loading: true }));

    this.api.punchStatus(targetId).subscribe({
      next: (status) => {
        if (!status) return;

        // Worked time
        const totalSec = status.workedSecondsToday || 0;
        const wH = Math.floor(totalSec / 3600);
        const wM = Math.floor((totalSec % 3600) / 60);
        const workedStr = totalSec > 0
          ? `${wH}h ${String(wM).padStart(2, '0')}m`
          : (status.workedHoursToday > 0 ? `${status.workedHoursToday}h` : '00h 00m');

        // Break time
        const bSec = status.breakSecondsToday || 0;
        const bM = Math.round(bSec / 60);
        const breakStr = bM > 0 ? `${bM}m` : '00m';

        // Last punch
        const punches = status.todayPunches || [];
        const last = punches.length > 0 ? punches[0] : null;
        let lastPunchStr = '—';
        if (last) {
          const pTime = this.formatTime12(last.punchTime);
          const pType = last.punchType === 'ClockIn' ? 'Clock In' : last.punchType === 'ClockOut' ? 'Clock Out' : last.punchType === 'BreakIn' ? 'Break In' : 'Break Out';
          const pDevice = last.device ? ` · ${last.device}` : '';
          lastPunchStr = `${pTime} (${pType}${pDevice})`;
        }

        const shiftN = status.shiftName || 'General Shift';
        const shiftT = status.shiftTiming || '09:00 AM – 06:00 PM';
        const firstIn = status.firstCheckInTime || '—';

        if (!status.isCheckedIn) {
          this.currentEmpTracking.set({
            badgeText: 'Not Clocked In',
            badgeColor: '#64748b',
            shiftName: shiftN,
            shiftTiming: shiftT,
            firstCheckIn: firstIn,
            workedHours: workedStr,
            breakTime: breakStr,
            lastPunch: lastPunchStr,
            punchesCount: punches.length,
            canClockIn: true,
            canClockOut: true,
            loading: false,
          });
          this.punchForm.punchType = 'ClockIn';
        } else if (status.isOnBreak) {
          this.currentEmpTracking.set({
            badgeText: 'On Break',
            badgeColor: '#f59e0b',
            shiftName: shiftN,
            shiftTiming: shiftT,
            firstCheckIn: firstIn,
            workedHours: workedStr,
            breakTime: breakStr,
            lastPunch: lastPunchStr,
            punchesCount: punches.length,
            canClockIn: true,
            canClockOut: true,
            loading: false,
          });
          this.punchForm.punchType = 'ClockOut';
        } else {
          this.currentEmpTracking.set({
            badgeText: 'Clocked In / Working',
            badgeColor: '#10b981',
            shiftName: shiftN,
            shiftTiming: shiftT,
            firstCheckIn: firstIn,
            workedHours: workedStr,
            breakTime: breakStr,
            lastPunch: lastPunchStr,
            punchesCount: punches.length,
            canClockIn: true,
            canClockOut: true,
            loading: false,
          });
          this.punchForm.punchType = 'ClockOut';
        }
      },
      error: () => {
        const match = this.dailyRows().find((r) => r.id === targetId);
        const isWorking = match && match.checkIn && match.checkIn !== '—' && (!match.checkOut || match.checkOut === '—');
        this.currentEmpTracking.set({
          badgeText: isWorking ? 'Clocked In' : 'Not Clocked In',
          badgeColor: isWorking ? '#10b981' : '#64748b',
          shiftName: 'General Shift',
          shiftTiming: '09:00 AM – 06:00 PM',
          firstCheckIn: match?.checkIn && match.checkIn !== '—' ? match.checkIn : '—',
          workedHours: match?.workHours ? `${match.workHours}h` : '00h 00m',
          breakTime: match?.breakMinutes ? `${match.breakMinutes}m` : '00m',
          lastPunch: match?.checkIn && match.checkIn !== '—' ? `${match.checkIn} (Clock In)` : '—',
          punchesCount: isWorking ? 1 : 0,
          canClockIn: true,
          canClockOut: true,
          loading: false,
        });
        this.punchForm.punchType = isWorking ? 'ClockOut' : 'ClockIn';
      },
    });
  }

  protected openManualAttendanceModal(): void {
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());
    this.manualForm.date = this.filterDate() || today;
    if (this.tab() === 'muster' && this.selectedMusterEmpId()) {
      this.manualForm.employeeId = this.selectedMusterEmpId();
    } else if (this.employees().length > 0 && !this.manualForm.employeeId) {
      this.manualForm.employeeId = this.employees()[0].id;
    }
    this.manualForm.status = 'Present';
    this.manualForm.checkIn = '09:00';
    this.manualForm.checkOut = '18:00';
    this.manualForm.reason = '';
    this.showManualModal.set(true);
  }

  protected submitManualAttendance(): void {
    if (!this.manualForm.employeeId) {
      this.toast.show('Please select an employee', 'danger');
      return;
    }
    if (!this.manualForm.date) {
      this.toast.show('Please select a date', 'warning');
      return;
    }
    const reason = (this.manualForm.reason || '').trim();
    if (!reason) {
      this.toast.show('Please provide a reason for manual attendance', 'warning');
      return;
    }
    const needsTimes = this.manualForm.status !== 'Absent' && this.manualForm.status !== 'Weekend';
    const checkInNorm = needsTimes ? normalizeTime24h(this.manualForm.checkIn) : null;
    const checkOutNorm = needsTimes ? normalizeTime24h(this.manualForm.checkOut) : null;
    if (needsTimes && (!checkInNorm || !checkOutNorm)) {
      this.toast.show('Please specify valid check-in and check-out times', 'warning');
      return;
    }

    this.savingManual.set(true);
    this.api
      .recordManualAttendance({
        employeeId: this.manualForm.employeeId,
        date: this.manualForm.date,
        status: this.manualForm.status,
        checkIn: checkInNorm ? `${checkInNorm}:00` : null,
        checkOut: checkOutNorm ? `${checkOutNorm}:00` : null,
        reason,
      })
      .subscribe({
        next: (res) => {
          this.savingManual.set(false);
          this.showManualModal.set(false);
          this.toast.show(`Manual attendance saved (${res.status})`, 'success');
          this.loadDailyAttendance();
          this.generateMuster();
        },
        error: (err) => {
          this.savingManual.set(false);
          this.toast.show(extractApiError(err, 'Failed to save manual attendance'), 'danger');
        },
      });
  }

  protected submitQuickPunch(): void {
    if (!this.punchForm.employeeId) {
      this.toast.show('Please select an employee', 'danger');
      return;
    }
    if (!this.punchForm.punchDate || !this.punchForm.punchTime) {
      this.toast.show('Please specify punch date and time', 'warning');
      return;
    }

    const normTime = normalizeTime24h(this.punchForm.punchTime);
    if (!normTime) {
      this.toast.show('Please select a valid punch time', 'warning');
      return;
    }
    const timeVal = `${normTime}:00`;
    this.recordingPunch.set(true);
    this.api
      .recordPunch({
        employeeId: this.punchForm.employeeId,
        punchType: this.punchForm.punchType,
        punchDate: this.punchForm.punchDate,
        punchTime: timeVal,
        note: this.punchForm.note || 'Manual Punch (HR Console)',
        device: 'HR Console',
      })
      .subscribe({
        next: (p) => {
          this.recordingPunch.set(false);
          this.showPunchModal.set(false);
          this.punchForm.note = '';
          this.toast.show(`Recorded ${p.punchType} for ${p.employeeName}!`, 'success');
          this.loadDailyAttendance();
          this.generateMuster();
        },
        error: (err) => {
          this.recordingPunch.set(false);
          this.toast.show(extractApiError(err, 'Failed to record punch'), 'danger');
        },
      });
  }

  protected loadRegularizations(): void {
    this.corrections.reload();
    this.loadPendingCount();
  }

  private loadPendingCount(): void {
    this.api.page<Regularization>('/attendance/regularizations', { status: 'Pending', page: 1, pageSize: 1 }).subscribe({
      next: (res) => this.pendingCount.set(res.total),
      error: () => { },
    });
  }

  private toDailyRow(p: AttendancePerson, date: string): DynamicAttendanceRow {
    const base = { id: p.employeeId, employeeCode: p.employeeCode, employeeName: p.employeeName, department: p.department, date };
    if (p.status === 'OnLeave') {
      return {
        ...base,
        checkIn: '—',
        checkOut: '—',
        workHours: 0,
        status: 'On Leave',
        device: p.leaveReason ? `Leave: ${p.leaveReason}` : 'Approved Leave',
        dayStatusBadge: 'LV',
        dayStatusColor: '#a855f7',
        dayStatusBg: 'rgba(168, 85, 247, 0.15)',
      };
    }
    if (p.status === 'Absent') {
      return {
        ...base,
        checkIn: '—',
        checkOut: '—',
        workHours: 0,
        status: 'Absent',
        device: '—',
        dayStatusBadge: 'AB',
        dayStatusColor: 'var(--danger-text)',
        dayStatusBg: 'var(--danger-soft)',
      };
    }
    const isLate = p.status === 'Late';
    return {
      ...base,
      checkIn: p.checkInTime || '—',
      checkOut: p.checkOutTime || '—',
      workHours: p.workHours ?? 0,
      status: p.status || 'Present',
      device: 'Face Terminal / Web',
      dayStatusBadge: isLate ? 'HD' : 'FD',
      dayStatusColor: isLate ? 'var(--warning-text)' : 'var(--success-text)',
      dayStatusBg: isLate ? 'var(--warning-soft)' : 'var(--success-soft)',
    };
  }

  protected statusClass(s: string): string {
    const l = s.toLowerCase().replace(/\s+/g, '');
    if (l === 'present') return 'badge-success';
    if (l === 'late') return 'badge-warning';
    if (l === 'absent') return 'badge-danger';
    if (l === 'halfday') return 'badge-warning';
    if (l === 'onleave') return 'badge-primary';
    return 'badge-primary';
  }

  protected regClass(s: string): string {
    return s === 'Approved' ? 'badge-success' : s === 'Rejected' ? 'badge-danger' : 'badge-warning';
  }

  /** Entering attendance for someone. A Team Manager only looks and approves. */
  protected canRecord(): boolean {
    return this.perms.canCreate('Attendance') && !this.session.isTeamManager();
  }

  /** A Team Manager can ask for a correction of their own day, not of a team member's. */
  protected canCorrectSelected(): boolean {
    return !this.session.isTeamManager() || this.selectedMusterEmpId() === this.session.user()?.employeeId;
  }

  /** The server allows this for HR and administrators only. */
  protected canBulkEdit(): boolean {
    return ['Super Admin', 'Company Admin', 'HR Manager'].includes(this.session.activeRole() ?? '');
  }

  protected reloadAfterBulk(): void {
    this.generateMuster();
  }

  protected exportCsv(): void {
    if (this.tab() === 'muster') {
      const emp = this.selectedEmployee();
      const headers = ['Date', 'Day', 'Status', 'In Time', 'Out Time', 'Worked', 'Break', 'Extra Time', 'Shift'];
      const rows = this.musterDays().map((d) =>
        [
          `"${d.dateFormatted}"`,
          d.dayOfWeek,
          d.actionStatus,
          d.inTime,
          d.outTime,
          `"${d.productiveHoursStr}"`,
          `"${d.breakHoursStr}"`,
          `"${d.extraTimeStr}"`,
          `"${d.shiftName}"`,
        ].join(',')
      );
      const csv = [headers.join(','), ...rows].join('\n');
      const blob = new Blob([csv], { type: 'text/csv' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `Muster_${emp?.employeeCode || 'EMP'}_${this.selectedMusterMonth()}.csv`;
      a.click();
      URL.revokeObjectURL(url);
      this.toast.show(`Monthly muster for ${emp?.fullName || 'employee'} exported to CSV`);
      return;
    }

    this.daily.all().subscribe({
      next: (rows) => this.downloadDailyCsv(rows),
      error: (err) => this.toast.show(extractApiError(err, 'Could not export the attendance.'), 'danger'),
    });
  }

  private downloadDailyCsv(records: DynamicAttendanceRow[]): void {
    const headers = ['Employee Code', 'Employee Name', 'Department', 'Date', 'Check In', 'Check Out', 'Hours', 'Status'];
    const rows = records.map((r) =>
      [r.employeeCode, `"${r.employeeName}"`, `"${r.department}"`, r.date, r.checkIn, r.checkOut, r.workHours, r.status].join(',')
    );
    const csv = [headers.join(','), ...rows].join('\n');
    const blob = new Blob([csv], { type: 'text/csv' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `Attendance_${this.filterDate()}.csv`;
    a.click();
    URL.revokeObjectURL(url);
    this.toast.show('Attendance exported to CSV');
  }

  protected onRegEmpChange(empId: string): void {
    const e = this.employees().find((x) => x.id === empId);
    if (e) {
      this.newReg.employeeName = e.fullName;
    }
    this.applyRegShiftModeTimings(this.newReg.shiftMode);
  }

  private loadShiftTemplates(): void {
    if (this.session.isTeamManager()) return;
    this.api.shiftTemplates().subscribe({
      next: (list) => this.shiftTemplates.set(list || []),
      error: () => { },
    });
  }

  private addHoursToTime24(time24: string, hours: number): string {
    const norm = normalizeTime24h(time24) || '09:00';
    const [hh, mm] = norm.split(':').map(Number);
    const totalMins = Math.round(((hh * 60 + mm) + hours * 60) % (24 * 60));
    const outH = Math.floor(totalMins / 60);
    const outM = totalMins % 60;
    return `${String(outH).padStart(2, '0')}:${String(outM).padStart(2, '0')}`;
  }

  protected getShiftProfileForReg(empId: string): {
    shiftName: string;
    fullIn: string;
    fullOut: string;
    halfIn: string;
    halfOut: string;
    fullDayHours: number;
    halfDayHours: number;
  } {
    const emp = this.employees().find((e) => e.id === empId);
    const templates = this.shiftTemplates();
    const match =
      (emp?.department && templates.find((t) => (t.departmentName || '').toLowerCase() === emp.department.toLowerCase())) ||
      templates.find((t) => t.isDefault) ||
      templates[0];

    const daysList: ShiftTemplateDto['shiftdays'] = match?.shiftdays ?? [];
    const activeDay = daysList.find((d) => !d.isWeekOff) || daysList[0];
    const fullDayHours = match?.fullDayHours && match.fullDayHours > 0 ? match.fullDayHours : 9;
    const halfDayHours = match?.halfDayHours && match.halfDayHours > 0 ? match.halfDayHours : 4.5;
    const start = normalizeTime24h(activeDay?.startTime) || '09:00';
    const end = normalizeTime24h(activeDay?.endTime) || this.addHoursToTime24(start, fullDayHours);
    const halfEnd = this.addHoursToTime24(start, halfDayHours);

    return {
      shiftName: match?.name || 'General Shift',
      fullIn: start,
      fullOut: end,
      halfIn: start,
      halfOut: halfEnd,
      fullDayHours,
      halfDayHours,
    };
  }

  protected activeRegShiftInfo(): string {
    const s = this.getShiftProfileForReg(this.newReg.employeeId);
    if (this.newReg.shiftMode === 'HalfDay') {
      return `${s.shiftName} · Half Day (${s.halfDayHours}h: ${this.formatTime12(s.halfIn)} – ${this.formatTime12(s.halfOut)})`;
    }
    if (this.newReg.shiftMode === 'Present') {
      return `${s.shiftName} · Present (${this.formatTime12(s.fullIn)} – ${this.formatTime12(s.fullOut)})`;
    }
    if (this.newReg.shiftMode === 'Absent') {
      return `${s.shiftName} · Marked Absent`;
    }
    if (this.newReg.shiftMode === 'Weekend') {
      return `${s.shiftName} · Weekend / Week Off`;
    }
    return `${s.shiftName} · Full Day (${this.formatTime12(s.fullIn)} – ${this.formatTime12(s.fullOut)})`;
  }

  protected applyRegShiftModeTimings(mode: 'FullDay' | 'HalfDay' | 'Present' | 'Absent' | 'Weekend'): void {
    this.newReg.shiftMode = mode;
    const s = this.getShiftProfileForReg(this.newReg.employeeId);
    const defaultReasons = ['Attendance Regularization', 'Half Day Attendance', 'Weekend / Day Off', 'Marked Absent', 'Marked Present'];
    if (mode === 'FullDay' || mode === 'Present') {
      this.newReg.inTime = s.fullIn;
      this.newReg.outTime = s.fullOut;
      if (!this.newReg.reason || defaultReasons.includes(this.newReg.reason)) {
        this.newReg.reason = mode === 'Present' ? 'Marked Present' : 'Attendance Regularization';
      }
    } else if (mode === 'HalfDay') {
      this.newReg.inTime = s.halfIn;
      this.newReg.outTime = s.halfOut;
      if (!this.newReg.reason || defaultReasons.includes(this.newReg.reason)) {
        this.newReg.reason = 'Half Day Attendance';
      }
    } else if (mode === 'Absent') {
      if (!this.newReg.reason || defaultReasons.includes(this.newReg.reason)) {
        this.newReg.reason = 'Marked Absent';
      }
    } else {
      if (!this.newReg.reason || defaultReasons.includes(this.newReg.reason)) {
        this.newReg.reason = 'Weekend / Day Off';
      }
    }
  }

  protected onRegShiftModeChange(mode: 'FullDay' | 'HalfDay' | 'Present' | 'Absent' | 'Weekend'): void {
    this.applyRegShiftModeTimings(mode);
  }

  protected openRegModal(): void {
    this.regLoaded = false;
    if (this.employees().length > 0 && !this.newReg.employeeId) {
      this.newReg.employeeId = this.selectedMusterEmpId() || this.employees()[0].id;
      this.newReg.employeeName = this.selectedEmployee()?.fullName || this.employees()[0].fullName;
    }
    if (!this.newReg.reason) {
      this.newReg.reason = 'Attendance Regularization';
    }
    this.applyRegShiftModeTimings(this.newReg.shiftMode || 'FullDay');
    this.showRegModal.set(true);
  }

  protected submitNewReg(): void {
    if (!this.newReg.employeeId || !this.newReg.reason) {
      this.toast.show('Please fill in required fields', 'danger');
      return;
    }

    const isNoTiming = this.newReg.shiftMode === 'Weekend' || this.newReg.shiftMode === 'Absent';
    const inTime = isNoTiming ? '00:00' : normalizeTime24h(this.newReg.inTime);
    const outTime = isNoTiming ? '00:00' : normalizeTime24h(this.newReg.outTime);
    if (!isNoTiming && (!inTime || !outTime)) {
      this.toast.show('Please select valid Check-In and Check-Out times', 'warning');
      return;
    }

    this.api
      .createRegularization({
        employeeId: this.newReg.employeeId,
        date: this.newReg.date,
        inTime,
        outTime,
        reason: this.newReg.reason,
        dayType: this.newReg.shiftMode,
      })
      .subscribe({
        next: (saved) => {
          this.showRegModal.set(false);
          this.newReg.reason = '';
          this.toast.show(
            saved.status === 'Approved'
              ? 'Attendance timing updated & applied directly!'
              : 'Regularization request submitted for HR approval!'
          );
          this.loadRegularizations();
          this.loadDailyAttendance();
          if (this.tab() === 'muster') {
            this.generateMuster();
          }
        },
        error: (err) => {
          this.toast.show(err?.error?.message || 'Failed to submit regularization request', 'danger');
        },
      });
  }

  protected regAction(r: Regularization, newStatus: 'Approved' | 'Rejected'): void {
    const action$ =
      newStatus === 'Approved'
        ? this.api.approveRegularization(r.id)
        : this.api.rejectRegularization(r.id);

    action$.subscribe({
      next: () => {
        this.loadRegularizations();
        this.toast.show(`Regularization request ${newStatus.toLowerCase()} successfully`);
        this.loadDailyAttendance();
        this.generateMuster();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, `Failed to ${newStatus.toLowerCase()} request`), 'danger');
      },
    });
  }
}
