import { CommonModule } from '@angular/common';
import { AfterViewInit, Component, ElementRef, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { formatDisplayDate, localIsoDate } from '../../core/utils/date.util';
import { ActivatedRoute } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api/api.service';
import { EmployeeLeaveBalanceSummary, EmployeeListItem, HolidayDto, LeaveBalance, LeaveRequest as ApiLeaveRequest } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { PermissionService } from '../../core/services/permission.service';
import { SessionService } from '../../core/services/session.service';
import { ToastService } from '../../core/services/toast.service';
import { UiService } from '../../core/services/ui.service';
import { NotificationStateService } from '../../core/services/notification-state.service';
import { ACCEPT_DOC_TYPES, validateDocumentFile } from '../../core/utils/file-validator';
import { extractApiError } from '../../core/utils/validation.util';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { NoAutofillDirective } from '../../shared/no-autofill.directive';
import { HALF_DAY_OPTIONS, halfDayLabel, summarizeLeaveHolidays } from '../../shared/leave-holiday.util';
import { serverSearch } from '../../core/server-search';
import { map } from 'rxjs';

interface LeaveRequest {
  apiId?: string;
  api?: ApiLeaveRequest;
  n: string;
  t: string;
  f: string;
  to: string;
  d: number;
  r: string;
  s: 'Pending' | 'Approved' | 'Rejected';
  decisionNote?: string | null;
  decidedAtUtc?: string | null;
}

interface LeaveType {
  id: string;
  name: string;
  days: number;
  paid: boolean;
  color: string;
  desc: string;
  credit: string;
  carryOn: boolean;
  /** Most days that move to the next year; null means all unused days. */
  carry: number | null;
}

/** The API keeps a number of days, and a year has no more than this, so it stands for "all unused days". */
const CARRY_ALL = 365;

/** Leave Management — ported from pages/leave.html. */
@Component({
  selector: 'app-leave',
  imports: [CommonModule, FormsModule, IconDirective, SelectComponent, TablePaginationComponent, NoAutofillDirective],
  template: `
    @if (isAdmin()) {
      <div class="card" style="margin-bottom: 16px; overflow: hidden; display: flex; flex-direction: column;">
        <div class="card-header" style="overflow: visible; flex-shrink: 0;">
          <div class="card-title">Leave Types</div>
          @if (perms.canCreate('Leave')) {
            <button class="btn btn-primary btn-sm" (click)="openType(null)">+ Add Leave Type</button>
          }
        </div>
        <div class="table-wrap" style="overflow-x: auto;">
          <table>
            <thead style="position: sticky; top: 0; z-index: 2; background: var(--surface, #fff);">
              <tr>
                <th>Leave Type</th>
                <th>Max Days/Year</th>
                <th>Credit</th>
                <th>Paid</th>
                <th>Description</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (lt of paginatedLeaveTypes(); track lt.id) {
                <tr>
                  <td>
                    <div style="display: flex; align-items: center; gap: 8px">
                      <span [style.background]="lt.color" style="width: 10px; height: 10px; border-radius: 50%; display: inline-block; flex-shrink: 0"></span>
                      <span style="font-weight: 600; font-size: 13px">{{ lt.name }}</span>
                    </div>
                  </td>
                  <td>
                    @if (!lt.paid) {
                      <span style="font-weight: 700; color: #059669;">No limit</span>
                    } @else {
                      <span style="font-weight: 600">{{ lt.days }}</span> days
                    }
                  </td>
                  <td style="font-size: 12.5px">
                    @if (lt.paid) {
                      {{ creditLabel(lt) }}
                    } @else {
                      —
                    }
                  </td>
                  <td><span class="badge" [class]="lt.paid ? 'badge-success' : 'badge-warning'">{{ lt.paid ? 'Paid' : 'Unpaid' }}</span></td>
                  <td style="font-size: 13px; color: var(--muted)">{{ lt.desc }}</td>
                  <td>
                    <div style="display: flex; gap: 4px">
                      @if (perms.canEdit('Leave')) {
                        <button class="btn btn-ghost btn-sm" data-tooltip="Edit" (click)="openType(lt.id)"><span [appIcon]="'edit'"></span></button>
                      }
                      @if (perms.canDelete('Leave')) {
                        <button class="btn btn-ghost btn-sm" data-tooltip="Delete" style="color: var(--danger)" (click)="deleteType(lt.id)">
                          <span [appIcon]="'trash'"></span>
                        </button>
                      }
                    </div>
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="6" style="text-align: center; padding: 24px; color: var(--muted);">
                    No leave types configured. Click "+ Add Leave Type" to create one.
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <app-table-pagination [total]="leaveTypes().length" [page]="typesPage()" (pageChange)="typesPage.set($event)" />
      </div>

      <!-- Employee Leave Balances & Adjustments -->
      <div class="card" style="margin-bottom: 16px; overflow: visible; display: flex; flex-direction: column;">
        <div class="card-header" style="overflow: visible; flex-wrap: wrap; gap: 8px;">
          <div>
            <div class="card-title">Leave Balances &amp; Adjustments</div>
            <div style="font-size: 12px; color: var(--muted);">View employee leave quotas &amp; manually credit or deduct leave days.</div>
          </div>
          <div style="display: flex; gap: 8px; flex-wrap: wrap; align-items: center;">
            <app-select
              width="104px"
              [options]="balanceYearSelectOptions()"
              [value]="balanceYear()"
              (valueChange)="balanceYear.set($event); loadLeaveBalances()"
            />
            <app-select [options]="balanceEmpOptions()" [value]="balanceFilterEmpId()" (valueChange)="balanceFilterEmpId.set($event); loadLeaveBalances()" width="210px" />
            @if (perms.canEdit('Leave')) {
              <button type="button" class="btn btn-primary btn-sm" (click)="openAdjustModal()">+ Adjust Balance</button>
            }
          </div>
        </div>
        <div class="table-wrap" style="overflow-x: auto;">
          <table>
            <thead>
              <tr>
                <th>Employee</th>
                <th>Department</th>
                <th>Leave Balances (Remaining / Total)</th>
                <th style="text-align: right;">Action</th>
              </tr>
            </thead>
            <tbody>
              @for (row of employeeBalances(); track row.employeeId) {
                <tr>
                  <td style="font-weight: 600;">
                    {{ row.fullName }}
                    <span style="font-size: 11px; color: var(--muted);">({{ row.employeeCode }})</span>
                  </td>
                  <td><span class="badge badge-info">{{ row.department }}</span></td>
                  <td>
                    <div style="display: flex; flex-wrap: wrap; gap: 6px;">
                      @for (b of row.balances; track b.type) {
                        @let isUnlim = !!b.isUnlimited || b.isPaid === false || b.type.toLowerCase().includes('unpaid');
                        @let exhausted = !isUnlim && b.balance <= 0;
                        <span
                          class="badge"
                          [style.background]="exhausted ? 'var(--danger-soft)' : 'var(--success-soft)'"
                          [style.border]="exhausted ? '1px solid rgba(239, 68, 68, 0.35)' : '1px solid rgba(16, 185, 129, 0.35)'"
                          [style.color]="exhausted ? 'var(--danger-text)' : 'var(--success-text)'"
                          style="font-size: 11.5px; padding: 3px 8px;"
                          [title]="isUnlim ? ('Unlimited (Salary deducted per day) | Used: ' + b.used) : ('Base: ' + (b.baseQuota ?? b.total) + ' | Credited so far: ' + (b.credited ?? b.total) + ' | Carried forward: ' + (b.carriedForward ?? 0) + ' | Adj: ' + (b.adjustments ?? 0) + ' | Used: ' + b.used)"
                        >
                          <span [style.background]="b.color" style="width: 7px; height: 7px; border-radius: 50%; display: inline-block; margin-right: 4px;"></span>
                          {{ b.type }}:
                          @if (isUnlim) {
                            <strong>No limit</strong> ({{ b.used }} used)
                          } @else {
                            <strong>{{ b.balance }}</strong> / {{ b.total }}
                            @if ((b.adjustments ?? 0) !== 0) {
                              <span style="color: var(--p); font-weight: 700;">({{ (b.adjustments ?? 0) > 0 ? '+' + b.adjustments : b.adjustments }})</span>
                            }
                          }
                        </span>
                      }
                    </div>
                  </td>
                  <td style="text-align: right;">
                    @if (perms.canEdit('Leave')) {
                      @if (!session.isOwnRequest(row.employeeId)) {
                        <button type="button" class="btn btn-outline btn-sm" (click)="openAdjustModal(row.employeeId)">Adjust</button>
                      } @else {
                        <span style="font-size: 12px; color: var(--muted);">Someone else must change this</span>
                      }
                    }
                  </td>
                </tr>
              } @empty {
                <tr>
                  <td colspan="4" style="text-align: center; padding: 20px; color: var(--muted);">
                    No employee leave balance records found.
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </div>
    }

    <div class="card" style="overflow: hidden; display: flex; flex-direction: column;">
      <div class="card-header" style="margin-bottom: 0; flex-wrap: wrap; gap: 8px; overflow: visible; position: relative; z-index: 30; flex-shrink: 0; padding-bottom: 10px; border-bottom: 1px solid var(--border);">
        <div class="card-title">All Leave Requests</div>
        <div style="display: flex; gap: 8px; flex-wrap: wrap; align-items: center; overflow: visible; position: relative; z-index: 30;">
          <!-- Instant Search Box with Icon, Clear Button, and Anti-Autofill -->
          <div style="position: relative; display: flex; align-items: center;">
            <span style="position: absolute; left: 10px; color: var(--muted); pointer-events: none; display: flex;">
              <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2"><circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/></svg>
            </span>
            <input 
              #searchInput
              type="search" 
              id="leave_search_filter_query"
              name="leave_search_filter_query"
              class="form-control" 
              placeholder="Search employee, type, reason..." 
              style="width: 230px; font-size: 12px; padding: 6px 28px 6px 30px;"
              [value]="search()"
              (input)="onSearchInput($any($event.target).value)"
              (change)="onSearchInput($any($event.target).value)"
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
            @if (search()) {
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

          <app-select [options]="typeOptions()" [value]="typeFilter()" (valueChange)="typeFilter.set($event); requestsPage.set(1)" width="150px" />
          <app-select [options]="statusFilterOptions" [value]="statusFilter()" (valueChange)="statusFilter.set($event); requestsPage.set(1)" width="125px" />

          @if (search() || typeFilter() || statusFilter()) {
            <button class="btn btn-ghost btn-sm" (click)="clearAllFilters()" style="font-size: 12px; color: var(--muted); text-decoration: underline;">
              Clear Filters
            </button>
          }
          @if (!isSuperAdmin() && perms.canCreate('Leave')) {
            <button class="btn btn-primary btn-sm" style="margin-left: 4px; white-space: nowrap;" (click)="openApplyModal()">+ Apply Leave</button>
          }
        </div>
      </div>
      <div class="table-wrap" style="position: relative; z-index: 1; overflow-x: auto;">
        <table>
          <thead style="position: sticky; top: 0; z-index: 2; background: var(--surface, #fff);">
            <tr>
              <th>Employee</th>
              <th>Type</th>
              <th class="leave-col-from">From</th>
              <th class="leave-col-to">To</th>
              <th>Days</th>
              <th class="leave-col-reason">Reason</th>
              <th>Status</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            @for (r of paginatedRequests(); track r.apiId || ($index + '-' + r.n + '-' + r.f)) {
              <tr>
                <td>
                  <div class="table-avatar">
                    <div class="avatar-placeholder avatar">{{ initials(r.n) }}</div>
                    <span style="font-weight: 600; font-size: 13px">{{ r.n }}</span>
                  </div>
                </td>
                <td><span class="badge badge-primary">{{ r.t }}</span></td>
                <td class="leave-col-from">{{ r.f }}</td>
                <td class="leave-col-to">{{ r.to }}</td>
                <td>
                  {{ r.d }}
                  @if (r.api?.isHalfDay) {
                    <span style="font-size: 11.5px; color: var(--muted)">({{ halfLabel(r.api?.halfDaySession) }})</span>
                  }
                </td>
                <td class="leave-col-reason" style="font-size: 13px; color: var(--muted)">{{ r.r }}</td>
                <td><span class="badge" [class]="leaveClass(r.s)">{{ r.s }}</span></td>
                <td>
                  <div style="display: flex; gap: 6px">
                    <button class="btn btn-ghost btn-sm" data-tooltip="View" (click)="view(r)"><span [appIcon]="'eye'"></span></button>
                    @if (canEditRequest(r)) {
                      <button class="btn btn-ghost btn-sm" data-tooltip="Edit" aria-label="Edit leave" (click)="openEditRequest(r)"><span [appIcon]="'edit'"></span></button>
                    }
                    @if (r.s === 'Pending') {
                      @if (!session.isOwnRequest(r.api?.employeeId)) {
                        <button class="tbl-btn success" data-tooltip="Approve" (click)="action(r, 'Approved')"><span [appIcon]="'check'"></span></button>
                      }
                      <button class="tbl-btn danger" data-tooltip="Reject" (click)="promptReject(r)"><span [appIcon]="'x'"></span></button>
                    }
                  </div>
                </td>
              </tr>
            } @empty {
              <tr>
                <td colspan="8" style="text-align: center; padding: 36px 20px; color: var(--muted);">
                  <div style="display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px;">
                    <div style="font-size: 13px; font-weight: 500;">
                      @if (search() || typeFilter() || statusFilter()) {
                        No leave requests found matching filters.
                      } @else {
                        No leave requests found.
                      }
                    </div>
                    @if (search() || typeFilter() || statusFilter()) {
                      <button 
                        type="button" 
                        class="btn btn-outline btn-sm btn-auto" 
                        style="width: auto !important; height: auto !important; padding: 6px 14px !important; font-size: 12px; margin-top: 4px; display: inline-flex; align-items: center; gap: 6px;"
                        (click)="clearAllFilters()"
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
      <app-table-pagination [total]="filtered().length" [page]="requestsPage()" (pageChange)="requestsPage.set($event)" />
    </div>

    <!-- View Modal -->
    @if (ui.isOpen('leaveViewModal')) {
      <div class="modal-overlay open" (click)="ui.onOverlayClick($event, 'leaveViewModal')">
        <div class="modal" style="max-width: 600px; width: 100%" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div>
              <div class="card-title" style="font-size: 14px">{{ viewTarget()?.n }} — Leave Request</div>
              <div class="card-subtitle">{{ viewTarget()?.t }} Leave - {{ viewTarget()?.d }} day(s)</div>
            </div>
            <button class="btn btn-ghost btn-sm" (click)="ui.close('leaveViewModal')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            @if (viewTarget(); as r) {
              <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 10px">
                @for (f of viewFields(r); track f[0]) {
                  <div style="background: var(--bg); border-radius: 8px; padding: 10px" [style.grid-column]="f[0].includes('Reason') ? '1 / -1' : 'auto'">
                    <div style="font-size: 13px; color: var(--muted); font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; margin-bottom: 4px">
                      {{ f[0] }}
                    </div>
                    <div style="font-size: 13px; font-weight: 400; color: var(--text)">{{ f[1] }}</div>
                  </div>
                }
              </div>
              <div style="margin-top: 12px; display: flex; align-items: center; justify-content: space-between; padding: 12px; background: var(--bg); border-radius: 8px">
                <span style="font-size: 12px; font-weight: 600">Status</span>
                <span class="badge" [class]="leaveClass(r.s)" style="font-size: 12px">{{ r.s }}</span>
              </div>
              @if (r.s === 'Pending' && (perms.canEdit('Leave') || perms.canEdit('Approvals'))) {
                <div class="modal-footer" style="padding: 12px 0 0; border-top: 1px solid var(--border); margin-top: 12px">
                  @if (!session.isOwnRequest(r.api?.employeeId)) {
                    <button class="btn btn-success" (click)="action(r, 'Approved'); ui.close('leaveViewModal')">
                      <span [appIcon]="'check'"></span> Approve
                    </button>
                  } @else {
                    <span class="own-request" style="font-size: 12px; color: var(--muted)">Someone else must approve this</span>
                  }
                  <button class="btn btn-danger" (click)="promptReject(r); ui.close('leaveViewModal')">
                    <span [appIcon]="'x'"></span> Reject
                  </button>
                </div>
              }
            }
          </div>
        </div>
      </div>
    }

    <!-- Reject Reason Modal -->
    @if (ui.isOpen('leaveRejectModal')) {
      <div class="modal-overlay open" (click)="ui.onOverlayClick($event, 'leaveRejectModal')">
        <div class="modal" style="max-width: 480px; width: 100%" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div>
              <div class="card-title" style="font-size: 14px; color: var(--danger)">Reject Leave Request</div>
              <div class="card-subtitle">
                {{ rejectTarget()?.n }} · {{ rejectTarget()?.t }} ({{ rejectTarget()?.d }} day{{ rejectTarget()?.d === 1 ? '' : 's' }})
              </div>
            </div>
            <button class="btn btn-ghost btn-sm" (click)="ui.close('leaveRejectModal')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div style="background: var(--bg); border-radius: 8px; padding: 12px; margin-bottom: 14px; font-size: 13px">
              <div style="display: flex; justify-content: space-between; margin-bottom: 4px">
                <span style="color: var(--muted)">Dates:</span>
                <span style="font-weight: 600">{{ rejectTarget()?.f }} – {{ rejectTarget()?.to }}</span>
              </div>
              <div style="display: flex; justify-content: space-between">
                <span style="color: var(--muted)">Employee Reason:</span>
                <span style="font-weight: 600">{{ rejectTarget()?.r }}</span>
              </div>
            </div>

            <div class="form-group">
              <label class="form-label">
                Reason for Rejection <span style="color: var(--danger)">*</span>
              </label>
              <textarea
                class="form-control"
                [class.is-invalid]="!!rejectionReasonError()"
                rows="3"
                placeholder="State the mandatory reason for rejecting this leave request..."
                [value]="rejectionReason()"
                (input)="rejectionReason.set($any($event.target).value); rejectionReasonError.set('')"
              ></textarea>
              @if (rejectionReasonError()) {
                <div style="font-size: 11px; color: var(--danger); margin-top: 4px; font-weight: 500">
                  {{ rejectionReasonError() }}
                </div>
              }
              <div style="font-size: 11px; color: var(--muted); margin-top: 4px">
                This rejection reason will be saved in the database and visible to the employee.
              </div>
            </div>
          </div>
          <div class="modal-footer">
            <button class="btn btn-outline" [disabled]="isRejecting()" (click)="ui.close('leaveRejectModal')">Cancel</button>
            <button class="btn btn-danger" [disabled]="isRejecting()" (click)="confirmReject()">
              {{ isRejecting() ? 'Rejecting...' : 'Confirm Rejection' }}
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Leave Type Modal -->
    @if (ui.isOpen('ltModal')) {
      <div class="modal-overlay open" (click)="ui.onOverlayClick($event, 'ltModal')">
        <div class="modal" style="max-width: 460px" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700">{{ typeForm().id ? 'Edit Leave Type' : 'Add Leave Type' }}</div>
            <button class="btn btn-ghost btn-sm" (click)="ui.close('ltModal')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="overflow: visible">
            <div class="grid-2">
              <div class="form-group" style="grid-column: 1/-1">
                <label class="form-label">Leave Type Name <span style="color: var(--danger)">*</span></label>
                <input class="form-control" placeholder="e.g. Casual Leave" [value]="typeForm().name" (input)="patchType('name', $any($event.target).value)" />
              </div>
              <div class="form-group" style="overflow: visible">
                <label class="form-label">Credit</label>
                <app-select [options]="creditOptions" [value]="typeForm().credit" [disabled]="!typeForm().paid" (valueChange)="patchTypeCredit($event)" width="100%" />
              </div>
              <div class="form-group" style="overflow: visible">
                <label class="form-label">Paid Leave</label>
                <app-select [options]="paidOptions" [value]="typeForm().paid ? 'yes' : 'no'" (valueChange)="patchTypePaid($event)" width="100%" />
              </div>
              <div class="form-group" style="grid-column: 1/-1">
                <label class="form-label">Days @if (typeForm().paid) { <span style="color: var(--danger)">*</span> }</label>
                @if (typeForm().paid) {
                  <input class="form-control" type="number" min="0" [step]="typeForm().credit === 'Monthly' ? 0.25 : 1" [placeholder]="typeForm().credit === 'Monthly' ? 'Days each month, e.g. 1' : 'Days each year, e.g. 12'" [value]="typeDays()" (input)="patchTypeDays($any($event.target).value)" />
                } @else {
                  <input class="form-control" type="text" value="No limit" readonly style="background: var(--success-soft); color: var(--success-text); font-weight: 600;" />
                }
              </div>
              @if (typeForm().paid) {
                <div class="form-group" style="grid-column: 1/-1">
                  <label style="display: inline-flex; align-items: center; gap: 8px; font-size: 13.5px; font-weight: 600; cursor: pointer;">
                    <input type="checkbox" [checked]="typeForm().carryOn" (change)="patchCarryOn($any($event.target).checked)" />
                    Carry forward unused leave to the next year
                  </label>
                  @if (typeForm().carryOn) {
                    <label class="form-label" for="carryLimit" style="margin-top: 10px;">Most days to carry forward (optional)</label>
                    <input id="carryLimit" class="form-control" type="number" min="0.5" max="365" step="0.5" placeholder="All unused days" [value]="typeForm().carry ?? ''" (input)="patchCarry($any($event.target).value)" />
                  }
                </div>
                <div style="grid-column: 1/-1; font-size: 12px; color: var(--muted); margin: -4px 0 12px;">{{ creditHelp() }}</div>
              }
              <div class="form-group">
                <label class="form-label">Color</label>
                <input class="form-control" type="color" style="height: 38px; padding: 2px 6px; cursor: pointer" [value]="typeForm().color" (input)="patchType('color', $any($event.target).value)" />
              </div>
              <div class="form-group" style="grid-column: 1/-1">
                <label class="form-label">Description</label>
                <textarea class="form-control" rows="2" placeholder="Brief description..." [value]="typeForm().desc" (input)="patchType('desc', $any($event.target).value)"></textarea>
              </div>
            </div>
          </div>
          <div class="modal-footer">
            <button class="btn btn-outline" (click)="ui.close('ltModal')">Cancel</button>
            <button class="btn btn-primary" (click)="saveType()"><span [appIcon]="'check'"></span> Save</button>
          </div>
        </div>
      </div>
    }

    <!-- Apply Modal -->
    @if (ui.isOpen('applyModal')) {
      <div class="modal-overlay open" (click)="ui.onOverlayClick($event, 'applyModal')">
        <div class="modal" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700">{{ editingRequest() ? 'Edit Leave' : 'Apply for Leave' }}</div>
            <button class="btn btn-ghost btn-sm" (click)="ui.close('applyModal')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            @if (editingRequest()?.s === 'Approved') {
              <div style="background: var(--warning-soft, #fef3c7); color: var(--warning-text, #92400e); border-radius: 8px; padding: 10px 12px; margin-bottom: 12px; font-size: 12.5px; font-weight: 600;">
                This leave is approved. After saving it is pending again, and the days go back to the balance until it is approved.
              </div>
            }
            <div class="form-group">
              <label class="form-label">Employee / Applicant <span style="color: var(--danger)">*</span></label>
              @if (editingRequest(); as editing) {
                <input class="form-control" type="text" [value]="editing.n" readonly style="background: var(--bg); cursor: not-allowed; font-weight: 600;" />
              } @else if (isAdmin()) {
                <app-select
                  [options]="applyEmpOptions()"
                  [value]="applyEmployeeId()"
                  (valueChange)="onApplyEmployeeChange($event)"
                  width="100%"
                />
              } @else {
                <input
                  class="form-control"
                  type="text"
                  [value]="applicantName()"
                  readonly
                  style="background: var(--bg); cursor: not-allowed; font-weight: 600;"
                />
              }
            </div>
            @if (selectedApplyBalances().length > 0) {
              <div style="display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 12px;">
                @for (b of selectedApplyBalances(); track b.type) {
                  @let isUnlim = !!b.isUnlimited || b.isPaid === false || b.type.toLowerCase().includes('unpaid');
                  @let exhausted = !isUnlim && b.balance <= 0;
                  <span
                    class="badge"
                    [style.background]="exhausted ? 'var(--danger-soft)' : 'var(--success-soft)'"
                    [style.color]="exhausted ? 'var(--danger-text)' : 'var(--success-text)'"
                    [style.border]="exhausted ? '1px solid rgba(239, 68, 68, 0.35)' : '1px solid rgba(16, 185, 129, 0.35)'"
                    style="font-size: 11px; padding: 3px 8px; border-radius: 999px; font-weight: 600;"
                  >
                    {{ b.type }}: {{ isUnlim ? 'Unlimited' : (exhausted ? '0 left (Exhausted)' : b.balance + ' left') }}
                  </span>
                }
              </div>
            }
            <div class="form-group">
              <label class="form-label">Leave Type <span style="color: var(--danger)">*</span></label>
              <app-select [options]="applyTypeOptions()" [value]="applyType()" (valueChange)="applyType.set($event)" width="100%" />
              @if (applyTypeOptions().length === 0) {
                <div style="font-size: 11.5px; color: var(--danger); margin-top: 4px; font-weight: 600;">
                  All paid leave quotas for this employee are exhausted.
                </div>
              }
            </div>
          <div class="grid-2">
            <div class="form-group">
              <label class="form-label">From Date <span style="color: var(--danger)">*</span></label>
              <input 
                class="form-control" 
                type="date" 
                [value]="applyFrom()" 
                [min]="isAdmin() ? '' : todayIso"
                (input)="onFromDateChange($any($event.target).value)" 
              />
            </div>
            <div class="form-group">
              <label class="form-label">To Date <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="date" [value]="applyTo()" [min]="applyFrom()" (input)="applyTo.set($any($event.target).value)" />
            </div>
          </div>
            @if (applyFrom() === applyTo() && holidaySummary().leaveDays > 0) {
              <div class="form-group">
                <label class="form-label">Duration</label>
                <app-select [options]="halfDayOptions" [value]="half()" (valueChange)="half.set($event)" width="100%" />
              </div>
            }
          @if (holidaySummary().allHolidays) {
            <div style="background: rgba(239,68,68,0.08); border: 1px solid rgba(239,68,68,0.35); border-radius: 8px; padding: 10px 12px; margin-bottom: 12px; font-size: 12px; color: var(--danger-text, #b91c1c); font-weight: 600;">
              Cannot apply: All selected dates are already company holiday(s) ({{ holidaySummary().overlappingHolidayLabels.join(', ') }}).
            </div>
          } @else if (calculatedDays() > 0) {
            <div style="font-size: 12px; color: var(--p); font-weight: 600; margin-bottom: 12px; display: flex; align-items: center; gap: 6px; flex-wrap: wrap;">
              <span [appIcon]="'clock'"></span>
              <span>Duration: {{ calculatedDays() }} working day(s)</span>
              @if (holidaySummary().weekOffDays > 0) {
                <span style="color: var(--muted); font-weight: 500;">({{ holidaySummary().weekOffDays }} weekly off(s) not counted)</span>
              }
              @if (holidaySummary().holidayDays > 0) {
                <span style="color: var(--muted); font-weight: 500;">({{ holidaySummary().holidayDays }} holiday day(s) excluded: {{ holidaySummary().overlappingHolidayLabels.join(', ') }})</span>
              }
            </div>
          }
          @if (applyFrom() < todayIso) {
            <div style="font-size: 12px; color: var(--warning-text, #92400e); font-weight: 600; margin-bottom: 12px;">
              This is a past date. Say why it is recorded late in the reason.
            </div>
          }
          <div class="form-group">
            <label class="form-label">Reason <span style="color: var(--danger)">*</span></label>
            <textarea class="form-control" rows="3" maxlength="500" placeholder="Reason for leave..." [value]="applyReason()" (input)="applyReason.set($any($event.target).value)"></textarea>
          </div>
          <div class="form-group">
            <label class="form-label">Attach Document (optional)</label>
            <input class="form-control" type="file" [accept]="acceptDocTypes" (change)="onAttachmentSelected($event)" />
            <div style="font-size: 11px; color: var(--muted); margin-top: 3px;">Allowed: PDF, JPG, PNG (Max 2MB)</div>
          </div>
        </div>
        <div class="modal-footer">
          <button class="btn btn-outline" (click)="ui.close('applyModal')">Cancel</button>
          <button class="btn btn-primary" (click)="submitApply()">{{ editingRequest() ? 'Save Changes' : 'Submit Request' }}</button>
        </div>
      </div>
    </div>
    }

    <!-- Adjust Leave Balance Modal -->
    @if (showAdjustModal()) {
      <div class="modal-overlay open" (click)="showAdjustModal.set(false)">
        <div class="modal" style="max-width: 460px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.05rem; font-weight: 700;">Adjust Employee Leave Balance</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="showAdjustModal.set(false)"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Employee *</label>
              <app-select
                width="100%"
                placeholder="Select Employee"
                [options]="adjustEmpOptions()"
                [(ngModel)]="adjustForm.employeeId"
              />
            </div>
            <div class="grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Leave Type *</label>
                <app-select
                  width="100%"
                  placeholder="Select Leave Type"
                  [options]="adjustLeaveTypeOptions()"
                  [(ngModel)]="adjustForm.leaveTypeId"
                />
              </div>
              <div class="form-group">
                <label class="form-label">Year *</label>
                <input class="form-control" type="number" min="2020" max="2100" [(ngModel)]="adjustForm.year" />
              </div>
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Days to Add (+) or Deduct (-) *</label>
              <input class="form-control" type="number" min="-365" max="365" [(ngModel)]="adjustForm.days" placeholder="e.g. 2 or -1" />
              <div style="font-size: 11px; color: var(--muted); margin-top: 3px;">Use positive numbers (e.g. 2) to grant extra days or negative (e.g. -1) to deduct.</div>
            </div>
            <div class="form-group">
              <label class="form-label">Reason *</label>
              <textarea class="form-control" rows="2" maxlength="500" [(ngModel)]="adjustForm.reason" placeholder="e.g. Carry forward from last year or comp-off grant"></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="showAdjustModal.set(false)">Cancel</button>
            <button type="button" class="btn btn-primary" (click)="submitBalanceAdjustment()">Save Adjustment</button>
          </div>
        </div>
      </div>
    }

    <!-- Company Holidays Section (moved from Company page) -->
    <div id="company-holidays" class="card" style="margin-top: 16px; overflow: hidden; display: flex; flex-direction: column;">
      <div class="card-header" style="overflow: visible; flex-shrink: 0;">
        <div>
          <div class="card-title">Company Holidays ({{ holidays().length }})</div>
          <div style="font-size: 12px; color: var(--muted);">New holidays apply to all active employees by default unless filtered by department or location.</div>
        </div>
        @if (isAdmin() && perms.canCreate('Leave')) {
          <button class="btn btn-primary btn-sm" (click)="openHolidayModal(null)">+ Add Holiday</button>
        }
      </div>
      <div class="table-wrap" style="overflow-x: auto;">
        <table>
          <thead>
            <tr>
              <th>Holiday</th>
              <th>Date</th>
              <th>Applies To</th>
              <th>Description</th>
              @if (isAdmin()) {
                <th>Actions</th>
              }
            </tr>
          </thead>
          <tbody>
            @for (h of holidays(); track h.id) {
              <tr>
                <td style="font-weight: 600;">{{ h.name }}</td>
                <td>{{ h.dayLabel }} ({{ showDate(h.date) }})</td>
                <td>
                  @if (h.departmentName || h.location || h.branchName) {
                    <span class="badge badge-info">
                      {{ holidayScopeLabel(h) }}
                    </span>
                  } @else {
                    <span class="badge badge-success">All Active Employees</span>
                  }
                </td>
                <td style="font-size: 12.5px; color: var(--muted);">{{ h.description || '—' }}</td>
                @if (isAdmin()) {
                  <td>
                    <div style="display: flex; gap: 4px;">
                      @if (perms.canEdit('Leave')) {
                        <button class="btn btn-ghost btn-sm" title="Edit" (click)="openHolidayModal(h)"><span [appIcon]="'edit'"></span></button>
                      }
                      @if (perms.canDelete('Leave')) {
                        <button class="btn btn-ghost btn-sm text-danger" title="Delete" (click)="deleteHolidayItem(h)"><span [appIcon]="'trash'"></span></button>
                      }
                    </div>
                  </td>
                }
              </tr>
            } @empty {
              <tr>
                <td [attr.colspan]="isAdmin() ? 5 : 4" style="text-align: center; padding: 24px; color: var(--muted);">
                  No holidays configured yet.
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    </div>

    @if (showHolidayModal()) {
      <div class="modal-overlay open" (click)="showHolidayModal.set(false)">
        <div class="modal" style="max-width: 500px; width: 100%;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div class="modal-title">{{ editingHolidayId() ? 'Edit Holiday' : 'Add Holiday' }}</div>
            <button aria-label="Close" type="button" class="btn btn-ghost btn-sm" (click)="showHolidayModal.set(false)">✕</button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Holiday Name *</label>
              <input class="form-control" type="text" [(ngModel)]="holidayForm.name" placeholder="e.g. Republic Day" />
            </div>
            <div class="grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Start Date *</label>
                <input class="form-control" type="date" [(ngModel)]="holidayForm.date" />
              </div>
              <div class="form-group">
                <label class="form-label">End Date (optional)</label>
                <input class="form-control" type="date" [(ngModel)]="holidayForm.endDate" />
              </div>
            </div>
            <div class="grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Department (optional)</label>
                <select class="form-control" [(ngModel)]="holidayForm.departmentId">
                  <option value="">All Departments</option>
                  @for (d of holidayDeptOptions(); track d.v) {
                    <option [value]="d.v">{{ d.l }}</option>
                  }
                </select>
              </div>
              <div class="form-group">
                <label class="form-label">Location / City (optional)</label>
                <input class="form-control" type="text" [(ngModel)]="holidayForm.location" placeholder="All Locations (e.g. Mumbai)" />
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Description</label>
              <textarea class="form-control" rows="2" [(ngModel)]="holidayForm.description" placeholder="Optional holiday note..."></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="showHolidayModal.set(false)" [disabled]="savingHoliday()">Cancel</button>
            <button type="button" class="btn btn-primary" (click)="saveHolidayItem()" [disabled]="savingHoliday()">
              {{ savingHoliday() ? 'Saving...' : 'Save Holiday' }}
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      thead th,
      tbody td {
        white-space: nowrap;
      }
      @media (max-width: 600px) {
        .leave-col-from,
        .leave-col-to,
        .leave-col-reason {
          display: none;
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
    `,
  ],
})
export class LeaveComponent implements OnInit, AfterViewInit {
  @ViewChild('searchInput') set searchInputSetter(ref: ElementRef<HTMLInputElement> | undefined) {
    this.searchInputRef = ref;
    if (ref?.nativeElement && !this.search()) {
      ref.nativeElement.value = '';
      setTimeout(() => {
        if (ref?.nativeElement && !this.search()) {
          ref.nativeElement.value = '';
        }
      }, 50);
      setTimeout(() => {
        if (ref?.nativeElement && !this.search()) {
          ref.nativeElement.value = '';
        }
      }, 250);
    }
  }
  searchInputRef?: ElementRef<HTMLInputElement>;

  protected readonly ui = inject(UiService);
  protected readonly perms = inject(PermissionService);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(SessionService);
  private readonly api = inject(ApiService);
  private readonly notifState = inject(NotificationStateService);
  private readonly route = inject(ActivatedRoute);
  private readonly confirmDialog = inject(ConfirmDialogService);

  private readonly role = this.session.activeRole();
  protected readonly isAdmin = signal(this.role === 'Super Admin' || this.role === 'Company Admin' || this.role === 'HR Manager');
  protected readonly isSuperAdmin = signal(this.role === 'Super Admin');

  protected readonly applicantName = computed(() => {
    const user = this.session.user();
    return user?.name || (this.role === 'HR Manager' ? 'Priya Sharma (HR Executive)' : 'HR Manager');
  });

  protected readonly search = signal('');
  protected readonly typeFilter = signal('');
  protected readonly statusFilter = signal('');

  protected readonly statusFilterOptions: SelectOption[] = [
    { v: '', l: 'All Status' },
    { v: 'Pending', l: 'Pending' },
    { v: 'Approved', l: 'Approved' },
    { v: 'Rejected', l: 'Rejected' },
  ];

  protected readonly paidOptions: SelectOption[] = [
    { v: 'yes', l: 'Yes - Paid' },
    { v: 'no', l: 'No - Unpaid' },
  ];

  protected readonly requests = signal<LeaveRequest[]>([]);
  protected readonly leaveTypes = signal<LeaveType[]>([]);
  protected readonly typesPage = signal(1);
  protected readonly paginatedLeaveTypes = computed(() => paginateSlice(this.leaveTypes(), this.typesPage()));
  protected readonly employees = signal<EmployeeListItem[]>([]);
  protected readonly employeeBalances = signal<EmployeeLeaveBalanceSummary[]>([]);
  protected readonly balanceYear = signal<number>(new Date().getFullYear());
  protected readonly balanceFilterEmpId = signal<string>('');
  protected readonly showAdjustModal = signal(false);
  protected adjustForm = {
    employeeId: '',
    leaveTypeId: '',
    year: new Date().getFullYear(),
    days: 1,
    reason: '',
  };

  protected readonly balanceYearOptions = computed<number[]>(() => {
    const cur = new Date().getFullYear();
    return [cur - 1, cur, cur + 1];
  });

  protected readonly balanceYearSelectOptions = computed<SelectOption[]>(() =>
    this.balanceYearOptions().map((y) => ({ v: y, l: String(y) })),
  );

  protected readonly balanceEmpOptions = computed<SelectOption[]>(() => [
    { v: '', l: 'All Employees' },
    ...this.employees().map((e) => ({ v: e.id, l: `${e.fullName} (${e.employeeCode})` })),
  ]);

  protected readonly applyEmpOptions = computed<SelectOption[]>(() =>
    this.employees().map((e) => ({ v: e.id, l: `${e.fullName} (${e.employeeCode})` })),
  );

  protected readonly adjustEmpOptions = computed<SelectOption[]>(() => [
    { v: '', l: 'Select Employee' },
    ...this.adjustableEmployees().map((e) => ({ v: e.id, l: `${e.fullName} (${e.employeeCode})` })),
  ]);

  /** HR cannot change their own balance, so they are not offered in the list. */
  private adjustableEmployees() {
    return this.employees().filter((e) => !this.session.isOwnRequest(e.id));
  }

  protected readonly adjustLeaveTypeOptions = computed<SelectOption[]>(() => [
    { v: '', l: 'Select Leave Type' },
    ...this.leaveTypes().map((lt) => ({ v: lt.id, l: lt.name })),
  ]);

  // Dynamically populated options from live leave types
  protected readonly typeOptions = computed<SelectOption[]>(() => [
    { v: '', l: 'All Types' },
    ...this.leaveTypes().map((t) => ({ v: t.name, l: t.name })),
  ]);

  protected readonly applyTypeOptions = computed<SelectOption[]>(() => {
    const bals = this.selectedApplyBalances();
    return this.leaveTypes()
      .filter((t) => {
        if (!t.paid || t.name.toLowerCase().includes('unpaid') || t.id === this.editingRequest()?.api?.leaveTypeId) return true;
        const match = bals.find((b) => b.type.toLowerCase() === t.name.toLowerCase());
        return match ? match.balance > 0 : t.days > 0;
      })
      .map((t) => {
        const isUnlimited = !t.paid || t.name.toLowerCase().includes('unpaid');
        const match = bals.find((b) => b.type.toLowerCase() === t.name.toLowerCase());
        const suffix = isUnlimited
          ? 'No limit — salary cut/day'
          : `${match ? match.balance : t.days}d available`;
        return {
          v: t.name,
          l: `${t.name} (${suffix})`,
          bg: 'var(--success-soft)',
          color: 'var(--success-text)',
        };
      });
  });

  protected readonly selectedApplyBalances = signal<LeaveBalance[]>([]);
  protected readonly holidays = signal<HolidayDto[]>([]);
  protected readonly holidayDeptOptions = signal<SelectOption[]>([]);
  protected readonly showHolidayModal = signal(false);
  protected readonly savingHoliday = signal(false);
  protected readonly editingHolidayId = signal<string | null>(null);
  protected holidayForm = {
    name: '',
    date: new Date().toISOString().split('T')[0],
    endDate: '',
    departmentId: '',
    location: '',
    description: '',
  };

  protected readonly typeForm = signal<LeaveType>(this.newType());
  protected readonly viewTarget = signal<LeaveRequest | null>(null);
  protected readonly rejectTarget = signal<LeaveRequest | null>(null);
  protected readonly rejectionReason = signal('');
  protected readonly rejectionReasonError = signal('');
  protected readonly isRejecting = signal(false);

  protected readonly todayIso = localIsoDate();
  protected readonly editingRequest = signal<LeaveRequest | null>(null);
  protected readonly halfDayOptions: SelectOption[] = HALF_DAY_OPTIONS;
  protected readonly halfLabel = halfDayLabel;
  protected readonly applyType = signal('Annual Leave');
  protected readonly applyEmployeeId = signal('');
  protected readonly applyFrom = signal(this.todayIso);
  protected readonly applyTo = signal(this.todayIso);
  protected readonly applyReason = signal('');

  protected onFromDateChange(val: string): void {
    this.applyFrom.set(val);
    if (this.applyTo() && this.applyTo() < val) {
      this.applyTo.set(val);
    }
  }

  protected canEditRequest(r: LeaveRequest): boolean {
    return !!r.api && (r.s === 'Pending' || r.s === 'Approved') && this.perms.canEdit('Leave');
  }

  protected openEditRequest(r: LeaveRequest): void {
    const saved = r.api!;
    this.openApplyModal();
    this.editingRequest.set(r);
    this.applyType.set(saved.leaveType);
    this.applyFrom.set(saved.fromDate.slice(0, 10));
    this.applyTo.set(saved.toDate.slice(0, 10));
    this.half.set(saved.isHalfDay ? (saved.halfDaySession ?? '') : '');
    this.applyReason.set(saved.reason);
    this.selectedApplyBalances.set([]);
    this.loadSelectedApplyBalances(saved.employeeId);
  }

  protected openApplyModal(): void {
    const today = localIsoDate();
    if (this.editingRequest()) {
      this.editingRequest.set(null);
      this.applyReason.set('');
      this.applyTo.set(today);
      this.half.set('');
    }
    this.api.company().subscribe({ next: (c) => this.workingDaysPerWeek.set(c.workingDaysPerWeek ?? 5), error: () => {} });
    this.applyFrom.set(today);
    if (!this.applyTo() || this.applyTo() < today) {
      this.applyTo.set(today);
    }
    this.loadHolidays();
    const targetEmpId = this.applyEmployeeId() || this.session.user()?.employeeId || '';
    this.loadSelectedApplyBalances(targetEmpId);
    this.ui.open('applyModal');
  }

  protected onApplyEmployeeChange(empId: string): void {
    this.applyEmployeeId.set(empId);
    this.loadSelectedApplyBalances(empId);
  }

  private loadSelectedApplyBalances(empId: string): void {
    const cached = this.employeeBalances().find((e) => e.employeeId === empId);
    if (cached) {
      this.selectedApplyBalances.set(cached.balances || []);
      this.syncApplyTypeSelection();
      return;
    }
    if (!empId) return;
    this.api.leaveBalances(empId).subscribe({
      next: (bals) => {
        this.selectedApplyBalances.set(bals || []);
        this.syncApplyTypeSelection();
      },
      error: () => { },
    });
  }

  private syncApplyTypeSelection(): void {
    const avail = this.applyTypeOptions();
    if (avail.length > 0 && !avail.some((o) => o.v === this.applyType())) {
      this.applyType.set(avail[0].v);
    } else if (avail.length === 0) {
      this.applyType.set('');
    }
  }

  // Duration & holiday calculation for leave application
  protected readonly holidaySummary = computed(() =>
    summarizeLeaveHolidays(this.applyFrom(), this.applyTo(), this.holidays(), this.workingDaysPerWeek()),
  );
  protected readonly workingDaysPerWeek = signal(5);
  protected readonly half = signal('');
  protected readonly isHalfDay = computed(() => !!this.half() && this.applyFrom() === this.applyTo());
  protected readonly calculatedDays = computed(() => (this.isHalfDay() ? 0.5 : this.holidaySummary().leaveDays));
  protected readonly showDate = formatDisplayDate;

  private readonly found = serverSearch(
    this.search,
    (search) => this.api.leaveRequests({ search, page: 1, pageSize: 500 }).pipe(map((page) => page.items.map((r) => this.toRequest(r)))),
    this.requests,
  );

  protected readonly filtered = computed(() => {
    const t = this.typeFilter().toLowerCase().trim();
    const s = this.statusFilter().toLowerCase().trim();
    return (this.found() ?? this.requests())
      .filter((r) => (!t || r.t.toLowerCase().includes(t)) && (!s || r.s.toLowerCase() === s))
      .sort((a, b) => (a.s === 'Pending' ? 0 : 1) - (b.s === 'Pending' ? 0 : 1));
  });
  protected readonly requestsPage = signal(1);
  protected readonly paginatedRequests = computed(() => paginateSlice(this.filtered(), this.requestsPage()));

  ngOnInit(): void {
    this.loadTypes();
    this.loadRequests();
    this.loadEmployees();
    this.loadHolidays();
    if (this.isAdmin()) {
      this.loadLeaveBalances();
    }

    this.route.queryParamMap.subscribe((params) => {
      if (params.get('action') === 'apply') {
        this.openApplyModal();
      }
      if (params.get('section') === 'holidays') {
        // The tables above load first and push this section down, so scroll again once they settle.
        for (const delay of [100, 700, 1500]) {
          setTimeout(() => document.getElementById('company-holidays')?.scrollIntoView({ block: 'start' }), delay);
        }
      }
    });
  }

  ngAfterViewInit(): void {
    // Prevent browser password/contact managers from autofilling into search box
    const wipeAutofill = () => {
      if (this.searchInputRef?.nativeElement && !this.search()) {
        this.searchInputRef.nativeElement.value = '';
      }
    };
    setTimeout(wipeAutofill, 50);
    setTimeout(wipeAutofill, 150);
    setTimeout(wipeAutofill, 300);
    setTimeout(wipeAutofill, 600);
    setTimeout(wipeAutofill, 1200);
  }

  protected onSearchInput(val: string): void {
    this.search.set(val || '');
    this.requestsPage.set(1);
  }

  protected clearSearch(): void {
    this.search.set('');
    this.requestsPage.set(1);
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
  }

  protected clearAllFilters(): void {
    this.search.set('');
    this.typeFilter.set('');
    this.statusFilter.set('');
    this.requestsPage.set(1);
    if (this.searchInputRef?.nativeElement) {
      this.searchInputRef.nativeElement.value = '';
    }
  }

  private loadEmployees(): void {
    this.api.employees({ page: 1, pageSize: 500 }).subscribe({
      next: (res) => {
        this.employees.set(res.items);
        const myEmpId = this.session.user()?.employeeId;
        if (myEmpId) {
          this.applyEmployeeId.set(myEmpId);
        } else if (res.items.length > 0 && !this.applyEmployeeId()) {
          this.applyEmployeeId.set(res.items[0].id);
        }
      },
      error: () => { },
    });
  }

  private loadHolidays(): void {
    this.api.holidays().subscribe({
      next: (list) => this.holidays.set(list || []),
      error: () => { },
    });
    if (this.holidayDeptOptions().length === 0) {
      this.api.departments().subscribe({
        next: (depts) => {
          this.holidayDeptOptions.set((depts || []).filter((d: any) => d.isActive !== false).map((d) => ({ v: d.id, l: d.name })));
        },
        error: () => { },
      });
    }
  }

  protected holidayScopeLabel(h: HolidayDto): string {
    const parts: string[] = [];
    if (h.departmentName) parts.push(h.departmentName);
    if (h.location || h.branchName) parts.push((h.location || h.branchName)!);
    return parts.join(' · ');
  }

  protected openHolidayModal(existing: HolidayDto | null): void {
    if (existing) {
      this.editingHolidayId.set(existing.id);
      this.holidayForm = {
        name: existing.name,
        date: existing.date,
        endDate: existing.endDate || '',
        departmentId: existing.departmentId || '',
        location: existing.location || '',
        description: existing.description || '',
      };
    } else {
      this.editingHolidayId.set(null);
      this.holidayForm = {
        name: '',
        date: new Date().toISOString().split('T')[0],
        endDate: '',
        departmentId: '',
        location: '',
        description: '',
      };
    }
    this.showHolidayModal.set(true);
  }

  protected saveHolidayItem(): void {
    const name = (this.holidayForm.name || '').trim();
    if (!name || !this.holidayForm.date) {
      this.toast.show('Holiday name and start date are required.', 'warning');
      return;
    }
    const payload = {
      name,
      date: this.holidayForm.date,
      endDate: this.holidayForm.endDate || null,
      departmentId: this.holidayForm.departmentId || null,
      location: (this.holidayForm.location || '').trim() || null,
      description: (this.holidayForm.description || '').trim() || null,
    };
    this.savingHoliday.set(true);
    const id = this.editingHolidayId();
    const req$ = id ? this.api.updateHoliday(id, payload) : this.api.createHoliday(payload);
    req$.subscribe({
      next: () => {
        this.savingHoliday.set(false);
        this.showHolidayModal.set(false);
        this.toast.show(id ? 'Holiday updated.' : 'Holiday created and assigned.', 'success');
        this.loadHolidays();
      },
      error: (err) => {
        this.savingHoliday.set(false);
        this.toast.show(err?.error?.detail || err?.error?.title || 'Failed to save holiday.', 'danger');
      },
    });
  }

  protected deleteHolidayItem(h: HolidayDto): void {
    this.api.deleteHoliday(h.id).subscribe({
      next: () => {
        this.toast.show(`Deleted holiday "${h.name}".`, 'success');
        this.loadHolidays();
      },
      error: (err) => {
        this.toast.show(err?.error?.detail || 'Failed to delete holiday.', 'danger');
      },
    });
  }

  protected loadLeaveBalances(): void {
    if (!this.isAdmin()) return;
    const empId = this.balanceFilterEmpId() || undefined;
    this.api.allLeaveBalances(this.balanceYear(), empId).subscribe({
      next: (list) => this.employeeBalances.set(list || []),
      error: () => { },
    });
  }

  protected openAdjustModal(employeeId?: string): void {
    const people = this.adjustableEmployees();
    const chosen = employeeId || this.balanceFilterEmpId();
    this.adjustForm = {
      employeeId: people.find((e) => e.id === chosen)?.id ?? (chosen ? '' : people[0]?.id ?? ''),
      leaveTypeId: this.leaveTypes()[0]?.id || '',
      year: this.balanceYear(),
      days: 1,
      reason: '',
    };
    this.showAdjustModal.set(true);
  }

  protected submitBalanceAdjustment(): void {
    const reason = (this.adjustForm.reason || '').trim();
    const days = Number(this.adjustForm.days);
    if (!this.adjustForm.employeeId || !this.adjustForm.leaveTypeId) {
      this.toast.show('Please select an employee and leave type.', 'warning');
      return;
    }
    if (!Number.isFinite(days) || days === 0) {
      this.toast.show('Adjustment days cannot be 0.', 'warning');
      return;
    }
    if (!reason) {
      this.toast.show('Please provide a reason for adjusting balance.', 'warning');
      return;
    }

    this.api.adjustLeaveBalance({
      employeeId: this.adjustForm.employeeId,
      leaveTypeId: this.adjustForm.leaveTypeId,
      year: Number(this.adjustForm.year) || new Date().getFullYear(),
      days,
      reason,
    }).subscribe({
      next: () => {
        this.toast.show('Leave balance adjusted successfully!', 'success');
        this.showAdjustModal.set(false);
        this.loadLeaveBalances();
      },
      error: (err) => this.toast.show(extractApiError(err, 'Could not adjust leave balance.'), 'danger'),
    });
  }

  private loadTypes(): void {
    this.api.leaveTypes().subscribe({
      next: (types) => {
        this.leaveTypes.set(
          types.map((t) => ({
            id: t.id,
            name: t.name,
            days: t.maxDaysPerYear,
            paid: t.isPaid,
            color: t.color,
            desc: t.description ?? '',
            credit: t.creditFrequency ?? 'Yearly',
            carryOn: (t.carryForwardMaxDays ?? 0) > 0,
            carry: (t.carryForwardMaxDays ?? 0) > 0 && t.carryForwardMaxDays! < CARRY_ALL ? t.carryForwardMaxDays! : null,
          })),
        );
        if (types.length > 0 && !this.applyType()) {
          this.applyType.set(types[0].name);
        }
      },
      error: () => {
        /* API offline — keep the demo leave types. */
      },
    });
  }

  private loadRequests(): void {
    this.api.leaveRequests({ page: 1, pageSize: 500 }).subscribe({
      next: (page) => this.requests.set(page.items.map((r) => this.toRequest(r))),
      error: () => {
        /* API offline — keep the demo requests. */
      },
    });
  }

  private toRequest(r: ApiLeaveRequest): LeaveRequest {
    return {
      apiId: r.id,
      api: r,
      n: r.employeeName,
      t: r.leaveType,
      f: this.shortDate(r.fromDate),
      to: this.shortDate(r.toDate),
      d: r.days,
      r: r.reason,
      s: r.status as LeaveRequest['s'],
      decisionNote: r.decisionNote,
      decidedAtUtc: r.decidedAtUtc,
    };
  }

  private shortDate(value: string): string {
    if (!value) return '';
    // Prevent UTC timezone shifts on DateOnly YYYY-MM-DD
    if (/^\d{4}-\d{2}-\d{2}/.test(value)) {
      const parts = value.split('T')[0].split('-');
      const y = parseInt(parts[0], 10);
      const m = parseInt(parts[1], 10) - 1;
      const d = parseInt(parts[2], 10);
      const date = new Date(y, m, d);
      return date.toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
    }
    const date = new Date(value);
    return Number.isNaN(date.getTime())
      ? value
      : date.toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
  }

  protected initials(name: string): string {
    return name
      .split(' ')
      .map((n) => n[0])
      .join('');
  }

  protected readonly acceptDocTypes = ACCEPT_DOC_TYPES;

  protected onAttachmentSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files[0]) {
      const file = input.files[0];
      const check = validateDocumentFile(file);
      if (!check.valid) {
        this.toast.show(check.error || 'Invalid file.', 'danger');
        input.value = '';
        return;
      }
    }
  }

  protected leaveClass(s: LeaveRequest['s']): string {
    return `badge-${s === 'Approved' ? 'success' : s === 'Rejected' ? 'danger' : 'warning'}`;
  }

  protected viewFields(r: LeaveRequest): [string, string][] {
    const list: [string, string][] = [
      ['Employee', r.n],
      ['Leave Type', r.t],
      ['From', r.f],
      ['To', r.to],
      ['Days', `${r.d} day(s)${r.api?.isHalfDay ? ` · ${halfDayLabel(r.api.halfDaySession)}` : ''}`],
      ['Reason', r.r],
    ];
    if (r.api?.changeLog) {
      list.push(['Changes (Reason and history)', r.api.changeLog]);
    }
    if (r.s === 'Rejected' && r.decisionNote) {
      list.push(['HR Rejection Reason', r.decisionNote]);
    }
    return list;
  }

  protected promptReject(r: LeaveRequest): void {
    this.rejectTarget.set(r);
    this.rejectionReason.set('');
    this.rejectionReasonError.set('');
    this.ui.open('leaveRejectModal');
  }

  protected confirmReject(): void {
    const r = this.rejectTarget();
    if (!r) return;

    const reason = this.rejectionReason().trim();
    if (!reason) {
      this.rejectionReasonError.set('Please enter a rejection reason.');
      return;
    }
    if (reason.length < 3) {
      this.rejectionReasonError.set('Rejection reason must be at least 3 characters.');
      return;
    }

    this.isRejecting.set(true);
    this.rejectionReasonError.set('');

    if (!r.apiId) {
      this.isRejecting.set(false);
      this.requests.update((list) => list.map((x) => (x === r ? { ...x, s: 'Rejected', decisionNote: reason } : x)));
      this.ui.close('leaveRejectModal');
      this.toast.show('Leave rejected', 'danger');
      return;
    }

    this.api.rejectLeave(r.apiId, reason).subscribe({
      next: (updated) => {
        this.isRejecting.set(false);
        this.requests.update((list) =>
          list.map((x) => (x === r ? { ...x, s: 'Rejected', decisionNote: reason } : x)),
        );
        this.ui.close('leaveRejectModal');
        this.notifState.refresh();
        this.toast.show('Leave rejected with reason recorded.', 'danger');
      },
      error: (error) => {
        this.isRejecting.set(false);
        const msg = error?.error?.detail || error?.error?.message || error?.error?.title || 'Could not reject the leave request.';
        this.rejectionReasonError.set(msg);
      },
    });
  }

  protected view(r: LeaveRequest): void {
    this.viewTarget.set(r);
    this.ui.open('leaveViewModal');
  }

  protected action(r: LeaveRequest, status: 'Approved' | 'Rejected'): void {
    const applyLocal = () => {
      this.requests.update((list) => list.map((x) => (x === r ? { ...x, s: status } : x)));
      this.toast.show(status === 'Approved' ? 'Leave approved!' : 'Leave rejected', status === 'Approved' ? 'success' : 'danger');
    };

    if (!r.apiId) {
      applyLocal();
      return;
    }

    const request = status === 'Approved' ? this.api.approveLeave(r.apiId) : this.api.rejectLeave(r.apiId);
    request.subscribe({
      next: (updated) => {
        this.requests.update((list) =>
          list.map((x) => (x === r ? { ...x, s: updated.status as LeaveRequest['s'] } : x)),
        );
        this.notifState.refresh();
        this.toast.show(status === 'Approved' ? 'Leave approved!' : 'Leave rejected', status === 'Approved' ? 'success' : 'danger');
      },
      error: (error) => this.toast.show(error?.error?.detail || error?.error?.message || error?.error?.title || 'Could not update the leave request.', 'danger'),
    });
  }

  protected openType(id: string | null): void {
    if (id) {
      const lt = this.leaveTypes().find((x) => x.id === id);
      if (lt) this.typeForm.set({ ...lt });
    } else {
      this.typeForm.set(this.newType());
    }
    this.ui.open('ltModal');
  }

  protected readonly creditOptions: SelectOption[] = [
    { v: 'Yearly', l: 'Yearly (all on 1 January)' },
    { v: 'Monthly', l: 'Monthly (a part each month)' },
  ];

  private newType(): LeaveType {
    return { id: '', name: '', days: 0, paid: true, color: '#2563eb', desc: '', credit: 'Yearly', carryOn: false, carry: null };
  }

  protected creditLabel(t: LeaveType): string {
    const parts = [t.credit === 'Monthly' ? `Monthly, ${Math.round((t.days / 12) * 100) / 100} a month` : 'Yearly'];
    if (t.carryOn) parts.push(t.carry ? `carry forward up to ${t.carry}` : 'carry forward unused days');
    return parts.join(' · ');
  }

  protected readonly creditHelp = computed(() => {
    const f = this.typeForm();
    const how = f.credit === 'Monthly' ? f.days ? `${this.typeDays()} day(s) a month × 12 = ${Math.round(f.days * 100) / 100} days a year. They are added every month from the joining month.` : 'The days are added every month from the joining month.' : `${f.days ? `${f.days} day(s)` : 'The days'} are added every year on 1 January.`;
    const carry = !f.carryOn ? ' Unused days are not carried forward.' : f.carry ? ` Up to ${f.carry} unused day(s) move to the next year.` : ' All unused days move to the next year.';
    return how + carry;
  });

  protected patchCarry(value: string): void {
    const number = parseFloat(value);
    this.typeForm.update((f) => ({ ...f, carry: Number.isFinite(number) ? number : null }));
  }

  protected patchCarryOn(on: boolean): void {
    this.typeForm.update((f) => ({ ...f, carryOn: on, carry: null }));
  }

  protected patchType(key: 'name' | 'color' | 'desc', value: string): void {
    this.typeForm.update((f) => ({ ...f, [key]: value }));
  }

  /** The days box follows the credit choice: days a month for Monthly, days a year for Yearly. `days` is always the year's total. */
  protected readonly typeDays = computed(() => {
    const f = this.typeForm();
    return f.days ? Math.round((f.credit === 'Monthly' ? f.days / 12 : f.days) * 100) / 100 : '';
  });

  protected patchTypeDays(value: string): void {
    this.typeForm.update((f) => ({ ...f, days: (parseFloat(value) || 0) * (f.credit === 'Monthly' ? 12 : 1) }));
  }

  /** The year's total stays the same, so 12 a year becomes 1 a month. */
  protected patchTypeCredit(value: string): void {
    this.typeForm.update((f) => ({ ...f, credit: value }));
  }

  protected patchTypePaid(value: string): void {
    this.typeForm.update((f) => ({ ...f, paid: value === 'yes' }));
  }

  protected saveType(): void {
    const f = this.typeForm();
    if (!f.name.trim() || (f.paid && (!f.days || f.days <= 0))) {
      this.toast.show('Please fill required fields', 'danger');
      return;
    }
    const days = Math.round(f.days * 1000) / 1000;
    if (f.paid && (!Number.isInteger(days) || days > 365)) {
      this.toast.show(
        days > 365 ? 'The days cannot be more than 365 in a year.'
        : f.credit === 'Monthly' ? 'Use whole or quarter days a month, for example 1, 1.25 or 1.5.'
        : 'Use whole days a year.',
        'danger',
      );
      return;
    }
    if (f.paid && f.carryOn && f.carry !== null && f.carry <= 0) {
      this.toast.show('Days to carry forward must be more than 0. Leave it empty to carry all unused days.', 'danger');
      return;
    }

    const body = {
      name: f.name.trim(),
      maxDaysPerYear: f.paid ? days : 0,
      isPaid: f.paid,
      color: f.color,
      description: f.desc,
      creditFrequency: f.credit,
      carryForwardMaxDays: f.paid && f.carryOn ? (f.carry ?? CARRY_ALL) : 0,
    };

    const request = f.id ? this.api.updateLeaveType(f.id, body) : this.api.createLeaveType(body);
    request.subscribe({
      next: () => {
        this.ui.close('ltModal');
        this.toast.show(f.id ? 'Leave type updated!' : 'Leave type added!');
        this.loadTypes();
        this.loadLeaveBalances();
      },
      error: (error) => this.toast.show(extractApiError(error, 'Could not save the leave type.') || 'Could not save the leave type.', 'danger'),
    });
  }

  protected async deleteType(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Leave Type',
      message: 'Are you sure you want to delete this leave type?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;

    if (!id || /^\d+$/.test(id)) {
      this.leaveTypes.update((list) => list.filter((x) => x.id !== id));
      this.toast.show('Leave type deleted', 'danger');
      return;
    }

    this.api.deleteLeaveType(id).subscribe({
      next: () => {
        this.toast.show('Leave type deleted', 'danger');
        this.loadTypes();
      },
      error: (error) => this.toast.show(extractApiError(error, 'Could not delete the leave type.'), 'danger'),
    });
  }

  protected async submitApply(): Promise<void> {
    const type = this.leaveTypes().find((t) => t.name === this.applyType());
    const from = this.applyFrom();
    const to = this.applyTo();

    if (!type || !from || !to) {
      this.toast.show('Choose a leave type and both dates.', 'danger');
      return;
    }

    if (!this.applyReason() || !this.applyReason().trim()) {
      this.toast.show('Enter the reason first', 'danger');
      return;
    }

    if (to < from) {
      this.toast.show('End date must be on or after start date.', 'danger');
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

    const days = this.calculatedDays();
    const matchedBal = this.selectedApplyBalances().find((b) => b.type.toLowerCase() === type.name.toLowerCase());
    const isUnlimited = !type.paid || type.name.toLowerCase().includes('unpaid') || !!matchedBal?.isUnlimited;
    // When editing, this leave's own days are still counted as used here, so the server decides.
    if (!this.editingRequest() && !isUnlimited && matchedBal && days > matchedBal.balance) {
      await this.confirmDialog.alert({
        title: 'Insufficient Leave Balance',
        message: `Available ${type.name} balance is ${matchedBal.balance} day(s), but ${days} day(s) were requested. Please select Unpaid Leave (one day's salary deducted per day) or reduce the requested days.`,
        tone: 'warning',
      });
      return;
    }

    const employeeId = this.isAdmin()
      ? (this.applyEmployeeId() || this.session.user()?.employeeId || null)
      : (this.session.user()?.employeeId || null);

    const body = {
      leaveTypeId: type.id,
      fromDate: from,
      toDate: to,
      isHalfDay: this.isHalfDay(),
      halfDaySession: this.isHalfDay() ? this.half() : null,
      reason: this.applyReason().trim(),
    };
    const editing = this.editingRequest();

    (editing ? this.api.updateLeaveRequest(editing.apiId!, body) : this.api.createLeaveRequest({ employeeId, ...body }))
      .subscribe({
        next: (saved) => {
          this.ui.close('applyModal');
          this.toast.show(
            editing
              ? 'Leave changed. It now needs approval.'
              : saved.status === 'Approved'
              ? 'Leave recorded & approved directly!'
              : 'Leave request submitted!'
          );
          this.notifState.refresh();
          this.applyReason.set('');
          this.half.set('');
          this.editingRequest.set(null);
          this.applyFrom.set(this.todayIso);
          this.applyTo.set(this.todayIso);
          this.loadRequests();
          this.loadLeaveBalances();
        },
        error: async (error) => {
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
}
