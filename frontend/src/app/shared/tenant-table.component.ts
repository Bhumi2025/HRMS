import { Component, computed, input, output } from '@angular/core';
import { CompanyListItem } from '../core/api/api.models';
import { ConfirmDialogOptions } from '../core/services/confirm-dialog.service';
import { IconDirective } from '../core/icons/icon.directive';

/** The same question on every Super Admin page before a company is suspended or activated. */
export function tenantStatusQuestion(company: CompanyListItem): ConfirmDialogOptions {
  return company.status === 'Suspended'
    ? {
        title: 'Activate Company',
        message: `Are you sure you want to activate '${company.name}'? Its administrators and employees will be able to sign in again.`,
        confirmText: 'Activate',
        tone: 'primary',
      }
    : {
        title: 'Suspend Company',
        message: `Are you sure you want to suspend '${company.name}'? Its administrators and employees will not be able to sign in until you activate it again.`,
        confirmText: 'Suspend',
        tone: 'danger',
      };
}

/** Database name of a company, drawn the same way on every Super Admin page. */
@Component({
  selector: 'app-tenant-database',
  imports: [IconDirective],
  template: `<span class="db"><span [appIcon]="'grid'"></span>{{ name() || '—' }}</span>`,
  styles: `
    .db {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      padding: 4px 10px;
      background: var(--surface-2);
      border: 1px solid var(--border);
      border-radius: 6px;
      font-family: var(--font-mono);
      font-size: 11.5px;
      font-weight: 600;
      color: var(--text);
      overflow-wrap: anywhere;
    }
  `,
})
export class TenantDatabaseComponent {
  readonly name = input<string | null | undefined>();
}

/** Shows what state a company is in. It is only a label: the buttons next to it change the state. */
@Component({
  selector: 'app-tenant-status',
  template: `<span class="badge" [class]="tone()">{{ status() }}</span>`,
})
export class TenantStatusComponent {
  readonly status = input.required<string>();
  protected readonly tone = computed(() =>
    this.status() === 'Active' ? 'badge-success' : this.status() === 'Provisioning' ? 'badge-warning' : 'badge-danger',
  );
}

/** Buttons for one company. Each is named after what it does, not after the current state. */
@Component({
  selector: 'app-tenant-actions',
  imports: [IconDirective],
  template: `
    @if (!company().isDefault && (company().status === 'Active' || suspended())) {
      <button type="button" class="toggle" [class.activate]="suspended()" [disabled]="busy()" (click)="toggleStatus.emit()">
        {{ suspended() ? 'Activate' : 'Suspend' }}
      </button>
    }
    <button type="button" class="tbl-btn" data-tooltip="View details" aria-label="View details" [disabled]="busy()" (click)="view.emit()">
      <span [appIcon]="'eye'"></span>
    </button>
    <button type="button" class="tbl-btn" data-tooltip="Edit company" aria-label="Edit company" [disabled]="busy()" (click)="edit.emit()">
      <span [appIcon]="'edit'"></span>
    </button>
    @if (company().status === 'Failed' || company().status === 'Provisioning' || company().provisioningError) {
      <button type="button" class="tbl-btn" data-tooltip="Retry setup" aria-label="Retry setup" [disabled]="busy()" (click)="retry.emit()">
        <span [appIcon]="'sync'"></span>
      </button>
    }
    @if (!company().isDefault) {
      <button type="button" class="tbl-btn danger" data-tooltip="Delete company" aria-label="Delete company" [disabled]="busy()" (click)="remove.emit()">
        <span [appIcon]="'trash'"></span>
      </button>
    }
  `,
  styles: `
    :host {
      display: inline-flex;
      align-items: center;
      justify-content: flex-end;
      gap: 8px;
    }
    .toggle {
      min-width: 78px;
      height: 28px;
      padding: 0 12px;
      border-radius: 6px;
      border: 1px solid var(--warning);
      background: var(--surface);
      color: var(--warning-text);
      font-size: 11.5px;
      font-weight: 700;
      cursor: pointer;
    }
    .toggle.activate {
      border-color: var(--success);
      color: var(--success-text);
    }
    .toggle:hover:not(:disabled) {
      background: var(--warning-soft);
    }
    .toggle.activate:hover:not(:disabled) {
      background: var(--success-soft);
    }
    button:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }
    .tbl-btn[data-tooltip]::after {
      right: 0;
      left: auto;
      transform: none;
      white-space: nowrap;
    }
  `,
})
export class TenantActionsComponent {
  readonly company = input.required<CompanyListItem>();
  readonly busy = input(false);
  readonly toggleStatus = output<void>();
  readonly view = output<void>();
  readonly edit = output<void>();
  readonly retry = output<void>();
  readonly remove = output<void>();
  protected readonly suspended = computed(() => this.company().status === 'Suspended');
}
