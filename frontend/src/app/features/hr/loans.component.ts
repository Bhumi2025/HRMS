import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { SessionService } from '../../core/services/session.service';
import { Loan as ApiLoan } from '../../core/api/api.models';
import { ApiService } from '../../core/api/api.service';
import { IconDirective } from '../../core/icons/icon.directive';
import { ToastService } from '../../core/services/toast.service';
import { UiService } from '../../core/services/ui.service';
import { CurrencyService } from '../../core/services/currency.service';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { EmployeeSelectComponent } from '../../shared/employee-select.component';
import { serverPage } from '../../core/server-page';
import { extractApiError } from '../../core/utils/validation.util';
import { map } from 'rxjs';
import { TablePaginationComponent } from '../../shared/table-pagination.component';

interface Loan {
  apiId?: string;
  employeeId?: string;
  n: string;
  t: string;
  amt: number;
  emi: number;
  paid: number;
  bal: number;
  ten: string;
  s: 'Active' | 'Pending' | 'Closed' | 'Rejected';
}

/** Loans & Advances — ported from pages/loans.html. */
@Component({
  selector: 'app-loans',
  imports: [CommonModule, IconDirective, SelectComponent, EmployeeSelectComponent, TablePaginationComponent],
  template: `
    <div class="flex justify-end items-center" style="margin-bottom: 24px">
      <button class="btn btn-primary btn-sm" (click)="openModal()">+ New Request</button>
    </div>

    <div class="grid-4" style="margin-bottom: 24px">
      @for (k of kpis(); track k.l) {
        <div class="kpi-card">
          <div class="kpi-icon" style="background: var(--p-soft)" [style.color]="k.c"><span [appIcon]="'loans'"></span></div>
          <div class="kpi-value">{{ k.v }}</div>
          <div class="kpi-label">{{ k.l }}</div>
        </div>
      }
    </div>

    <div class="card">
      <div class="card-header" style="margin-bottom: 12px">
        <div class="card-title">Loan Register</div>
        <div style="display: flex; gap: 8px">
          <app-select [options]="statusOptions" [value]="status()" (valueChange)="status.set($event); page.set(1)" width="140px" />
        </div>
      </div>
      <div class="table-wrap">
        <table>
          <thead>
            <tr>
              <th>Employee</th>
              <th>Loan Type</th>
              <th class="loan-col-amt">Amount</th>
              <th class="loan-col-emi">EMI</th>
              <th class="loan-col-paid">Paid</th>
              <th class="loan-col-bal">Balance</th>
              <th class="loan-col-ten">Tenure</th>
              <th class="loan-col-status">Status</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            @for (r of loans.rows(); track r.apiId) {
              <tr>
                <td class="loan-emp-cell">
                  <div class="table-avatar">
                    <div class="avatar-placeholder avatar-sm" style="background: var(--p-soft); color: var(--p)">{{ initials(r.n) }}</div>
                    <span style="font-weight: 600; font-size: 13px">{{ r.n }}</span>
                  </div>
                </td>
                <td><span class="badge badge-primary loan-type-badge">{{ r.t }}</span></td>
                <td class="loan-col-amt" style="font-weight: 700">{{ currencyService.format(r.amt) }}</td>
                <td class="loan-col-emi">{{ r.emi ? currencyService.format(r.emi) : ' · ' }}</td>
                <td class="loan-col-paid" style="color: var(--success); font-weight: 600">{{ currencyService.format(r.paid) }}</td>
                <td class="loan-col-bal" [style.color]="r.bal ? 'var(--danger)' : 'var(--success)'" style="font-weight: 700">
                  {{ currencyService.format(r.bal) }}
                </td>
                <td class="loan-col-ten" style="font-size: 13px; color: var(--muted)">{{ r.ten }}</td>
                <td class="loan-col-status">
                  <span class="badge" [class]="loanClass(r.s)">{{ r.s }}</span>
                </td>
                <td>
                  <div style="display: flex; gap: 4px; align-items: center">
                    @if (r.s === 'Pending') {
                      @if (!session.isOwnRequest(r.employeeId)) {
                        <button class="btn btn-success btn-sm" data-tooltip="Approve" (click)="approve(r, true)"><span [appIcon]="'check'"></span></button>
                        <button class="btn btn-danger btn-sm" data-tooltip="Reject" (click)="approve(r, false)"><span [appIcon]="'x'"></span></button>
                      } @else {
                        <span style="font-size: 12px; color: var(--muted)">Someone else must decide this</span>
                      }
                    } @else {
                      <button class="btn btn-ghost btn-sm" data-tooltip="View" (click)="toast.show(r.n + ' · ' + r.t)"><span [appIcon]="'eye'"></span></button>
                    }
                  </div>
                </td>
              </tr>
            } @empty {
              <tr>
                <td colspan="9" style="text-align: center; padding: 24px; color: var(--muted);">
                  No loans or advances found.
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <app-table-pagination [total]="loans.total()" [page]="page()" (pageChange)="page.set($event)" />
    </div>

    <div class="modal-overlay" [class.open]="ui.isOpen('loanModal')" (click)="ui.onOverlayClick($event, 'loanModal')">
      <div class="modal">
        <div class="modal-header">
          <div style="font-size: 1.1rem; font-weight: 700">New Loan / Advance Request</div>
          <button class="btn btn-ghost btn-sm" (click)="ui.close('loanModal')"><span [appIcon]="'x'"></span></button>
        </div>
        <div class="modal-body">
          <div class="form-group">
            <label class="form-label">Employee</label>
            <app-employee-select [value]="form().employee" (valueChange)="patch('employee', $event)" />
          </div>
          <div class="form-group">
            <label class="form-label">Loan Type</label>
            <app-select [options]="loanTypeOptions" [value]="form().type" (valueChange)="patch('type', $event)" width="100%" />
          </div>
          <div class="grid-2">
            <div class="form-group">
              <label class="form-label">Amount</label>
              <input class="form-control" [placeholder]="currencyService.currencySymbol() + '0.00'" [value]="form().amount" (input)="patch('amount', $any($event.target).value)" />
            </div>
            <div class="form-group">
              <label class="form-label">Repayment Months</label>
              <input class="form-control" type="number" placeholder="12" [value]="form().months" (input)="patch('months', $any($event.target).value)" />
            </div>
          </div>
          <div class="form-group">
            <label class="form-label">Reason</label>
            <textarea class="form-control" rows="3" placeholder="Reason for loan..." [value]="form().reason" (input)="patch('reason', $any($event.target).value)"></textarea>
          </div>
        </div>
        <div class="modal-footer">
          <button class="btn btn-outline" (click)="ui.close('loanModal')">Cancel</button>
          <button class="btn btn-primary" (click)="submit()">Submit</button>
        </div>
      </div>
    </div>
  `,
  styles: [
    `
      .loan-emp-cell {
        white-space: nowrap;
      }
      .loan-type-badge {
        white-space: nowrap;
      }
      @media (max-width: 600px) {
        .loan-col-amt,
        .loan-col-emi,
        .loan-col-paid,
        .loan-col-bal,
        .loan-col-ten {
          display: none;
        }
      }
      @media (max-width: 400px) {
        .loan-col-status {
          display: none;
        }
      }
    `,
  ],
})
export class LoansComponent implements OnInit {
  protected readonly ui = inject(UiService);
  protected readonly toast = inject(ToastService);
  protected readonly session = inject(SessionService);
  private readonly api = inject(ApiService);
  protected readonly currencyService = inject(CurrencyService);

  protected readonly kpis = signal([
    { l: 'Total Disbursed', v: '0', c: 'var(--p)' },
    { l: 'Outstanding', v: '0', c: 'var(--danger)' },
    { l: 'Active Loans', v: '0', c: 'var(--warning)' },
    { l: 'Pending Approval', v: '0', c: 'var(--p)' },
  ]);

  protected readonly statusOptions: SelectOption[] = [
    { v: '', l: 'All Status' },
    { v: 'Active', l: 'Active' },
    { v: 'Pending', l: 'Pending' },
    { v: 'Closed', l: 'Closed' },
    { v: 'Rejected', l: 'Rejected' },
  ];

  protected readonly loanTypeOptions: SelectOption[] = [
    { v: 'Personal Loan', l: 'Personal Loan' },
    { v: 'Salary Advance', l: 'Salary Advance' },
    { v: 'Emergency Advance', l: 'Emergency Advance' },
  ];

  protected readonly status = signal('');

  protected readonly page = signal(1);
  protected readonly loans = serverPage({
    page: this.page,
    query: computed(() => ({ status: this.status() })),
    fetch: (query, page, pageSize) =>
      this.api.page<ApiLoan>('/loans', { ...query, page, pageSize }).pipe(
        map((res) => ({ total: res.total, items: res.items.map((loan) => this.toRow(loan)) })),
      ),
  });

  protected readonly form = signal({ employee: '', type: 'Personal Loan', amount: '', months: '', reason: '' });

  ngOnInit(): void {
    this.loadSummary();
  }

  private loadSummary(): void {
    this.api.loanSummary().subscribe({
      next: (summary) =>
        this.kpis.set([
          { l: 'Total Disbursed', v: this.money(summary.totalDisbursed), c: 'var(--p)' },
          { l: 'Outstanding', v: this.money(summary.outstanding), c: 'var(--danger)' },
          { l: 'Active Loans', v: `${summary.activeLoans}`, c: 'var(--warning)' },
          { l: 'Pending Approval', v: `${summary.pendingApproval}`, c: 'var(--p)' },
        ]),
      error: () => {},
    });
  }

  private toRow(loan: ApiLoan): Loan {
    return {
      apiId: loan.id,
      employeeId: loan.employeeId,
      n: loan.employeeName,
      t: loan.loanType,
      amt: loan.amount,
      emi: loan.emi,
      paid: loan.paidAmount,
      bal: loan.balance,
      ten: loan.status === 'Closed' ? 'Closed' : loan.tenureMonths > 0 ? `${loan.tenureMonths} mo` : ' · ',
      s: loan.status as Loan['s'],
    };
  }

  private money(value: number): string {
    return this.currencyService.format(value);
  }

  protected initials(name: string): string {
    return name
      .split(' ')
      .map((n) => n[0])
      .join('');
  }

  protected loanClass(s: Loan['s']): string {
    return `badge-${s === 'Active' ? 'success' : s === 'Pending' ? 'warning' : s === 'Rejected' ? 'danger' : 'info'}`;
  }

  protected openModal(): void {
    this.form.set({ employee: '', type: 'Personal Loan', amount: '', months: '', reason: '' });
    this.ui.open('loanModal');
  }

  protected patch(key: 'employee' | 'type' | 'amount' | 'months' | 'reason', value: string): void {
    this.form.update((f) => ({ ...f, [key]: value }));
  }

  protected approve(loan: Loan, ok: boolean): void {
    if (!loan.apiId) return;
    const request = ok ? this.api.approveLoan(loan.apiId) : this.api.rejectLoan(loan.apiId);
    request.subscribe({
      next: () => {
        this.toast.show(ok ? 'Approved!' : 'Rejected', ok ? 'success' : 'danger');
        this.loadSummary();
        this.loans.reload();
      },
      error: (error) => this.toast.show(extractApiError(error, 'Could not update the loan.'), 'danger'),
    });
  }

  protected submit(): void {
    const f = this.form();
    if (!f.employee) {
      this.toast.show('Choose an employee.', 'danger');
      return;
    }
    const loanType =
      f.type === 'Salary Advance' ? 'SalaryAdvance' : f.type === 'Emergency Advance' ? 'EmergencyAdvance' : 'PersonalLoan';

    this.api
      .createLoan({
        employeeId: f.employee,
        loanType,
        amount: Number(String(f.amount).replace(/[^0-9.]/g, '')) || 0,
        tenureMonths: Number(f.months) || 1,
        reason: f.reason,
      })
      .subscribe({
        next: () => {
          this.ui.close('loanModal');
          this.toast.show('Loan request submitted!');
          this.loadSummary();
          this.loans.reload();
        },
        error: (error) => this.toast.show(extractApiError(error, 'Could not submit the loan request.'), 'danger'),
      });
  }
}
