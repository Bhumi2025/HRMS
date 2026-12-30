import { UnchangedDirective } from '../../shared/unchanged.directive';
import { CommonModule } from '@angular/common';
import { Component, OnInit, OnDestroy, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api/api.service';
import {
  CompanyDetail,
  CompanyListItem,
  CompanyProvisioningResult,
  CreateCompanyRequest,
  UpdateCompanyRequest,
} from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { ToastService } from '../../core/services/toast.service';
import { SavedForm } from '../../core/utils/form-changes.util';
import { TablePaginationComponent, paginateSlice } from '../../shared/table-pagination.component';
import { NoAutofillDirective } from '../../shared/no-autofill.directive';

function emptyForm(): CreateCompanyRequest {
  return {
    name: '',
    code: '',
    adminFullName: '',
    adminEmail: '',
    contactName: '',
    contactEmail: '',
    timeZone: '',
  };
}

/**
 * Super Admin company management. Creates companies (each provisioning its own
 * dedicated database) and tracks provisioning + invitation status. Shows company
 * metadata only — never a company's business data.
 */
@Component({
  selector: 'app-companies',
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, NoAutofillDirective, UnchangedDirective],
  templateUrl: './companies.component.html',
})
export class CompaniesComponent implements OnInit, OnDestroy {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  protected readonly companies = signal<CompanyListItem[]>([]);
  protected readonly page = signal(1);
  protected readonly paginatedCompanies = computed(() => paginateSlice(this.companies(), this.page()));
  protected readonly loading = signal(false);
  protected search = '';

  protected readonly showCreate = signal(false);
  protected readonly showEdit = signal(false);
  protected readonly showDeleteConfirm = signal(false);
  protected readonly editingCompany = signal<CompanyListItem | null>(null);
  protected readonly companyToDelete = signal<CompanyListItem | null>(null);
  protected readonly saving = signal(false);
  protected readonly creationProgress = signal(0);
  protected readonly creationStage = signal('Initializing database...');
  private creationProgressTimer: ReturnType<typeof setInterval> | null = null;
  protected form: CreateCompanyRequest = emptyForm();
  protected editForm: UpdateCompanyRequest = {
    name: '',
    adminFullName: '',
    adminEmail: '',
    contactName: '',
    contactEmail: '',
    timeZone: '',
  };

  protected readonly detail = signal<CompanyDetail | null>(null);
  protected readonly showDetail = signal(false);
  protected readonly busyId = signal<string | null>(null);
  protected readonly activationUrl = signal<string | null>(null);

  ngOnInit(): void {
    this.load();
  }

  protected load(): void {
    this.loading.set(true);
    this.api.tenantCompanies(this.search).subscribe({
      next: (companies) => {
        this.companies.set(companies);
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.toast.show('Could not load companies.', 'danger');
      },
    });
  }

  protected openCreate(): void {
    this.form = emptyForm();
    this.showCreate.set(true);
  }

  protected closeCreate(): void {
    this.showCreate.set(false);
  }

  ngOnDestroy(): void {
    if (this.creationProgressTimer) {
      clearInterval(this.creationProgressTimer);
      this.creationProgressTimer = null;
    }
  }

  private startCreationProgress(): void {
    if (this.creationProgressTimer) clearInterval(this.creationProgressTimer);
    this.creationProgress.set(12);
    this.creationStage.set('Connecting to cluster & allocating database...');

    const stages = [
      { at: 600, pct: 32, label: 'Allocating dedicated database schema...' },
      { at: 1300, pct: 58, label: 'Applying EF Core migrations & system tables...' },
      { at: 2200, pct: 78, label: 'Configuring default roles & admin security...' },
      { at: 3000, pct: 92, label: 'Registering tenant in central company registry...' },
    ];

    const start = Date.now();
    this.creationProgressTimer = setInterval(() => {
      const elapsed = Date.now() - start;
      for (let i = stages.length - 1; i >= 0; i--) {
        if (elapsed >= stages[i].at) {
          if (this.creationProgress() < stages[i].pct) {
            this.creationProgress.set(stages[i].pct);
            this.creationStage.set(stages[i].label);
          }
          break;
        }
      }
      if (this.creationProgress() >= 92 && this.creationProgress() < 96) {
        this.creationProgress.update((p) => Math.min(96, p + 1));
      }
    }, 250);
  }

  protected save(): void {
    if (!this.form.name?.trim() || !this.form.adminFullName?.trim() || !this.form.adminEmail?.trim()) {
      this.toast.show('Company name, administrator name and email are required.', 'warning');
      return;
    }

    this.saving.set(true);
    this.startCreationProgress();

    this.api.createTenantCompany(this.form).subscribe({
      next: (result) => {
        if (this.creationProgressTimer) {
          clearInterval(this.creationProgressTimer);
          this.creationProgressTimer = null;
        }
        this.creationProgress.set(100);
        this.creationStage.set('Provisioning complete!');

        setTimeout(() => {
          this.saving.set(false);
          this.creationProgress.set(0);
          this.showCreate.set(false);
          this.handleResult(result);
          this.load();
        }, 450);
      },
      error: (error) => {
        if (this.creationProgressTimer) {
          clearInterval(this.creationProgressTimer);
          this.creationProgressTimer = null;
        }
        this.saving.set(false);
        this.creationProgress.set(0);
        this.toast.show(error?.error?.title ?? 'Could not create the company.', 'danger');
      },
    });
  }

  protected readonly savedEdit = new SavedForm();

  protected edit(company: CompanyListItem): void {
    this.editingCompany.set(company);
    const initial = {
      name: company.name,
      adminFullName: company.adminFullName,
      adminEmail: company.adminEmail,
      contactName: company.contactName ?? '',
      contactEmail: company.contactEmail ?? '',
      timeZone: company.timeZone ?? '',
    };
    this.editForm = { ...initial };
    this.savedEdit.set(initial);
    this.showEdit.set(true);

    this.api.tenantCompany(company.id).subscribe({
      next: (d) => {
        if (this.editingCompany()?.id !== company.id) return;
        this.savedEdit.set({
          name: d.name,
          adminFullName: d.adminFullName,
          adminEmail: d.adminEmail,
          contactName: d.contactName,
          contactEmail: d.contactEmail,
          timeZone: d.timeZone,
        });
        this.editForm = {
          name: this.editForm.name === initial.name ? d.name : this.editForm.name,
          adminFullName: this.editForm.adminFullName === initial.adminFullName ? d.adminFullName : this.editForm.adminFullName,
          adminEmail: this.editForm.adminEmail === initial.adminEmail ? d.adminEmail : this.editForm.adminEmail,
          contactName: this.editForm.contactName === initial.contactName ? (d.contactName ?? '') : this.editForm.contactName,
          contactEmail: this.editForm.contactEmail === initial.contactEmail ? (d.contactEmail ?? '') : this.editForm.contactEmail,
          timeZone: this.editForm.timeZone === initial.timeZone ? (d.timeZone ?? '') : this.editForm.timeZone,
        };
      },
      error: () => { },
    });
  }

  protected closeEdit(): void {
    this.showEdit.set(false);
    this.editingCompany.set(null);
  }

  protected saveEdit(): void {
    const c = this.editingCompany();
    if (!c) return;
    if (!this.editForm.name?.trim() || !this.editForm.adminFullName?.trim() || !this.editForm.adminEmail?.trim()) {
      this.toast.show('Company name, administrator name, and administrator email are required.', 'warning');
      return;
    }

    const payload: UpdateCompanyRequest = {
      name: this.editForm.name.trim(),
      adminFullName: this.editForm.adminFullName.trim(),
      adminEmail: this.editForm.adminEmail.trim(),
      contactName: this.editForm.contactName?.trim() ?? '',
      contactEmail: this.editForm.contactEmail?.trim() ?? '',
      timeZone: this.editForm.timeZone?.trim() || undefined,
    };
    const adminEmailChanged = payload.adminEmail!.toLowerCase() !== (c.adminEmail || '').trim().toLowerCase();

    this.saving.set(true);
    this.api.updateTenantCompany(c.id, payload).subscribe({
      next: (updated) => {
        this.saving.set(false);
        this.showEdit.set(false);
        this.editingCompany.set(null);
        this.companies.update((list) =>
          list.map((item) =>
            item.id === updated.id
              ? {
                  ...item,
                  name: updated.name,
                  adminFullName: updated.adminFullName,
                  adminEmail: updated.adminEmail,
                  contactName: updated.contactName ?? null,
                  contactEmail: updated.contactEmail ?? null,
                  timeZone: updated.timeZone ?? null,
                  invitationStatus: updated.invitationStatus,
                  invitationSentAtUtc: updated.invitationSentAtUtc,
                  invitationError: updated.invitationError,
                }
              : item
          )
        );
        if (adminEmailChanged) {
          if (updated.activationUrl) {
            this.activationUrl.set(updated.activationUrl);
            this.toast.show('Company updated and password reset link sent to the new administrator email.', 'success');
          } else {
            this.toast.show(
              updated.invitationError
                ? `Company updated, but sending password reset email failed: ${updated.invitationError}`
                : 'Company updated and password reset link sent to the new administrator email.',
              updated.invitationError ? 'warning' : 'success'
            );
          }
        } else {
          this.toast.show('Company details updated successfully.', 'success');
        }
        this.load();
      },
      error: (error) => {
        this.saving.set(false);
        this.toast.show(
          error?.error?.message ?? error?.error?.detail ?? error?.error?.title ?? 'Could not update the company.',
          'danger'
        );
      },
    });
  }

  protected confirmDelete(company: CompanyListItem): void {
    if (company.isDefault) {
      this.toast.show('The default company cannot be deleted.', 'warning');
      return;
    }
    this.companyToDelete.set(company);
    this.showDeleteConfirm.set(true);
  }

  protected cancelDelete(): void {
    this.companyToDelete.set(null);
    this.showDeleteConfirm.set(false);
  }

  protected deleteCompany(): void {
    const c = this.companyToDelete();
    if (!c) return;

    this.saving.set(true);
    this.api.deleteTenantCompany(c.id).subscribe({
      next: () => {
        this.saving.set(false);
        this.showDeleteConfirm.set(false);
        this.companyToDelete.set(null);
        this.toast.show(`Company "${c.name}" and its dedicated database deleted successfully.`, 'success');
        this.load();
      },
      error: (error) => {
        this.saving.set(false);
        this.toast.show(error?.error?.title ?? 'Could not delete the company.', 'danger');
      },
    });
  }

  protected view(company: CompanyListItem): void {
    this.busyId.set(company.id);
    this.api.tenantCompany(company.id).subscribe({
      next: (detail) => {
        this.busyId.set(null);
        this.detail.set(detail);
        this.showDetail.set(true);
      },
      error: () => {
        this.busyId.set(null);
        this.toast.show('Could not load company details.', 'danger');
      },
    });
  }

  protected retry(company: CompanyListItem): void {
    this.busyId.set(company.id);
    this.api.retryProvisioning(company.id).subscribe({
      next: (result) => {
        this.busyId.set(null);
        this.handleResult(result);
        this.load();
      },
      error: (error) => {
        this.busyId.set(null);
        this.toast.show(error?.error?.title ?? 'Retry failed.', 'danger');
      },
    });
  }

  protected resend(company: CompanyListItem): void {
    this.busyId.set(company.id);
    this.api.resendInvitation(company.id).subscribe({
      next: (result) => {
        this.busyId.set(null);
        this.load();
        if (result.activationUrl) {
          this.activationUrl.set(result.activationUrl);
          this.toast.show('Invitation reissued — copy the activation link below.', 'success');
        } else {
          this.toast.show(result.error ? `Email failed: ${result.error}` : 'Invitation sent.', 'warning');
        }
      },
      error: (error) => {
        this.busyId.set(null);
        this.toast.show(error?.error?.title ?? 'Could not resend the invitation.', 'danger');
      },
    });
  }

  protected toggleStatus(company: CompanyListItem): void {
    if (company.isDefault) {
      this.toast.show('The default company cannot be suspended.', 'warning');
      return;
    }

    const reactivating = (company.status || '').toLowerCase() === 'suspended';
    this.busyId.set(company.id);
    const request = reactivating
      ? this.api.activateTenantCompany(company.id)
      : this.api.suspendTenantCompany(company.id);

    request.subscribe({
      next: () => {
        this.busyId.set(null);
        this.toast.show(reactivating ? 'Company activated.' : 'Company suspended.', 'success');
        this.load();
      },
      error: (error) => {
        this.busyId.set(null);
        this.toast.show(error?.error?.title ?? 'Action failed.', 'danger');
      },
    });
  }

  protected copyLink(): void {
    const url = this.activationUrl();
    if (!url) return;
    void navigator.clipboard
      ?.writeText(url)
      .then(() => this.toast.show('Activation link copied.', 'success'))
      .catch(() => this.toast.show('Copy failed — select the link manually.', 'warning'));
  }

  protected dismissLink(): void {
    this.activationUrl.set(null);
  }

  protected closeDetail(): void {
    this.showDetail.set(false);
    this.detail.set(null);
  }

  protected statusBadge(status: string): string {
    switch (status) {
      case 'Active':
        return 'badge-success';
      case 'Provisioning':
        return 'badge-warning';
      case 'Suspended':
        return 'badge-info';
      default:
        return 'badge-danger';
    }
  }

  protected inviteBadge(status: string): string {
    switch (status) {
      case 'Sent':
      case 'Accepted':
        return 'badge-success';
      case 'Pending':
        return 'badge-warning';
      case 'Failed':
        return 'badge-danger';
      default:
        return 'badge-info';
    }
  }

  private handleResult(result: CompanyProvisioningResult): void {
    if (result.activationUrl) {
      this.activationUrl.set(result.activationUrl);
    }

    if (result.status === 'Failed' || result.error) {
      this.toast.show(`Provisioning failed: ${result.error ?? 'unknown error'}`, 'danger');
    } else {
      this.toast.show(`"${result.databaseName}" provisioned and ready.`, 'success');
    }
  }
}
