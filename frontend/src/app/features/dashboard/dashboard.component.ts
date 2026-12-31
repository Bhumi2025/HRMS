import { formatDisplayDate } from '../../core/utils/date.util';
import { CommonModule } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { ApiService } from '../../core/api/api.service';
import { SessionService } from '../../core/services/session.service';
import { TemplateDashboardComponent } from './template-dashboard.component';
import { SuperAdminDashboardComponent } from './super-admin-dashboard.component';

/** Routes `/dashboard` based on role: Super Admin platform dashboard vs single-page HR workspace dashboard. */
@Component({
  selector: 'app-dashboard',
  imports: [CommonModule, TemplateDashboardComponent, SuperAdminDashboardComponent],
  template: `
    @if (isSuperAdmin()) {
      <app-super-admin-dashboard />
    } @else {
      @if (probationAlerts().length > 0) {
        <div class="alert alert-warning" style="margin-bottom: 12px; padding: 10px 14px; border-radius: 8px; background: #fffbeb; border: 1px solid #fcd34d; color: #92400e; font-size: 13px; flex-shrink: 0;">
          <strong>Probation Review Required:</strong>
          <span>{{ probationText() }}</span>
        </div>
      }
      <app-template-dashboard class="workspace-wrapper" />
    }
  `,
  styles: [
    `
      :host {
        display: flex;
        flex-direction: column;
        height: calc(100vh - 52px - 32px);
        max-height: calc(100vh - 52px - 32px);
        min-height: 0;
        overflow: hidden;
      }
      .workspace-wrapper {
        flex: 1;
        min-height: 0;
        height: 100%;
        overflow: hidden;
        display: flex;
        flex-direction: column;
      }
      @media (max-width: 1024px) {
        :host {
          height: auto !important;
          max-height: none !important;
          overflow-y: visible !important;
          display: block !important;
        }
        .workspace-wrapper {
          height: auto !important;
          max-height: none !important;
          overflow-y: visible !important;
          display: block !important;
        }
      }
    `,
  ],
})
export class DashboardComponent implements OnInit {
  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);
  protected readonly isSuperAdmin = computed(() => this.session.activeRole() === 'Super Admin');
  protected readonly probationAlerts = signal<any[]>([]);
  /** The first few names; a long list would fill the page. */
  protected readonly probationText = computed(() => {
    const list = this.probationAlerts();
    const names = list.slice(0, 5).map((p) => `${p.employeeName} (${p.employeeCode}, ended ${formatDisplayDate(p.probationEndDate)})`).join('; ');
    return list.length > 5 ? `${names} and ${list.length - 5} more` : names;
  });

  ngOnInit(): void {
    if (this.session.activeRole() === 'Employee') {
      void this.router.navigateByUrl('/me/dashboard', { replaceUrl: true });
      return;
    }
    if (!this.isSuperAdmin()) {
      this.api.probationAlerts().subscribe({
        next: (list) => this.probationAlerts.set(list || []),
        error: () => { },
      });
    }
  }
}
