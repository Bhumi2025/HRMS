import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { formatDisplayDate } from '../../core/utils/date.util';
import { FormsModule } from '@angular/forms';
import { catchError, forkJoin, map, of } from 'rxjs';
import { Approval as ApiApproval, ApprovalSummary, Regularization as ApiRegularization } from '../../core/api/api.models';
import { ApiService } from '../../core/api/api.service';
import { serverPage } from '../../core/server-page';
import { IconDirective } from '../../core/icons/icon.directive';
import { SessionService } from '../../core/services/session.service';
import { ToastService } from '../../core/services/toast.service';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { extractApiError } from '../../core/utils/validation.util';
import { PermissionService } from '../../core/services/permission.service';
import { UiService } from '../../core/services/ui.service';
import { NotificationStateService } from '../../core/services/notification-state.service';
import { TablePaginationComponent } from '../../shared/table-pagination.component';

interface Approval {
  apiId?: string;
  employeeId?: string;
  n: string;
  t: string;
  type: 'leave' | 'overtime' | 'reg';
  d: string;
  sub: string;
  p: 'High' | 'Medium' | 'Low';
  date?: string;
  inTime?: string;
  outTime?: string;
  reason?: string;
}

/** HR Approvals — ported from pages/approvals.html. */
@Component({
  selector: 'app-approvals',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent],
  template: `
    <div class="flex justify-between items-center" style="margin-bottom: 15px">
      <div>
        <div class="page-title">HR Approvals</div>
        <div class="page-subtitle">Manage all pending approval requests</div>
      </div>
      <div class="flex gap-2">
        @if (perms.canDecideFor(null)) {
          <button class="btn btn-primary btn-sm" style="display: flex; align-items: center; gap: 6px" (click)="approveAll()">
            <span [appIcon]="'check'"></span> Approve All
          </button>
        }
      </div>
    </div>

    <div class="approvals-kpi-grid">
      @for (k of kpis(); track k.l) {
        <div class="kpi-card">
          <div class="kpi-icon" [style.background]="k.c + '20'" [style.color]="k.c"><span [appIcon]="'approvals'"></span></div>
          <div class="kpi-value">{{ k.v }}</div>
          <div class="kpi-label">{{ k.l }}</div>
        </div>
      }
    </div>

    <div>
      <div class="tabs">
        <button class="tab-btn" [class.active]="tab() === 'all'" (click)="tab.set('all'); page.set(1)">All ({{ counts().totalPending }})</button>
        <button class="tab-btn" [class.active]="tab() === 'leave'" (click)="tab.set('leave'); page.set(1)">Leave ({{ counts().leaveRequests }})</button>
        <button class="tab-btn" [class.active]="tab() === 'ot'" (click)="tab.set('ot'); page.set(1)">Overtime ({{ counts().overtime }})</button>
        @if (canReg()) {
          <button class="tab-btn" [class.active]="tab() === 'reg'" (click)="tab.set('reg'); regPage.set(1)">Regularization ({{ counts().regularization }})</button>
        }
      </div>

      <div style="margin-top: 20px">
        @if (tab() === 'reg' && canReg()) {
          <div class="card">
            <div class="table-wrap">
              <table class="approvals-table">
                <thead>
                  <tr>
                    <th>Employee</th>
                    <th>Date</th>
                    <th>In Time</th>
                    <th>Out Time</th>
                    <th>Reason</th>
                    <th>Submitted</th>
                    <th>Priority</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  @if (corrections.loaded() && corrections.total() === 0) {
                    <tr>
                      <td colspan="8">
                        <div style="display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 48px 24px; gap: 12px">
                          <div style="font-weight: 600; font-size: 1rem; color: var(--text)">No Records Found</div>
                          <div style="font-size: 0.85rem; color: var(--muted)">There are no pending regularization requests.</div>
                        </div>
                      </td>
                    </tr>
                  }
                  @for (r of corrections.rows(); track r.apiId ?? r.n + r.date) {
                    <tr>
                      <td>
                        <div class="table-avatar">
                          <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p)">{{ initials(r.n) }}</div>
                          <span style="font-weight: 600">{{ r.n }}</span>
                        </div>
                      </td>
                      <td style="font-size: 13px">{{ showDate(r.date) }}</td>
                      <td style="font-size: 13px; font-weight: 600">{{ r.inTime }}</td>
                      <td style="font-size: 13px; font-weight: 600">{{ r.outTime }}</td>
                      <td style="font-size: 13px; color: var(--muted)">{{ r.reason }}</td>
                      <td style="color: var(--muted)">{{ r.sub }}</td>
                      <td><span class="badge" [class]="priorityClass(r.p)">{{ r.p }}</span></td>
                      <td>
                        <div style="display: flex; gap: 6px">
                          @if (!session.isOwnRequest(r.employeeId)) {
                            @if (perms.canDecideFor(r.employeeId)) {
                              <button class="btn btn-success btn-sm" data-tooltip="Approve" (click)="decide(r, true)"><span [appIcon]="'check'"></span></button>
                            }
                          } @else {
                            <span class="own-request" style="font-size: 12px; color: var(--muted)">Someone else must approve this</span>
                          }
                          @if (perms.canDecideFor(r.employeeId)) {
                            <button class="btn btn-danger btn-sm" data-tooltip="Reject" (click)="promptReject(r)"><span [appIcon]="'x'"></span></button>
                          }
                        </div>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-table-pagination [total]="corrections.total()" [page]="regPage()" (pageChange)="regPage.set($event)" />
          </div>
        } @else {
          <div class="card">
            <div class="table-wrap">
              <table class="approvals-table">
                <thead>
                  <tr>
                    <th>Employee</th>
                    <th>Type</th>
                    <th>Details</th>
                    <th>Submitted</th>
                    <th>Priority</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  @if (requests.loaded() && requests.total() === 0) {
                    <tr>
                      <td colspan="6">
                        <div style="display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 48px 24px; gap: 12px">
                          <svg width="120" height="120" viewBox="0 0 200 200" fill="none" xmlns="http://www.w3.org/2000/svg">
                            <circle cx="100" cy="100" r="80" fill="#F1F5F9" />
                            <rect x="55" y="65" width="90" height="110" rx="8" fill="#E2E8F0" />
                            <rect x="65" y="80" width="50" height="6" rx="3" fill="#CBD5E1" />
                            <rect x="65" y="95" width="70" height="6" rx="3" fill="#CBD5E1" />
                            <rect x="65" y="110" width="60" height="6" rx="3" fill="#CBD5E1" />
                            <rect x="65" y="125" width="40" height="6" rx="3" fill="#CBD5E1" />
                            <circle cx="140" cy="60" r="22" fill="#DBEAFE" stroke="#93C5FD" stroke-width="2" />
                            <line x1="133" y1="60" x2="147" y2="60" stroke="#3B82F6" stroke-width="2.5" stroke-linecap="round" />
                            <line x1="140" y1="53" x2="140" y2="67" stroke="#3B82F6" stroke-width="2.5" stroke-linecap="round" />
                          </svg>
                          <div style="font-weight: 600; font-size: 1rem; color: var(--text); margin-top: 8px">No Records Found</div>
                          <div style="font-size: 0.85rem; color: var(--muted)">There are no pending approval requests here.</div>
                        </div>
                      </td>
                    </tr>
                  }
                  @for (r of requests.rows(); track r.apiId ?? r.n + r.t + r.d) {
                    <tr>
                      <td>
                        <div class="table-avatar">
                          <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p)">{{ initials(r.n) }}</div>
                          <span style="font-weight: 600">{{ r.n }}</span>
                        </div>
                      </td>
                      <td><span class="badge badge-primary">{{ r.t }}</span></td>
                      <td style="color: var(--muted)">{{ r.d }}</td>
                      <td style="color: var(--muted)">{{ r.sub }}</td>
                      <td><span class="badge" [class]="priorityClass(r.p)">{{ r.p }}</span></td>
                      <td>
                        <div style="display: flex; gap: 6px">
                          @if (!session.isOwnRequest(r.employeeId)) {
                            @if (perms.canDecideFor(r.employeeId)) {
                              <button class="btn btn-success btn-sm" data-tooltip="Approve" (click)="decide(r, true)"><span [appIcon]="'check'"></span></button>
                            }
                          } @else {
                            <span class="own-request" style="font-size: 12px; color: var(--muted)">Someone else must approve this</span>
                          }
                          @if (perms.canDecideFor(r.employeeId)) {
                            <button class="btn btn-danger btn-sm" data-tooltip="Reject" (click)="promptReject(r)"><span [appIcon]="'x'"></span></button>
                          }
                          <button class="btn btn-ghost btn-sm" data-tooltip="View" (click)="view(r)"><span [appIcon]="'eye'"></span></button>
                        </div>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <app-table-pagination [total]="requests.total()" [page]="page()" (pageChange)="page.set($event)" />
          </div>
        }
      </div>
    </div>

    <!-- Approval Modal -->
    <div class="modal-overlay" [class.open]="ui.isOpen('approvalModal')" (click)="ui.onOverlayClick($event, 'approvalModal')">
      <div class="modal" style="max-width: 600px">
        <div class="modal-header">
          <div>
            <div class="card-title" style="font-size: 14px">{{ viewTarget()?.n }} — Approval Request</div>
            <div class="card-subtitle">{{ viewTarget()?.t }}</div>
          </div>
          <button class="btn btn-ghost btn-sm" (click)="ui.close('approvalModal')"><span [appIcon]="'x'"></span></button>
        </div>
        @if (viewTarget(); as r) {
          <div class="modal-body">
            <div style="padding: 12px; background: var(--p-soft); border-radius: 10px; margin-bottom: 14px">
              <div style="font-weight: 600; font-size: 14px; margin-bottom: 4px">{{ r.n }}</div>
              <div style="font-size: 12px; color: var(--muted)">
                {{ r.t }} &middot; <span class="badge" [class]="priorityClass(r.p)">{{ r.p }}</span>
              </div>
            </div>
            <div style="display: grid; grid-template-columns: 1fr 1fr; gap: 10px">
              @for (f of viewFields(r); track f[0]) {
                <div style="background: var(--bg); border-radius: 8px; padding: 10px">
                  <div style="font-size: 13px; color: var(--muted); font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; margin-bottom: 4px">
                    {{ f[0] }}
                  </div>
                  <div style="font-size: 13px; font-weight: 400; color: var(--text)">{{ f[1] }}</div>
                </div>
              }
            </div>
          </div>
        }
        <div class="modal-footer">
          <button class="btn btn-outline" (click)="ui.close('approvalModal')">Close</button>
          <button class="btn btn-danger" (click)="promptRejectFromModal()"><span [appIcon]="'x'"></span> Reject</button>
          @if (!session.isOwnRequest(viewTarget()?.employeeId)) {
            <button class="btn btn-success" (click)="decideFromModal(true)"><span [appIcon]="'check'"></span> Approve</button>
          } @else {
            <span class="own-request" style="font-size: 12px; color: var(--muted)">Someone else must approve this</span>
          }
        </div>
      </div>
    </div>

    <!-- Reject Reason Modal (matches Leave Request rejection dialog) -->
    <div class="modal-overlay" [class.open]="ui.isOpen('approvalRejectModal')" (click)="ui.onOverlayClick($event, 'approvalRejectModal')">
      <div class="modal" style="max-width: 480px; width: 100%">
        <div class="modal-header">
          <div>
            <div class="card-title" style="font-size: 15px; color: #dc2626; font-weight: 700;">
              Reject {{ rejectTarget()?.type === 'leave' || (rejectTarget()?.t?.toLowerCase()?.includes('leave') ?? false) ? 'Leave Request' : 'Approval Request' }}
            </div>
            <div class="card-subtitle" style="font-size: 13px; color: var(--muted, #64748b); margin-top: 2px;">
              {{ rejectTarget()?.n }} · {{ rejectTarget()?.t }}
            </div>
          </div>
          <button class="btn btn-ghost btn-sm" (click)="ui.close('approvalRejectModal')"><span [appIcon]="'x'"></span></button>
        </div>
        <div class="modal-body" style="padding: 20px 24px;">
          <div style="background: var(--surface-2); border: 1px solid var(--border); border-radius: 8px; padding: 12px 16px; margin-bottom: 16px; font-size: 13px">
            <div style="display: flex; justify-content: space-between; margin-bottom: 6px">
              <span style="color: var(--muted, #64748b)">Dates:</span>
              <span style="font-weight: 600; color: var(--text, #0f172a)">{{ getRejectDates(rejectTarget()) }}</span>
            </div>
            <div style="display: flex; justify-content: space-between">
              <span style="color: var(--muted, #64748b)">Employee Reason:</span>
              <span style="font-weight: 600; color: var(--text, #0f172a)">{{ getRejectReason(rejectTarget()) }}</span>
            </div>
          </div>

          <div class="form-group" style="margin-bottom: 0;">
            <label class="form-label" style="display: block; font-size: 13px; font-weight: 700; margin-bottom: 6px; color: var(--text, #0f172a);">
              Reason For Rejection <span style="color: #dc2626">*</span>
            </label>
            <textarea
              class="form-control"
              [class.is-invalid]="!!rejectionReasonError()"
              style="width: 100%; min-height: 90px; padding: 10px 12px; border-radius: 6px; border: 1px solid var(--border, #cbd5e1); font-size: 13px; font-family: inherit; resize: vertical; box-sizing: border-box;"
              rows="3"
              placeholder="State the mandatory reason for rejecting this leave request..."
              [value]="rejectionReason()"
              (input)="rejectionReason.set($any($event.target).value); rejectionReasonError.set('')"
            ></textarea>
            @if (rejectionReasonError()) {
              <div style="font-size: 11.5px; color: #dc2626; margin-top: 4px; font-weight: 500">
                {{ rejectionReasonError() }}
              </div>
            }
            <div style="font-size: 11.5px; color: var(--muted, #64748b); margin-top: 6px">
              This Rejection Reason Will Be Saved In The Database And Visible To The Employee.
            </div>
          </div>
        </div>
        <div class="modal-footer" style="padding: 16px 24px; border-top: 1px solid var(--border, #e2e8f0); display: flex; justify-content: flex-end; gap: 10px;">
          <button class="btn btn-outline" [disabled]="isRejecting()" (click)="ui.close('approvalRejectModal')">Cancel</button>
          <button
            class="btn"
            style="color: var(--danger-text); border: 1px solid var(--danger); background: var(--surface); font-weight: 600;"
            [disabled]="isRejecting()"
            (click)="confirmReject()"
          >
            {{ isRejecting() ? 'Rejecting...' : 'Confirm Rejection' }}
          </button>
        </div>
      </div>
    </div>

    @if (canSetMobilePunch()) {
      <div class="card" style="margin-top: 16px;">
        <div class="card-header">
          <div>
            <div class="card-title">Mobile Punch Access (Per Employee)</div>
            <div style="font-size: 12px; color: var(--muted);">Mobile punch is off by default. Grant or revoke mobile access for a particular person; all changes are logged.</div>
          </div>
        </div>
        <div class="card-body">
          <div style="display: flex; gap: 10px; flex-wrap: wrap; align-items: end; margin-bottom: 14px;">
            <div class="form-group" style="min-width: 240px; flex: 1; margin: 0;">
              <label class="form-label">Employee</label>
              <select class="form-control" [(ngModel)]="mobileAccessEmpId">
                <option value="">Select Employee...</option>
                @for (emp of mobileEmployees(); track emp.id) {
                  <option [value]="emp.id">{{ emp.fullName }} ({{ emp.employeeCode }}) — {{ emp.mobilePunchAllowed ? 'Allowed' : 'Disabled' }}</option>
                }
              </select>
            </div>
            <div class="form-group" style="min-width: 220px; flex: 1; margin: 0;">
              <label class="form-label">Reason (optional)</label>
              <input class="form-control" type="text" [(ngModel)]="mobileAccessReason" placeholder="e.g. Field sales duty" />
            </div>
            <button type="button" class="btn btn-primary btn-sm" (click)="updateMobileAccess(true)">Grant Mobile Access</button>
            <button type="button" class="btn btn-outline btn-sm text-danger" (click)="updateMobileAccess(false)">Revoke Access</button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .approvals-kpi-grid {
        display: grid;
        grid-template-columns: repeat(4, 1fr);
        gap: 12px;
        margin-bottom: 15px;
      }
      thead th,
      .approvals-table .table-avatar span,
      .approvals-table .badge,
      .approvals-table td {
        white-space: nowrap;
      }
      @media (max-width: 768px) {
        .approvals-kpi-grid {
          grid-template-columns: repeat(2, 1fr);
          gap: 8px;
          margin-bottom: 12px;
        }
        .approvals-kpi-grid .kpi-card {
          padding: 10px 12px;
        }
        .approvals-kpi-grid .kpi-value {
          font-size: 1.25rem;
        }
        .approvals-kpi-grid .kpi-label {
          font-size: 11px;
        }
        .approvals-table th,
        .approvals-table td {
          padding: 10px 8px;
        }
        .approvals-table th:nth-child(3),
        .approvals-table td:nth-child(3),
        .approvals-table th:nth-child(4),
        .approvals-table td:nth-child(4),
        .approvals-table th:nth-child(5),
        .approvals-table td:nth-child(5) {
          display: none;
        }
      }
    `,
  ],
})
export class ApprovalsComponent implements OnInit {
  protected readonly ui = inject(UiService);
  private readonly toast = inject(ToastService);
  protected readonly session = inject(SessionService);
  protected readonly perms = inject(PermissionService);
  private readonly api = inject(ApiService);
  private readonly notifState = inject(NotificationStateService);

  private readonly role = this.session.activeRole();
  protected readonly canSetMobilePunch = signal(this.role === 'Super Admin' || this.role === 'Company Admin' || this.role === 'HR Manager');
  protected readonly canReg = signal(this.canSetMobilePunch() || this.session.isTeamManager());

  protected readonly tab = signal<'all' | 'leave' | 'ot' | 'reg'>('all');
  protected readonly viewTarget = signal<Approval | null>(null);
  protected readonly rejectTarget = signal<Approval | null>(null);
  protected readonly rejectionReason = signal<string>('');
  protected readonly rejectionReasonError = signal<string>('');
  protected readonly isRejecting = signal<boolean>(false);

  /** How many requests are waiting, counted by the server. */
  protected readonly counts = signal<ApprovalSummary>({ totalPending: 0, leaveRequests: 0, overtime: 0, regularization: 0 });
  protected readonly mobileEmployees = signal<any[]>([]);
  protected mobileAccessEmpId = '';
  protected mobileAccessReason = '';
  protected readonly page = signal(1);
  protected readonly regPage = signal(1);
  private readonly onCorrectionsTab = computed(() => this.tab() === 'reg' && this.canReg());

  protected readonly requests = serverPage({
    page: this.page,
    active: computed(() => !this.onCorrectionsTab()),
    query: computed(() => ({ status: 'Pending', type: this.tab() === 'leave' ? 'Leave' : this.tab() === 'ot' ? 'Overtime' : '' })),
    fetch: (query, page, pageSize) =>
      this.api.page<ApiApproval>('/approvals', { ...query, page, pageSize }).pipe(
        map((res) => ({ items: res.items.map((a) => this.toApproval(a)), total: res.total })),
      ),
  });

  protected readonly corrections = serverPage({
    page: this.regPage,
    active: this.onCorrectionsTab,
    query: signal({ status: 'Pending' }),
    fetch: (query, page, pageSize) =>
      this.api.page<ApiRegularization>('/attendance/regularizations', { ...query, page, pageSize }).pipe(
        map((res) => ({ items: res.items.map((r) => this.toCorrection(r)), total: res.total })),
      ),
  });

  protected readonly showDate = formatDisplayDate;
  private readonly confirmDialog = inject(ConfirmDialogService);

  ngOnInit(): void {
    this.loadCounts();
    if (this.canSetMobilePunch()) {
      this.loadMobileEmployees();
    }
  }

  private loadMobileEmployees(): void {
    this.api.employees({ page: 1, pageSize: 200 }).subscribe({
      next: (res) => this.mobileEmployees.set(res.items || []),
      error: () => { },
    });
  }

  protected updateMobileAccess(allowed: boolean): void {
    if (!this.mobileAccessEmpId) {
      this.toast.show('Please select an employee.', 'warning');
      return;
    }
    this.api.setMobilePunchAccess(this.mobileAccessEmpId, allowed, this.mobileAccessReason).subscribe({
      next: () => {
        this.toast.show(`Mobile punch access ${allowed ? 'granted' : 'revoked'}.`, 'success');
        this.mobileAccessReason = '';
        this.loadMobileEmployees();
      },
      error: (err) => this.toast.show(err?.error?.detail || 'Failed to update mobile punch access.', 'danger'),
    });
  }

  private loadCounts(): void {
    this.api.approvalSummary().subscribe({
      next: (counts) => this.counts.set(counts),
      error: () => { },
    });
  }

  private toApproval(a: ApiApproval): Approval {
    return {
      apiId: a.id,
      employeeId: a.employeeId,
      n: a.employeeName,
      t: a.title,
      type: a.type === 'Overtime' ? 'overtime' : a.type === 'Regularization' ? 'reg' : 'leave',
      d: a.details,
      sub: a.submittedLabel,
      p: a.priority as Approval['p'],
    };
  }

  private toCorrection(r: ApiRegularization): Approval {
    return {
      apiId: r.id,
      employeeId: r.employeeId,
      n: r.employeeName,
      t: 'Regularization',
      type: 'reg',
      d: [formatDisplayDate(r.date), r.inTime && r.outTime ? `${r.inTime} – ${r.outTime}` : '', r.reason]
        .filter((part) => !!part)
        .join(' · '),
      sub: r.submittedLabel,
      p: 'Medium',
      date: r.date,
      inTime: r.inTime,
      outTime: r.outTime,
      reason: r.reason,
    };
  }

  protected readonly kpis = computed(() => {
    const counts = this.counts();
    const base = [
      { l: 'Total Pending', v: `${counts.totalPending}`, c: '#F59E0B' },
      { l: 'Leave Requests', v: `${counts.leaveRequests}`, c: '#2563eb' },
      { l: 'Overtime', v: `${counts.overtime}`, c: '#0D9488' },
    ];
    if (this.canReg()) base.push({ l: 'Regularization', v: `${counts.regularization}`, c: '#7c3aed' });
    return base;
  });

  protected initials(name: string): string {
    return name
      .split(' ')
      .map((n) => n[0])
      .join('');
  }

  protected priorityClass(p: Approval['p']): string {
    return `badge-${p === 'High' ? 'danger' : p === 'Medium' ? 'warning' : 'info'}`;
  }

  protected viewFields(r: Approval): [string, string][] {
    return [
      ['Request Type', r.t],
      ['Details', r.d],
      ['Submitted', r.sub],
      ['Priority', r.p],
    ];
  }

  protected promptReject(r: Approval): void {
    this.rejectTarget.set(r);
    this.rejectionReason.set('');
    this.rejectionReasonError.set('');
    this.ui.open('approvalRejectModal');
  }

  protected promptRejectFromModal(): void {
    const r = this.viewTarget();
    this.ui.close('approvalModal');
    if (r) this.promptReject(r);
  }

  protected confirmReject(): void {
    const r = this.rejectTarget();
    if (!r) return;

    const reason = this.rejectionReason().trim();
    if (!reason) {
      this.rejectionReasonError.set('Rejection reason is mandatory.');
      return;
    }

    this.isRejecting.set(true);

    const finish = () => {
      this.isRejecting.set(false);
      this.ui.close('approvalRejectModal');
      this.refreshAll();
      this.toast.show('Request Rejected', 'danger');
    };

    if (!r.apiId) {
      finish();
      return;
    }

    if (r.type === 'reg') {
      this.api.rejectRegularization(r.apiId, reason).subscribe({
        next: finish,
        error: (error) => {
          this.isRejecting.set(false);
          this.toast.show(error?.error?.title ?? error?.error?.message ?? 'Could not reject request.', 'danger');
        },
      });
      return;
    }

    this.api.rejectApproval(r.apiId, reason).subscribe({
      next: finish,
      error: (error) => {
        this.isRejecting.set(false);
        this.toast.show(error?.error?.title ?? error?.error?.message ?? 'Could not reject request.', 'danger');
      },
    });
  }

  protected getRejectDates(r?: Approval | null): string {
    const d = r?.d;
    if (!r || !d) return '—';
    if (r.type === 'reg') return d.split('·')[0].trim();
    const match = d.match(/(\d{2}[-/.]\d{2}[-/.]\d{4}\s*[-–]\s*\d{2}[-/.]\d{2}[-/.]\d{4})/);
    if (match) return match[1];
    const singleDate = d.match(/(\d{2}[-/.]\d{2}[-/.]\d{4})/);
    if (singleDate) return singleDate[1];
    const parts = d.split('·');
    return parts.length > 1 ? parts[1].trim() : d;
  }

  protected getRejectReason(r?: Approval | null): string {
    if (!r) return '—';
    if (r.reason) return r.reason;
    if (!r.d) return '—';
    if (r.type === 'reg') return r.d.split('·').at(-1)!.trim() || '—';
    const bracketMatch = r.d.match(/\[(.*?)\]/) || r.d.match(/\((.*?)\)/);
    if (bracketMatch) return bracketMatch[1];
    const parts = r.d.split('·');
    return parts.length > 2 ? parts.slice(2).join('·').trim() : '—';
  }

  protected decide(r: Approval, approved: boolean): void {
    if (!approved) {
      this.promptReject(r);
      return;
    }

    const finish = () => {
      this.refreshAll();
      this.toast.show('Approved!', 'success');
    };

    if (!r.apiId) {
      finish();
      return;
    }

    if (r.type === 'reg') {
      const request = this.api.approveRegularization(r.apiId);
      request.subscribe({
        next: finish,
        error: (error) => this.toast.show(error?.error?.title ?? 'Could not update the request.', 'danger'),
      });
      return;
    }

    const request = this.api.approveApproval(r.apiId);
    request.subscribe({
      next: finish,
      error: (error) => this.toast.show(error?.error?.title ?? 'Could not update the request.', 'danger'),
    });
  }

  protected view(r: Approval): void {
    this.viewTarget.set(r);
    this.ui.open('approvalModal');
  }

  protected decideFromModal(approved: boolean): void {
    const r = this.viewTarget();
    this.ui.close('approvalModal');
    if (r) this.decide(r, approved);
  }

  protected approveAll(): void {
    // This acts on every waiting request, not only the page on screen, so ask the server for all of them first.
    this.api.approvals({ status: 'Pending' }).subscribe({
      next: (rows) => void this.confirmApproveAll(rows.filter((r) => !this.session.isOwnRequest(r.employeeId))),
      error: (error) => this.toast.show(extractApiError(error, 'Could not load the requests.'), 'danger'),
    });
  }

  private async confirmApproveAll(waiting: ApiApproval[]): Promise<void> {
    const corrections = this.canReg() ? waiting.filter((r) => r.type === 'Regularization') : [];
    const total = waiting.filter((r) => r.type !== 'Regularization').length + corrections.length;
    if (total === 0) {
      this.toast.show('There is nothing waiting for approval.', 'info');
      return;
    }

    const ok = await this.confirmDialog.confirm({
      title: 'Approve everything?',
      message: `This approves all ${total} pending request(s): leave, overtime and attendance corrections. Leave balances and attendance change straight away.`,
      confirmText: `Approve ${total}`,
      tone: 'warning',
    });
    if (!ok) return;

    // One failure must not hide what was approved, so each correction reports for itself.
    forkJoin([
      this.api.approveAllApprovals().pipe(map((r) => r.approved)),
      ...corrections.map((r) => this.api.approveRegularization(r.id).pipe(map(() => 1), catchError(() => of(0)))),
    ]).subscribe({
      next: (counts) => {
        const approved = counts.reduce((sum, n) => sum + n, 0);
        const left = Math.max(0, total - approved);
        this.toast.show(
          left > 0 ? `${approved} approved. ${left} could not be approved and are still pending.` : `${approved} request(s) approved.`,
          left > 0 ? 'warning' : 'success',
        );
        this.refreshAll();
      },
      error: (error) => {
        this.toast.show(extractApiError(error, 'Could not approve all requests.'), 'danger');
        this.refreshAll();
      },
    });
  }

  private refreshAll(): void {
    this.notifState.refresh();
    this.loadCounts();
    this.requests.reload();
    this.corrections.reload();
  }
}
