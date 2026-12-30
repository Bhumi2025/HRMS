import { UnchangedDirective } from '../../shared/unchanged.directive';
import { CommonModule } from '@angular/common';
import { Component, HostListener, OnInit, OnDestroy, computed, inject, signal, ViewChild, ElementRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { ApiService } from '../../core/api/api.service';
import { BranchDto,
  CompanyDetail,
  CompanyListItem,
  CompanyProvisioningResult,
  CreateCompanyRequest,
  DepartmentDto,
  DesignationDto,
  SaveCompanySettingsRequest,
  UpdateCompanyRequest,
  STANDARD_TIMEZONES,
  defaultTimeZone,
} from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { ConfirmDialogService } from '../../core/services/confirm-dialog.service';
import { CanComponentDeactivate } from '../../core/guards/unsaved-changes.guard';
import { PermissionService } from '../../core/services/permission.service';
import { SessionService } from '../../core/services/session.service';
import { ToastService } from '../../core/services/toast.service';
import { CurrencyService } from '../../core/services/currency.service';
import { ACCEPT_IMG_TYPES, validateImageFile } from '../../core/utils/file-validator';
import { ModalBackdropTracker, extractApiError, isValidEmail } from '../../core/utils/validation.util';
import { TablePaginationComponent, tablePageSize } from '../../shared/table-pagination.component';
import { NoAutofillDirective } from '../../shared/no-autofill.directive';
import { DateRangePickerComponent, DateRangeValue } from '../../shared/date-range-picker.component';
import { SelectComponent, SelectOption } from '../../shared/select.component';
import { LocationFieldsComponent, LocationValue, NEW_LOCATION } from '../../shared/location-fields.component';
import { serverPage } from '../../core/server-page';
import { serverSearch } from '../../core/server-search';
import { formKey } from '../../core/utils/form-changes.util';
import { TenantActionsComponent, TenantDatabaseComponent, TenantStatusComponent, tenantStatusQuestion } from '../../shared/tenant-table.component';
import { map } from 'rxjs';

export type CompanyTab = 'directory' | 'profile' | 'departments' | 'designations' | 'branches';

export interface CompanyRow {
  id: string;
  srNo: number;
  companyLogo: string;
  name: string;
  code: string;
  brandName?: string;
  proprietor: string;
  contactEmail?: string;
  contactNumber?: string;
  addressLine1?: string;
  addressLine2?: string;
  timeZone?: string;
  registrationNumber?: string;
}

export interface DepartmentRow {
  id: string;
  srNo: number;
  name: string;
  code: string;
  employeeCount: number;
  description?: string;
}

export interface DesignationRow {
  id: string;
  srNo: number;
  name: string;
  employeeCount: number;
  grade?: string;
  department?: string;
  description?: string;
}

export interface HolidayRow {
  id: string;
  srNo: number;
  name: string;
  date: string;
  endDate?: string | null;
  dayLabel: string;
  description?: string | null;
  icon?: string | null;
}

function emptyTenantForm(): CreateCompanyRequest {
  return {
    name: '',
    code: '',
    adminFullName: '',
    adminEmail: '',
    contactName: '',
    contactEmail: '',
    timeZone: 'UTC',
    logoUrl: '',
  };
}

@Component({
  selector: 'app-company',
  standalone: true,
  imports: [CommonModule, FormsModule, IconDirective, TablePaginationComponent, NoAutofillDirective, DateRangePickerComponent, SelectComponent, LocationFieldsComponent, TenantActionsComponent, TenantDatabaseComponent, TenantStatusComponent, UnchangedDirective],
  template: `
    <div class="company-page">
      @if (!isSuperAdmin()) {
        <!-- Top Navigation Tabs (Fixed at Top - Red Highlighted Portion) -->
        <div class="card p-0 company-tabs-bar" style="margin-bottom: 14px; border-radius: 10px; overflow: hidden; border: 1px solid var(--border);">
          <div style="display: flex; gap: 4px; border-bottom: 1px solid var(--border); background: var(--surface); padding: 4px 16px 0 16px; overflow-x: auto; overflow-y: hidden; scrollbar-width: none;">
            @for (tab of displayTabs(); track tab.id) {
              <button
                class="tab-btn"
                [class.active]="activeTab() === tab.id"
                (click)="selectTab(tab.id)"
                style="margin-bottom: 0; flex-shrink: 0; padding: 12px 22px; font-weight: 700; font-size: 13.5px; border: none; background: transparent; cursor: pointer; border-bottom: 2.5px solid transparent; transition: all .15s; white-space: nowrap;"
                [style.border-bottom-color]="activeTab() === tab.id ? 'var(--p)' : 'transparent'"
                [style.color]="activeTab() === tab.id ? 'var(--p)' : 'var(--muted)'"
              >
                {{ tab.label }}
              </button>
            }
          </div>
        </div>
      }

      <!-- Scrollable Content Area (Yellow Highlighted Portion) -->
      <div class="company-content-scroll">
        @if (activeTab() === 'profile') {
          <!-- Company Profile & Branding Widgets -->
          @if (loadingProfile()) {
            <div style="text-align: center; padding: 48px; color: var(--muted);">
              <div class="spinner-sm" style="width: 24px; height: 24px; margin: 0 auto 8px auto; border: 2px solid var(--border); border-top-color: var(--p); border-radius: 50%; animation: spin .8s linear infinite;"></div>
              <div>Loading company profile...</div>
            </div>
          } @else {
            @if (!canEditCompany()) {
              <div class="alert alert-info" style="margin-bottom: 16px; display: flex; align-items: center; gap: 8px;">
                <span [appIcon]="'info'"></span>
                <span>You have read-only access to company settings. Only authorized administrators can modify these fields.</span>
              </div>
            }

            <form (ngSubmit)="saveCompanyProfile()" (submit)="$event.preventDefault()">
              <!-- Widget 1: Company Branding & Logo -->
              <div class="card" style="margin-bottom: 18px; border-radius: 10px; border: 1px solid var(--border);">
                <div class="card-header" style="background: var(--surface); padding: 14px 20px; border-bottom: 1px solid var(--border);">
                  <div class="card-title" style="display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 15px; color: var(--text);">
                    <span [appIcon]="'building'"></span> Company Branding &amp; Logo
                  </div>
                </div>
                <div class="card-body" style="padding: 20px;">
                  <div style="display: flex; align-items: center; gap: 20px; flex-wrap: wrap;">
                    <!-- Logo Preview Box -->
                    <div style="width: 120px; height: 120px; border-radius: 12px; background: var(--bg); border: 2px dashed var(--border); display: flex; align-items: center; justify-content: center; overflow: hidden; position: relative;">
                      @if (profileForm.logoUrl && !logoLoadFailed()) {
                        <img [src]="profileForm.logoUrl" alt="Company Logo" (error)="logoLoadFailed.set(true)" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 8px;" />
                      } @else {
                        <div style="text-align: center; color: var(--muted);">
                          <span [appIcon]="'company'" style="font-size: 28px; display: block; margin-bottom: 4px;"></span>
                          <span style="font-size: 11px;">No Logo</span>
                        </div>
                      }
                    </div>

                    <!-- Logo Upload Actions -->
                    <div style="flex: 1; min-width: 240px;">
                      <div style="font-size: 13px; font-weight: 600; color: var(--text); margin-bottom: 4px;">
                        Brand Logo (PNG, JPG)
                      </div>
                      <div style="font-size: 12px; color: var(--muted); margin-bottom: 12px;">
                        Max file size: 2MB. Allowed formats: PNG and JPG only. Shown across sidebar, header, and login screen.
                      </div>
                      @if (canEditCompany()) {
                        <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
                          <label class="btn btn-primary btn-sm" [class.disabled]="uploadingLogo()" style="cursor: pointer; display: inline-flex; align-items: center; gap: 6px;">
                            <span [appIcon]="'upload'"></span>
                            {{ uploadingLogo() ? 'Uploading...' : 'Upload Logo' }}
                            <input type="file" (change)="onLogoSelected($event)" [accept]="acceptImgTypes" style="display: none;" [disabled]="uploadingLogo()" />
                          </label>
                          @if (profileForm.logoUrl) {
                            <button type="button" class="btn btn-outline btn-sm text-danger" (click)="removeLogo()" [disabled]="uploadingLogo()">
                              <span [appIcon]="'trash'"></span> Remove
                            </button>
                          }
                        </div>
                      }
                    </div>
                  </div>
                </div>
              </div>

              <!-- Widget 2: General Information -->
              <div class="card" style="margin-bottom: 18px; border-radius: 10px; border: 1px solid var(--border);">
                <div class="card-header" style="background: var(--surface); padding: 14px 20px; border-bottom: 1px solid var(--border);">
                  <div class="card-title" style="display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 15px; color: var(--text);">
                    <span [appIcon]="'info'"></span> General Information
                  </div>
                </div>
                <div class="card-body" style="padding: 20px;">
                  <div class="row" style="display: flex; flex-wrap: wrap; gap: 16px;">
                    <div style="flex: 1; min-width: 260px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Company Name <span class="text-danger">*</span></label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.companyName" name="companyName" required [disabled]="!canEditCompany()" placeholder="e.g. Acme Corporation" />
                    </div>
                    <div style="flex: 1; min-width: 260px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Official HR Email <span class="text-danger">*</span></label>
                      <input class="form-control" type="email" [(ngModel)]="profileForm.hrEmail" name="hrEmail" required [disabled]="!canEditCompany()" placeholder="hr@acme.com" />
                    </div>
                    <div style="flex: 1; min-width: 220px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Time Zone <span class="text-danger">*</span></label>
                      <app-select
                        width="100%"
                        [options]="profileTimeZoneOptions"
                        [(ngModel)]="profileForm.timeZone"
                        name="timeZone"
                        [disabled]="!canEditCompany()"
                      />
                    </div>
                    <div style="flex: 1; min-width: 220px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Payroll Currency <span class="text-danger">*</span></label>
                      <app-select
                        width="100%"
                        [options]="profileCurrencyOptions"
                        [(ngModel)]="profileForm.payrollCurrency"
                        name="payrollCurrency"
                        [disabled]="!canEditCompany()"
                      />
                    </div>
                    <div style="flex: 1; min-width: 220px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Working Days / Week <span class="text-danger">*</span></label>
                      <app-select
                        width="100%"
                        [options]="workingDaysOptions"
                        [(ngModel)]="profileForm.workingDaysPerWeek"
                        name="workingDaysPerWeek"
                        [disabled]="!canEditCompany()"
                      />
                      <div style="font-size: 11px; color: var(--muted); margin-top: 4px;">
                        Controls weekly-off markers in Attendance Muster and working-day calculations in Payroll.
                      </div>
                    </div>
                  </div>
                </div>
              </div>

              <!-- Widget 3: Tax & Statutory Registration -->
              <div class="card" style="margin-bottom: 18px; border-radius: 10px; border: 1px solid var(--border);">
                <div class="card-header" style="display: flex; justify-content: space-between; align-items: center; background: var(--surface); padding: 14px 20px; border-bottom: 1px solid var(--border);">
                  <div class="card-title" style="display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 15px; color: var(--text);">
                    <span [appIcon]="'documents'"></span> Tax &amp; Statutory Registration
                  </div>
                  <span class="badge badge-info" style="font-size: 11px;">Configurable Field Labels</span>
                </div>
                <div class="card-body" style="padding: 20px;">
                  <div class="row" style="display: flex; flex-wrap: wrap; gap: 16px;">
                    <div style="flex: 1; min-width: 260px; background: var(--bg); padding: 16px; border-radius: 8px; border: 1px solid var(--border);">
                      <label class="form-label" style="font-weight: 600; font-size: 12px; color: var(--muted);">Tax Label (e.g. VAT / GSTIN / Tax ID)</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.taxNumberLabel" name="taxNumberLabel" [disabled]="!canEditCompany()" placeholder="e.g. VAT No. / Tax ID" style="margin-bottom: 8px;" />
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">{{ profileForm.taxNumberLabel || 'Tax Number' }}</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.trn" name="trn" [disabled]="!canEditCompany()" placeholder="Enter registered tax number" />
                    </div>
                    <div style="flex: 1; min-width: 260px; background: var(--bg); padding: 16px; border-radius: 8px; border: 1px solid var(--border);">
                      <label class="form-label" style="font-weight: 600; font-size: 12px; color: var(--muted);">Registration Label (e.g. Company Reg No.)</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.registrationNumberLabel" name="registrationNumberLabel" [disabled]="!canEditCompany()" placeholder="e.g. Company Reg No." style="margin-bottom: 8px;" />
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">{{ profileForm.registrationNumberLabel || 'Registration Number' }}</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.tradeLicense" name="tradeLicense" [disabled]="!canEditCompany()" placeholder="Enter license / registration number" />
                    </div>
                  </div>
                </div>
              </div>

              <!-- Widget 4: Contact & Location Details -->
              <div class="card" style="margin-bottom: 18px; border-radius: 10px; border: 1px solid var(--border);">
                <div class="card-header" style="background: var(--surface); padding: 14px 20px; border-bottom: 1px solid var(--border);">
                  <div class="card-title" style="display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 15px; color: var(--text);">
                    <span [appIcon]="'pin'"></span> Contact &amp; Location Details
                  </div>
                </div>
                <div class="card-body" style="padding: 20px;">
                  <div class="row" style="display: flex; flex-wrap: wrap; gap: 16px; margin-bottom: 16px;">
                    <div style="flex: 1; min-width: 220px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Phone Number</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.phone" name="phone" [disabled]="!canEditCompany()" placeholder="+44 7700 900123" />
                    </div>
                    <div style="flex: 1; min-width: 220px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Website</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.website" name="website" [disabled]="!canEditCompany()" placeholder="https://example.com" />
                    </div>
                    <div style="flex: 1; min-width: 180px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Industry</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.industry" name="industry" [disabled]="!canEditCompany()" placeholder="e.g. Information Technology" />
                    </div>
                  </div>
                  <div class="row" style="display: flex; flex-wrap: wrap; gap: 16px;">
                    <div style="flex: 2; min-width: 260px;">
                      <label class="form-label" style="font-weight: 600; font-size: 13px;">Address</label>
                      <input class="form-control" type="text" [(ngModel)]="profileForm.address" name="address" [disabled]="!canEditCompany()" placeholder="Street, Building, Suite" />
                    </div>
                    <app-location-fields [value]="profileForm" [disabled]="!canEditCompany()" (valueChange)="patchProfileLocation($event)" />
                  </div>
                </div>
              </div>

              <!-- Office location for punches -->
              <div class="card" style="margin-bottom: 18px; border-radius: 10px; border: 1px solid var(--border);">
                <div class="card-header" style="background: var(--surface); padding: 14px 20px; border-bottom: 1px solid var(--border);">
                  <div class="card-title" style="display: flex; align-items: center; gap: 8px; font-weight: 700; font-size: 15px; color: var(--text);">
                    <span [appIcon]="'pin'"></span> Office Location for Punching
                  </div>
                </div>
                <div class="card-body" style="padding: 20px;">
                  <div style="font-size: 12.5px; color: var(--muted); margin-bottom: 12px;">
                    Face and terminal punches are accepted only within this distance of the office. Leave latitude and longitude empty to accept punches from anywhere.
                  </div>
                  <div class="row" style="display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-end;">
                    <div style="flex: 1; min-width: 160px;">
                      <label class="form-label" for="officeLat" style="font-weight: 600; font-size: 13px;">Latitude</label>
                      <input id="officeLat" class="form-control" type="number" step="any" min="-90" max="90" [(ngModel)]="profileForm.officeLatitude" name="officeLatitude" [disabled]="!canEditCompany()" />
                    </div>
                    <div style="flex: 1; min-width: 160px;">
                      <label class="form-label" for="officeLng" style="font-weight: 600; font-size: 13px;">Longitude</label>
                      <input id="officeLng" class="form-control" type="number" step="any" min="-180" max="180" [(ngModel)]="profileForm.officeLongitude" name="officeLongitude" [disabled]="!canEditCompany()" />
                    </div>
                    <div style="flex: 1; min-width: 160px;">
                      <label class="form-label" for="officeRadius" style="font-weight: 600; font-size: 13px;">Allowed distance (metres)</label>
                      <input id="officeRadius" class="form-control" type="number" min="20" max="5000" [(ngModel)]="profileForm.officeRadiusMeters" name="officeRadiusMeters" [disabled]="!canEditCompany()" />
                    </div>
                    @if (canEditCompany()) {
                      <button type="button" class="btn btn-outline" [disabled]="locating()" (click)="useCurrentLocation()">
                        {{ locating() ? 'Finding location...' : 'Use my current location' }}
                      </button>
                    }
                  </div>
                </div>
              </div>

              <!-- Action Footer -->
              @if (canEditCompany()) {
                <div class="company-save-bar">
                  @if (isProfileDirty()) {
                    <span style="font-size: 12.5px; color: #b45309; font-weight: 600;">You have unsaved changes</span>
                  }
                  <button type="submit" class="btn btn-primary" [disabled]="savingProfile()" [unchanged]="!isProfileDirty()" style="display: inline-flex; align-items: center; gap: 8px; padding: 9px 22px;">
                    <span [appIcon]="'check'"></span>
                    {{ savingProfile() ? 'Saving Profile...' : 'Save Profile Changes' }}
                  </button>
                </div>
              }
            </form>
          }
        } @else {
          @if (isSuperAdmin() && activeTab() === 'directory' && activationUrl(); as url) {
            <div class="alert alert-warning" style="display: flex; flex-direction: column; gap: 8px; margin-bottom: 16px;">
              <div style="display: flex; justify-content: space-between; align-items: center; gap: 12px;">
                <strong>{{ activationEmailError() ? 'The email could not be sent. Copy this link and give it to the administrator yourself.' : 'Password Reset / Activation Link (also emailed to administrator)' }}</strong>
                <button type="button" class="btn btn-ghost btn-sm" (click)="dismissActivationLink()"><span [appIcon]="'x'"></span></button>
              </div>
              @if (activationEmailError(); as reason) {
                <div style="font-size: 12px; overflow-wrap: anywhere;">{{ emailErrorText(reason) }}</div>
              }
              <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
                <input class="form-control" type="text" [value]="url" readonly style="flex: 1; min-width: 260px;" />
                <button type="button" class="btn btn-outline btn-sm" style="display: flex; align-items: center; gap: 6px;" (click)="copyActivationLink()">
                  <span [appIcon]="'link'"></span> Copy
                </button>
              </div>
            </div>
          }
          <!-- Main Card Container for tables: directory, departments, designations, holiday -->
          <div class="card p-0" style="border-radius: 10px; overflow: visible; border: 1px solid var(--border);">
            <!-- Card Header with Title and Filter/Plus buttons -->
            <div style="display: flex; justify-content: space-between; align-items: center; padding: 14px 20px; background: var(--surface); border-bottom: 1px solid var(--border); border-radius: 10px 10px 0 0; flex-wrap: wrap; gap: 10px;">
              <h4 style="margin: 0; font-weight: 700; font-size: 16px; color: var(--text);">
                {{ currentHeaderTitle() }}
              </h4>

              @if (isSuperAdmin() && activeTab() === 'directory') {
                <!-- Super Admin Tenant Companies Search Header + New Company Button -->
                <div class="sa-company-controls" style="display: flex; align-items: center; gap: 12px; flex-wrap: wrap;">
                  <div class="input-group sa-search-box" style="max-width: 280px; position: relative; display: flex; align-items: center;">
                    <span class="input-icon" [appIcon]="'search'"></span>
                    <input 
                      #tenantSearchInput
                      class="form-control" 
                      type="search" 
                      id="sa_tenant_search_filter"
                      name="sa_tenant_search_filter"
                      placeholder="Search name, code, email..." 
                      autocomplete="off"
                      autocorrect="off"
                      autocapitalize="off"
                      spellcheck="false"
                      data-lpignore="true"
                      data-1p-ignore="true"
                      data-form-type="other"
                      role="searchbox"
                      style="padding-right: 28px;"
                      [ngModel]="tenantSearch()" 
                      (ngModelChange)="tenantSearch.set($event); tenantPage.set(1)" 
                    />
                    @if (tenantSearch()) {
                      <button aria-label="Clear" 
                        type="button" 
                        (click)="clearTenantSearch()"
                        style="position: absolute; right: 8px; background: none; border: none; font-size: 13px; cursor: pointer; color: var(--muted); padding: 2px 4px; display: flex; align-items: center;"
                        title="Clear search"
                      >
                        ✕
                      </button>
                    }
                  </div>
                  <button class="btn btn-primary btn-sm sa-new-btn" style="display: flex; align-items: center; gap: 6px;" (click)="openCreateTenant()">
                    <span [appIcon]="'plus'"></span> New Company
                  </button>
                </div>
              } @else {
                <div style="display: flex; align-items: center; gap: 8px; flex-wrap: wrap;">
                  @if (false) {
                    <div style="position: relative; display: flex; align-items: center;">
                      <span style="position: absolute; left: 10px; color: var(--muted); display: inline-flex; pointer-events: none;">
                        <span [appIcon]="'search'" style="font-size: 13px;"></span>
                      </span>
                      <input
                        #holidayToolbarSearch
                        type="search"
                        appNoAutofill
                        class="form-control"
                        placeholder="Search holidays..."
                        [value]="holidayFilterName()"
                        (input)="holidayFilterName.set($any($event.target).value); currentPage.set(1)"
                        (keydown.escape)="clearHolidayFilter(holidayToolbarSearch)"
                        style="width: 230px; font-size: 12.5px; padding: 6px 28px 6px 30px;"
                      />
                      @if (holidayFilterName()) {
                        <button
                          type="button"
                          (click)="clearHolidayFilter(holidayToolbarSearch)"
                          title="Clear search"
                          style="position: absolute; right: 6px; background: none; border: none; color: var(--muted); cursor: pointer; font-size: 12px; padding: 2px 4px;"
                        >
                          &#x2715;
                        </button>
                      }
                    </div>
                  } @else {
                    <button 
                      type="button"
                      class="btn btn-outline btn-sm action-icon-btn" 
                      [class.btn-primary]="showFilterRow()" 
                      (click)="toggleFilterRow()" 
                      [attr.data-tooltip]="showFilterRow() ? 'Hide Filters' : 'Filter'"
                      style="width: 34px; height: 34px; padding: 0; display: inline-flex; align-items: center; justify-content: center; border-radius: 6px;"
                    >
                      <span [appIcon]="'filter'"></span>
                    </button>
                  }
                  @if (activeTab() === 'branches' ? canManageBranches() : perms.canCreate('Company')) {
                    <button 
                      type="button"
                      class="btn btn-primary btn-sm action-icon-btn" 
                      (click)="openAddModal()" 
                      [attr.data-tooltip]="addTooltipText()"
                      style="width: 34px; height: 34px; padding: 0; display: inline-flex; align-items: center; justify-content: center; border-radius: 6px;"
                    >
                      <span [appIcon]="'plus'"></span>
                    </button>
                  }
                </div>
              }
            </div>

        <!-- TAB 1: SUPER ADMIN TENANT COMPANIES TABLE -->
        @if (activeTab() === 'directory' && isSuperAdmin()) {
          <!-- Desktop Table (visible > 768px) -->
          <div class="table-wrap desktop-tenant-table" style="overflow-x: auto;">
            <table style="width: 100%; border-collapse: collapse;">
              <thead>
                <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Company</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Database</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Administrator</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Status</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Invitation</th>
                  <th style="padding: 12px 16px; text-align: right; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Actions</th>
                </tr>
              </thead>
              <tbody>
                @if (!tenants.loaded()) {
                  <tr>
                    <td colspan="6" style="text-align: center; padding: 32px; color: var(--muted);">Loading tenant companies…</td>
                  </tr>
                } @else if (tenants.total() === 0 && !tenantSearch()) {
                  <tr>
                    <td colspan="6" style="text-align: center; padding: 32px; color: var(--muted);">No companies yet. Create one to provision its dedicated database.</td>
                  </tr>
                } @else {
                  @for (c of tenants.rows(); track c.id) {
                    <tr style="border-bottom: 1px solid var(--border);">
                      <td style="padding: 14px 16px;">
                        <div style="display: flex; align-items: center; gap: 12px;">
                          @if (c.logoUrl) {
                            <div style="width: 38px; height: 38px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); display: flex; align-items: center; justify-content: center; overflow: hidden; flex-shrink: 0;">
                              <img [src]="c.logoUrl" alt="Logo" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 2px;" />
                            </div>
                          } @else {
                            <div style="width: 38px; height: 38px; border-radius: 8px; border: 1px solid var(--border); background: var(--p-soft); color: var(--p); display: flex; align-items: center; justify-content: center; font-weight: 700; font-size: 13px; flex-shrink: 0;">
                              {{ (c.name || 'C').substring(0, 2).toUpperCase() }}
                            </div>
                          }
                          <div>
                            <button
                              type="button"
                              class="company-name-link"
                              (click)="viewTenant(c)"
                              title="View {{ c.name }} details & employees"
                            >
                              {{ c.name }}
                            </button>
                            <div style="display: flex; align-items: center; gap: 6px; margin-top: 4px;">
                              <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700;">{{ c.code }}</span>
                              @if (c.isDefault) {
                                <span class="badge badge-info">Default</span>
                              }
                            </div>
                          </div>
                        </div>
                      </td>
                      <td style="padding: 14px 16px;"><app-tenant-database [name]="c.databaseName" /></td>
                      <td style="padding: 14px 16px;">
                        <div style="font-weight: 600; font-size: 13px;">{{ c.adminFullName }}</div>
                        <div style="font-size: 11px; color: var(--muted);">{{ c.adminEmail }}</div>
                      </td>
                      <td style="padding: 14px 16px;"><app-tenant-status [status]="c.status" /></td>
                      <td style="padding: 14px 16px;">
                        <span class="badge" [ngClass]="inviteBadge(c.invitationStatus)">{{ c.invitationStatus }}</span>
                        @if (c.invitationStatus === 'Failed' && c.invitationError) {
                          <div style="font-size: 11px; color: var(--danger); margin-top: 4px; max-width: 260px; white-space: normal; overflow-wrap: anywhere;">{{ emailErrorText(c.invitationError) }}</div>
                        }
                        @if (canResendInvite(c)) {
                          <button type="button" class="btn btn-outline btn-sm" style="margin-top: 6px;" (click)="resendTenant(c)" [disabled]="busyTenantId() === c.id">
                            {{ busyTenantId() === c.id ? 'Please wait…' : 'Resend email' }}
                          </button>
                        }
                      </td>
                      <td style="padding: 14px 16px; text-align: right;">
                        <app-tenant-actions
                          [company]="c"
                          [busy]="busyTenantId() === c.id"
                          (toggleStatus)="toggleTenantStatus(c)"
                          (view)="viewTenant(c)"
                          (edit)="editTenant(c)"
                          (retry)="retryTenant(c)"
                          (remove)="confirmDeleteTenant(c)"
                        />
                      </td>
                    </tr>
                  } @empty {
                    <tr>
                      <td colspan="6" style="text-align: center; padding: 32px; color: var(--muted);">No companies match your search.</td>
                    </tr>
                  }
                }
              </tbody>
            </table>
          </div>

          <!-- Mobile Cards for Super Admin Tenant Companies (visible <= 768px) -->
          <div class="mobile-sa-company-list">
            @if (!tenants.loaded()) {
              <div style="text-align: center; padding: 32px; color: var(--muted);">Loading tenant companies…</div>
            } @else if (tenants.total() === 0 && !tenantSearch()) {
              <div style="text-align: center; padding: 32px; color: var(--muted);">No companies yet. Create one to provision its dedicated database.</div>
            } @else {
              @for (c of tenants.rows(); track c.id) {
                <div class="m-sa-company-card">
                  <div class="m-sa-card-header">
                    <div style="display: flex; align-items: center; gap: 10px;">
                      @if (c.logoUrl) {
                        <div style="width: 38px; height: 38px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); display: flex; align-items: center; justify-content: center; overflow: hidden; flex-shrink: 0;">
                          <img [src]="c.logoUrl" alt="Logo" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 2px;" />
                        </div>
                      } @else {
                        <div style="width: 38px; height: 38px; border-radius: 8px; border: 1px solid var(--border); background: var(--p-soft); color: var(--p); display: flex; align-items: center; justify-content: center; font-weight: 700; font-size: 13px; flex-shrink: 0;">
                          {{ (c.name || 'C').substring(0, 2).toUpperCase() }}
                        </div>
                      }
                      <div>
                        <button type="button" class="company-name-link" (click)="viewTenant(c)">{{ c.name }}</button>
                        <div style="display: flex; align-items: center; gap: 6px; margin-top: 3px;">
                          <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700; font-size: 11px;">{{ c.code }}</span>
                          @if (c.isDefault) {
                            <span class="badge badge-info" style="font-size: 11px;">Default</span>
                          }
                        </div>
                      </div>
                    </div>
                    <span class="badge" [ngClass]="inviteBadge(c.invitationStatus)">{{ c.invitationStatus }}</span>
                  </div>

                  <div class="m-sa-card-body">
                    <div class="m-sa-info-row">
                      <span class="m-sa-label">Database</span>
                      <app-tenant-database [name]="c.databaseName" />
                    </div>
                    <div class="m-sa-info-row">
                      <span class="m-sa-label">Status</span>
                      <app-tenant-status [status]="c.status" />
                    </div>
                    <div class="m-sa-info-row">
                      <span class="m-sa-label">Administrator</span>
                      <div class="m-sa-admin-text">
                        <div style="font-weight: 600; font-size: 12.5px;">{{ c.adminFullName }}</div>
                        <div style="font-size: 11px; color: var(--muted);">{{ c.adminEmail }}</div>
                      </div>
                    </div>
                    @if (canResendInvite(c)) {
                      <div class="m-sa-info-row">
                        <span class="m-sa-label">Invitation</span>
                        <div>
                          @if (c.invitationStatus === 'Failed' && c.invitationError) {
                            <div style="font-size: 11px; color: var(--danger); margin-top: 4px; max-width: 260px; white-space: normal; overflow-wrap: anywhere;">{{ emailErrorText(c.invitationError) }}</div>
                          }
                          @if (canResendInvite(c)) {
                            <button type="button" class="btn btn-outline btn-sm" style="margin-top: 6px;" (click)="resendTenant(c)" [disabled]="busyTenantId() === c.id">
                              {{ busyTenantId() === c.id ? 'Please wait…' : 'Resend email' }}
                            </button>
                          }
                        </div>
                      </div>
                    }
                  </div>

                  <div class="m-sa-card-actions">
                    <app-tenant-actions
                          [company]="c"
                          [busy]="busyTenantId() === c.id"
                          (toggleStatus)="toggleTenantStatus(c)"
                          (view)="viewTenant(c)"
                          (edit)="editTenant(c)"
                          (retry)="retryTenant(c)"
                          (remove)="confirmDeleteTenant(c)"
                        />
                  </div>
                </div>
              } @empty {
                <div style="text-align: center; padding: 32px; color: var(--muted);">No companies match your search.</div>
              }
            }
          </div>
          <app-table-pagination [total]="tenants.total()" [page]="tenantPage()" (pageChange)="tenantPage.set($event)" />
        }



        <!-- TAB 2: DEPARTMENTS -->
        @if (activeTab() === 'departments') {
          <div class="table-wrap" style="overflow-x: auto;">
            <table style="width: 100%; border-collapse: collapse;">
              <thead>
                <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                  <th style="width: 80px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">SR No</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Name</th>
                  <th style="width: 180px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Employee Count</th>
                  <th style="width: 100px; padding: 12px 16px; text-align: right; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Action</th>
                </tr>
                @if (showFilterRow()) {
                  <tr style="background: var(--surface-2); border-bottom: 1px solid var(--border);">
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px;">
                      <div style="position: relative; display: flex; align-items: center; width: 100%;">
                        <input 
                          #deptFilterInput
                          type="text" 
                          appNoAutofill
                          class="form-control" 
                          placeholder="Search Department Name..." 
                          [value]="deptFilterName()"
                          (input)="deptFilterName.set($any($event.target).value); currentPage.set(1)"
                          (change)="deptFilterName.set($any($event.target).value); currentPage.set(1)"
                          (keydown.escape)="closeAndClearFilter()"
                          style="width: 100%; font-size: 12px; padding: 6px 28px 6px 8px;"
                        />
                        @if (deptFilterName()) {
                          <button 
                            type="button" 
                            (click)="clearDeptFilter(deptFilterInput)" 
                            style="position: absolute; right: 6px; background: transparent; border: none; cursor: pointer; color: var(--muted); display: inline-flex; align-items: center; justify-content: center; padding: 2px;"
                            data-tooltip="Clear input"
                            title="Clear search text"
                          >
                            <span [appIcon]="'x'" style="font-size: 12px;"></span>
                          </button>
                        }
                      </div>
                    </th>
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px; text-align: right;">
                      <button type="button" class="btn btn-ghost btn-sm" (click)="closeAndClearFilter()" data-tooltip="Cancel / Close Filter" title="Cancel / Close Filter">
                        <span [appIcon]="'x'"></span>
                      </button>
                    </th>
                  </tr>
                }
              </thead>
              <tbody>
                @for (d of departmentPage.rows(); track d.id) {
                  <tr style="border-bottom: 1px solid var(--border);">
                    <td style="padding: 14px 16px; font-weight: 600; color: var(--muted);">{{ d.srNo }}</td>
                    <td style="padding: 14px 16px;">
                      <div style="font-weight: 700; font-size: 14px; color: var(--text);">{{ d.name }}</div>
                      @if (d.description) {
                        <div style="font-size: 12px; color: var(--muted);">{{ d.description }}</div>
                      }
                    </td>
                    <td style="padding: 14px 16px;">
                      <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700; padding: 4px 10px; border-radius: 6px;">
                        {{ d.employeeCount }}
                      </span>
                    </td>
                    <td style="padding: 14px 16px; text-align: right;">
                      <div style="display: inline-flex; gap: 8px;">
                        @if (perms.canEdit('Company')) {
                          <button class="icon-edit-btn" (click)="openEditDepartment(d)" data-tooltip="Edit">
                            <span [appIcon]="'edit'"></span>
                          </button>
                        }
                        @if (perms.canDelete('Company')) {
                          <button class="icon-delete-btn" (click)="deleteDepartment(d.id)" data-tooltip="Delete">
                            <span [appIcon]="'trash'"></span>
                          </button>
                        }
                      </div>
                    </td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="4" style="text-align: center; padding: 32px; color: var(--muted);">
                      @if (deptFilterName()) {
                        No departments match "{{ deptFilterName() }}".
                        <button type="button" class="btn btn-outline btn-sm" style="margin-left: 8px;" (click)="clearDeptFilter()">Clear Filter</button>
                      } @else {
                        No departments found.
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }

        <!-- TAB 3: DESIGNATIONS -->
        @if (activeTab() === 'designations') {
          <div class="table-wrap" style="overflow-x: auto;">
            <table style="width: 100%; border-collapse: collapse;">
              <thead>
                <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                  <th style="width: 80px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">SR No</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Name</th>
                  <th style="width: 180px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Employee Count</th>
                  <th style="width: 100px; padding: 12px 16px; text-align: right; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Action</th>
                </tr>
                @if (showFilterRow()) {
                  <tr style="background: var(--surface-2); border-bottom: 1px solid var(--border);">
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px;">
                      <div style="position: relative; display: flex; align-items: center; width: 100%;">
                        <input 
                          #desigFilterInput
                          type="text" 
                          appNoAutofill
                          class="form-control" 
                          placeholder="Search Designation Name..." 
                          [value]="desigFilterName()"
                          (input)="desigFilterName.set($any($event.target).value); currentPage.set(1)"
                          (change)="desigFilterName.set($any($event.target).value); currentPage.set(1)"
                          (keydown.escape)="closeAndClearFilter()"
                          style="width: 100%; font-size: 12px; padding: 6px 28px 6px 8px;"
                        />
                        @if (desigFilterName()) {
                          <button 
                            type="button" 
                            (click)="clearDesigFilter(desigFilterInput)" 
                            style="position: absolute; right: 6px; background: transparent; border: none; cursor: pointer; color: var(--muted); display: inline-flex; align-items: center; justify-content: center; padding: 2px;"
                            data-tooltip="Clear input"
                            title="Clear search text"
                          >
                            <span [appIcon]="'x'" style="font-size: 12px;"></span>
                          </button>
                        }
                      </div>
                    </th>
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px; text-align: right;">
                      <button type="button" class="btn btn-ghost btn-sm" (click)="closeAndClearFilter()" data-tooltip="Cancel / Close Filter" title="Cancel / Close Filter">
                        <span [appIcon]="'x'"></span>
                      </button>
                    </th>
                  </tr>
                }
              </thead>
              <tbody>
                @for (ds of designationPage.rows(); track ds.id) {
                  <tr style="border-bottom: 1px solid var(--border);">
                    <td style="padding: 14px 16px; font-weight: 600; color: var(--muted);">{{ ds.srNo }}</td>
                    <td style="padding: 14px 16px;">
                      <div style="font-weight: 700; font-size: 14px; color: var(--text);">{{ ds.name }}</div>
                      @if (ds.department) {
                        <div style="font-size: 12px; color: var(--muted);">Dept: {{ ds.department }}</div>
                      }
                    </td>
                    <td style="padding: 14px 16px;">
                      <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700; padding: 4px 10px; border-radius: 6px;">
                        {{ ds.employeeCount }}
                      </span>
                    </td>
                    <td style="padding: 14px 16px; text-align: right;">
                      <div style="display: inline-flex; gap: 8px;">
                        @if (perms.canEdit('Company')) {
                          <button class="icon-edit-btn" (click)="openEditDesignation(ds)" data-tooltip="Edit">
                            <span [appIcon]="'edit'"></span>
                          </button>
                        }
                        @if (perms.canDelete('Company')) {
                          <button class="icon-delete-btn" (click)="deleteDesignation(ds.id)" data-tooltip="Delete">
                            <span [appIcon]="'trash'"></span>
                          </button>
                        }
                      </div>
                    </td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="4" style="text-align: center; padding: 32px; color: var(--muted);">
                      @if (desigFilterName()) {
                        No designations match "{{ desigFilterName() }}".
                        <button type="button" class="btn btn-outline btn-sm" style="margin-left: 8px;" (click)="clearDesigFilter()">Clear Filter</button>
                      } @else {
                        No designations found.
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }

        @if (activeTab() === 'branches') {
          <div class="table-wrap" style="overflow-x: auto;">
            <table style="width: 100%; border-collapse: collapse;">
              <thead>
                <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                  <th style="width: 80px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">SR No</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Name</th>
                  <th style="width: 180px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Manager</th>
                  <th style="width: 100px; padding: 12px 16px; text-align: right; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Action</th>
                </tr>
                @if (showFilterRow()) {
                  <tr style="background: var(--surface-2); border-bottom: 1px solid var(--border);">
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px;">
                      <div style="position: relative; display: flex; align-items: center; width: 100%;">
                        <input 
                          #branchFilterInput
                          type="text" 
                          appNoAutofill
                          class="form-control" 
                          placeholder="Search branch, city or manager..." 
                          [value]="branchFilterName()"
                          (input)="branchFilterName.set($any($event.target).value); currentPage.set(1)"
                          (change)="branchFilterName.set($any($event.target).value); currentPage.set(1)"
                          (keydown.escape)="closeAndClearFilter()"
                          style="width: 100%; font-size: 12px; padding: 6px 28px 6px 8px;"
                        />
                        @if (branchFilterName()) {
                          <button 
                            type="button" 
                            (click)="clearBranchFilter(branchFilterInput)" 
                            style="position: absolute; right: 6px; background: transparent; border: none; cursor: pointer; color: var(--muted); display: inline-flex; align-items: center; justify-content: center; padding: 2px;"
                            data-tooltip="Clear input"
                            title="Clear search text"
                          >
                            <span [appIcon]="'x'" style="font-size: 12px;"></span>
                          </button>
                        }
                      </div>
                    </th>
                    <th style="padding: 6px 16px;"></th>
                    <th style="padding: 6px 16px; text-align: right;">
                      <button type="button" class="btn btn-ghost btn-sm" (click)="closeAndClearFilter()" data-tooltip="Cancel / Close Filter" title="Cancel / Close Filter">
                        <span [appIcon]="'x'"></span>
                      </button>
                    </th>
                  </tr>
                }
              </thead>
              <tbody>
                @for (b of branchPage.rows(); track b.id) {
                  <tr style="border-bottom: 1px solid var(--border);">
                    <td style="padding: 14px 16px; font-weight: 600; color: var(--muted);">{{ b.srNo }}</td>
                    <td style="padding: 14px 16px;">
                      <div style="font-weight: 700; font-size: 14px; color: var(--text);">{{ b.name }}</div>
                      <div style="font-size: 12px; color: var(--muted);">{{ b.address }}</div>
                    </td>
                    <td style="padding: 14px 16px;">
                      {{ b.managerName }}
                    </td>
                    <td style="padding: 14px 16px; text-align: right;">
                      <div style="display: inline-flex; gap: 8px;">
                        @if (canManageBranches()) {
                          <button class="icon-edit-btn" (click)="openEditBranch(b)" data-tooltip="Edit">
                            <span [appIcon]="'edit'"></span>
                          </button>
                        }
                      </div>
                    </td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="4" style="text-align: center; padding: 32px; color: var(--muted);">
                      @if (branchFilterName()) {
                        No branches match "{{ branchFilterName() }}".
                        <button type="button" class="btn btn-outline btn-sm" style="margin-left: 8px;" (click)="clearBranchFilter()">Clear Filter</button>
                      } @else {
                        No branches found.
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }

        <!-- TAB 4: HOLIDAY -->
        @if (false) {
          <!-- Month-Wise Carousel + Upcoming / Past Legend -->
          <div style="padding: 12px 16px; border-bottom: 1px solid var(--border); background: var(--surface-2); display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap;">
            <div style="display: flex; align-items: center; gap: 6px; flex: 1; min-width: 0; flex-wrap: wrap;">
              <button
                type="button"
                (click)="selectedHolidayMonth.set('all'); currentPage.set(1)"
                style="padding: 5px 12px; border-radius: 999px; font-size: 12px; font-weight: 700; white-space: nowrap; cursor: pointer; transition: all .15s; flex-shrink: 0;"
                [style.background]="selectedHolidayMonth() === 'all' ? 'var(--p, #2563eb)' : 'var(--surface, #fff)'"
                [style.color]="selectedHolidayMonth() === 'all' ? '#ffffff' : 'var(--text)'"
                [style.border]="selectedHolidayMonth() === 'all' ? '1px solid var(--p, #2563eb)' : '1px solid var(--border)'"
              >
                All ({{ holidays().length }})
              </button>
              @for (m of monthCarouselItems; track m.idx) {
                @let cnt = holidayMonthCount(m.idx);
                <button
                  type="button"
                  (click)="selectedHolidayMonth.set(m.idx); currentPage.set(1)"
                  style="padding: 5px 11px; border-radius: 999px; font-size: 12px; font-weight: 600; white-space: nowrap; cursor: pointer; display: inline-flex; align-items: center; gap: 5px; transition: all .15s; flex-shrink: 0;"
                  [style.background]="selectedHolidayMonth() === m.idx ? 'var(--p, #2563eb)' : 'var(--surface, #fff)'"
                  [style.color]="selectedHolidayMonth() === m.idx ? '#ffffff' : (cnt === 0 ? 'var(--muted)' : 'var(--text)')"
                  [style.border]="selectedHolidayMonth() === m.idx ? '1px solid var(--p, #2563eb)' : '1px solid var(--border)'"
                >
                  <span>{{ m.label }}</span>
                  @if (cnt > 0) {
                    <span
                      style="font-size: 10.5px; font-weight: 700; padding: 0 5px; border-radius: 999px;"
                      [style.background]="selectedHolidayMonth() === m.idx ? 'rgba(255,255,255,0.22)' : 'var(--p-soft, #eff6ff)'"
                      [style.color]="selectedHolidayMonth() === m.idx ? '#ffffff' : 'var(--p, #2563eb)'"
                    >{{ cnt }}</span>
                  }
                </button>
              }
            </div>

            <div style="display: inline-flex; align-items: center; gap: 10px; font-size: 11.5px; font-weight: 600; flex-shrink: 0;">
              <span style="display: inline-flex; align-items: center; gap: 5px; padding: 3px 9px; border-radius: 999px; background: var(--success-soft); color: var(--success-text); border: 1px solid rgba(16, 185, 129, 0.35);">
                <span style="width: 7px; height: 7px; border-radius: 50%; background: var(--success);"></span>
                Upcoming
              </span>
              <span style="display: inline-flex; align-items: center; gap: 5px; padding: 3px 9px; border-radius: 999px; background: var(--surface-3); color: var(--text-2); border: 1px solid var(--border-strong);">
                <span style="width: 7px; height: 7px; border-radius: 50%; background: var(--muted);"></span>
                Past / Gone
              </span>
            </div>
          </div>

          <div class="table-wrap" style="overflow-x: auto;">
            <table style="width: 100%; border-collapse: collapse;">
              <thead>
                <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                  <th style="width: 80px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">SR No</th>
                  <th style="padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Holiday Name</th>
                  <th style="width: 260px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Date</th>
                  <th style="width: 130px; padding: 12px 16px; text-align: left; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Status</th>
                  <th style="width: 100px; padding: 12px 16px; text-align: right; font-size: 12px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Action</th>
                </tr>
              </thead>
              <tbody>
                @for (h of paginatedHolidays(); track h.id) {
                  @let past = isHolidayPast(h);
                  <tr
                    style="border-bottom: 1px solid var(--border); transition: background .15s;"
                    [style.background]="past ? 'var(--surface-2)' : 'var(--success-soft)'"
                    [style.border-left]="past ? '3px solid var(--border-strong)' : '3px solid var(--success)'"
                    [style.opacity]="past ? '0.85' : '1'"
                  >
                    <td style="padding: 13px 16px; font-weight: 600; color: var(--muted);">{{ h.srNo }}</td>
                    <td style="padding: 13px 16px;">
                      <div style="font-weight: 700; font-size: 14px;" [style.color]="past ? 'var(--muted)' : 'var(--text)'">{{ h.name }}</div>
                      @if (h.description) {
                        <div style="font-size: 12px; color: var(--muted); margin-top: 2px;">{{ h.description }}</div>
                      }
                    </td>
                    <td style="padding: 13px 16px; font-weight: 600; font-size: 13px;" [style.color]="past ? 'var(--muted)' : 'var(--text)'">
                      {{ formatHolidayDisplayDate(h) }}
                    </td>
                    <td style="padding: 13px 16px;">
                      <span
                        class="badge"
                        [style.background]="past ? 'var(--surface-3)' : 'var(--success-soft)'"
                        [style.color]="past ? 'var(--muted)' : 'var(--success-text)'"
                        style="font-weight: 700; padding: 4px 10px; border-radius: 999px; font-size: 11.5px;"
                      >
                        {{ past ? 'Past' : 'Upcoming' }}
                      </span>
                    </td>
                    <td style="padding: 13px 16px; text-align: right;">
                      <div style="display: inline-flex; gap: 8px;">
                        @if (perms.canEdit('Company')) {
                          <button class="icon-edit-btn" (click)="openEditHoliday(h)" data-tooltip="Edit">
                            <span [appIcon]="'edit'"></span>
                          </button>
                        }
                        @if (perms.canDelete('Company')) {
                          <button class="icon-delete-btn" (click)="deleteHoliday(h.id)" data-tooltip="Delete">
                            <span [appIcon]="'trash'"></span>
                          </button>
                        }
                      </div>
                    </td>
                  </tr>
                } @empty {
                  <tr>
                    <td colspan="5" style="text-align: center; padding: 32px; color: var(--muted);">
                      @if (holidayFilterName() || selectedHolidayMonth() !== 'all') {
                        No holidays match your current filter.
                        <button type="button" class="btn btn-outline btn-sm" style="margin-left: 8px;" (click)="holidayFilterName.set(''); selectedHolidayMonth.set('all'); currentPage.set(1)">Reset Filters</button>
                      } @else {
                        No holidays found.
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }

        <!-- Table Footer / Pagination (Tabs 2, 3, 4 only) -->
        @if (activeTab() === 'departments' || activeTab() === 'designations' || activeTab() === 'branches') {
          <app-table-pagination [total]="currentTotalCount()" [page]="currentPage()" (pageChange)="currentPage.set($event)" />
        }
          </div>
        }
      </div>
    </div>

    <!-- MODAL: SUPER ADMIN NEW COMPANY (TENANT DATABASE PROVISIONING) -->
    @if (showCreateTenant()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'createTenant')">
        <div class="modal" style="max-width: 560px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">Create Company</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('createTenant')" [disabled]="savingTenant()"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Company Name <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="text" [(ngModel)]="tenantCreateForm.name" placeholder="e.g. Acme Widgets LLC" />
            </div>
            <!-- Company Logo Upload Section -->
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label" style="display: flex; align-items: center; justify-content: space-between;">
                <span>Company Logo</span>
                <span style="font-size: 11px; color: var(--muted); font-weight: normal;">Max 2MB (JPG, PNG)</span>
              </label>
              <div style="display: flex; align-items: center; gap: 14px; background: var(--bg); border: 1px solid var(--border); border-radius: 8px; padding: 10px 14px;">
                <div style="width: 56px; height: 56px; border-radius: 8px; background: var(--surface); border: 1.5px dashed var(--border); display: flex; align-items: center; justify-content: center; overflow: hidden; flex-shrink: 0; position: relative;">
                  @if (tenantCreateForm.logoUrl && !tenantLogoLoadFailed()) {
                    <img [src]="tenantCreateForm.logoUrl" alt="Company Logo" (error)="tenantLogoLoadFailed.set(true)" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 4px;" />
                  } @else {
                    <div style="text-align: center; color: var(--muted);">
                      <span [appIcon]="'building'" style="font-size: 20px; display: block; opacity: 0.6;"></span>
                      <span style="font-size: 9px; line-height: 1;">Logo</span>
                    </div>
                  }
                </div>
                <div style="flex: 1; display: flex; flex-direction: column; gap: 4px;">
                  <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
                    <label class="btn btn-outline btn-sm" style="cursor: pointer; margin: 0; display: inline-flex; align-items: center; gap: 6px; font-size: 12px; padding: 4px 10px;">
                      <span [appIcon]="'upload'"></span>
                      <span>{{ tenantCreateForm.logoUrl ? 'Change Logo' : 'Upload Logo' }}</span>
                      <input type="file" accept=".jpg,.jpeg,.png,image/jpeg,image/png" style="display: none;" (change)="onTenantLogoSelected($event, false)" />
                    </label>
                    @if (tenantCreateForm.logoUrl) {
                      <button type="button" class="btn btn-ghost btn-sm" style="color: var(--danger); font-size: 12px; padding: 4px 8px;" (click)="removeTenantLogo(false)">
                        <span [appIcon]="'trash'"></span> Remove
                      </button>
                    }
                    @if (uploadingTenantLogo()) {
                      <span style="font-size: 12px; color: var(--p); display: inline-flex; align-items: center; gap: 4px;">
                        Uploading logo...
                      </span>
                    }
                  </div>
                </div>
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Company Code</label>
                <input class="form-control" type="text" [(ngModel)]="tenantCreateForm.code" placeholder="Auto-generated" />
              </div>
              <div class="form-group">
                <label class="form-label">Time Zone</label>
                <app-select
                  width="100%"
                  [options]="standardTimezoneOptions"
                  [(ngModel)]="tenantCreateForm.timeZone"
                />
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Administrator Full Name <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="text" [(ngModel)]="tenantCreateForm.adminFullName" placeholder="e.g. Jane Doe" />
              </div>
              <div class="form-group">
                <label class="form-label">Administrator Email <span style="color: var(--danger)">*</span></label>
                <input class="form-control" type="email" [(ngModel)]="tenantCreateForm.adminEmail" placeholder="admin@example.com" />
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px;">
              <div class="form-group">
                <label class="form-label">Contact Name</label>
                <input class="form-control" type="text" [(ngModel)]="tenantCreateForm.contactName" placeholder="Optional" />
              </div>
              <div class="form-group">
                <label class="form-label">Contact Email</label>
                <input class="form-control" type="email" [(ngModel)]="tenantCreateForm.contactEmail" placeholder="Optional" />
              </div>
            </div>
            @if (savingTenant()) {
              <div class="provisioning-progress-card" style="margin-top: 14px; padding: 14px 16px; background: linear-gradient(135deg, rgba(37,99,235,0.06), rgba(99,102,241,0.08)); border: 1px solid rgba(37,99,235,0.25); border-radius: 10px;">
                <div style="display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px;">
                  <span style="font-size: 13px; font-weight: 600; color: var(--info-text); display: flex; align-items: center; gap: 8px;">
                    <span class="spinner-border" style="width: 14px; height: 14px; border: 2px solid var(--p); border-top-color: transparent; border-radius: 50%; display: inline-block; animation: spin-progress 0.8s linear infinite;"></span>
                    {{ tenantCreationStage() }}
                  </span>
                  <span style="font-size: 13px; font-weight: 700; color: var(--p);">{{ tenantCreationProgress() }}%</span>
                </div>
                <div style="width: 100%; height: 9px; background: var(--surface-3); border-radius: 6px; overflow: hidden; position: relative;">
                  <div style="height: 100%; background: linear-gradient(90deg, #2563eb, #3b82f6, #6366f1); border-radius: 6px; transition: width 0.35s ease-in-out; position: relative; overflow: hidden;"
                       [style.width.%]="tenantCreationProgress()">
                    <div style="position: absolute; top: 0; left: 0; right: 0; bottom: 0; background-image: linear-gradient(45deg, rgba(255, 255, 255, 0.3) 25%, transparent 25%, transparent 50%, rgba(255, 255, 255, 0.3) 50%, rgba(255, 255, 255, 0.3) 75%, transparent 75%, transparent); background-size: 18px 18px; animation: progress-stripes 1s linear infinite;"></div>
                  </div>
                </div>
                <div style="font-size: 11.5px; color: var(--muted); margin-top: 6px; display: flex; justify-content: space-between;">
                  <span>Creating isolated tenant database</span>
                  <span>~3–4 seconds</span>
                </div>
              </div>
            }
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('createTenant')" [disabled]="savingTenant()">Cancel</button>
            <button class="btn btn-primary" (click)="saveTenant()" [disabled]="savingTenant()">
              {{ savingTenant() ? 'Creating Company (' + tenantCreationProgress() + '%)...' : 'Create Company' }}
            </button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: SUPER ADMIN EDIT TENANT COMPANY -->
    @if (showEditTenant()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'editTenant')">
        <div class="modal" style="max-width: 560px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-size: 1.1rem; font-weight: 700;">Edit Company Details</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('editTenant')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Company Name <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="text" [(ngModel)]="tenantEditForm.name" placeholder="e.g. Acme Widgets LLC" />
            </div>
            <!-- Company Logo Upload Section -->
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label" style="display: flex; align-items: center; justify-content: space-between;">
                <span>Company Logo</span>
                <span style="font-size: 11px; color: var(--muted); font-weight: normal;">Max 2MB (JPG, PNG)</span>
              </label>
              <div style="display: flex; align-items: center; gap: 14px; background: var(--bg); border: 1px solid var(--border); border-radius: 8px; padding: 10px 14px;">
                <div style="width: 56px; height: 56px; border-radius: 8px; background: var(--surface); border: 1.5px dashed var(--border); display: flex; align-items: center; justify-content: center; overflow: hidden; flex-shrink: 0; position: relative;">
                  @if (tenantEditForm.logoUrl && !editTenantLogoLoadFailed()) {
                    <img [src]="tenantEditForm.logoUrl" alt="Company Logo" (error)="editTenantLogoLoadFailed.set(true)" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 4px;" />
                  } @else {
                    <div style="text-align: center; color: var(--muted);">
                      <span [appIcon]="'building'" style="font-size: 20px; display: block; opacity: 0.6;"></span>
                      <span style="font-size: 9px; line-height: 1;">Logo</span>
                    </div>
                  }
                </div>
                <div style="flex: 1; display: flex; flex-direction: column; gap: 4px;">
                  <div style="display: flex; gap: 8px; align-items: center; flex-wrap: wrap;">
                    <label class="btn btn-outline btn-sm" style="cursor: pointer; margin: 0; display: inline-flex; align-items: center; gap: 6px; font-size: 12px; padding: 4px 10px;">
                      <span [appIcon]="'upload'"></span>
                      <span>{{ tenantEditForm.logoUrl ? 'Change Logo' : 'Upload Logo' }}</span>
                      <input type="file" accept=".jpg,.jpeg,.png,image/jpeg,image/png" style="display: none;" (change)="onTenantLogoSelected($event, true)" />
                    </label>
                    @if (tenantEditForm.logoUrl) {
                      <button type="button" class="btn btn-ghost btn-sm" style="color: var(--danger); font-size: 12px; padding: 4px 8px;" (click)="removeTenantLogo(true)">
                        <span [appIcon]="'trash'"></span> Remove
                      </button>
                    }
                    @if (uploadingTenantLogo()) {
                      <span style="font-size: 12px; color: var(--p); display: inline-flex; align-items: center; gap: 4px;">
                        Uploading logo...
                      </span>
                    }
                  </div>
                </div>
              </div>
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Administrator Full Name <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="text" [(ngModel)]="tenantEditForm.adminFullName" placeholder="Full name" />
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Administrator Login Email <span style="color: var(--danger)">*</span></label>
              <input class="form-control" type="email" [(ngModel)]="tenantEditForm.adminEmail" placeholder="admin@company.com" />
              <div style="font-size: 11px; color: var(--muted); margin-top: 4px;">
                Used to sign in as company admin. Changing this email sends a password reset link to the new address.
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Contact Name</label>
                <input class="form-control" type="text" [(ngModel)]="tenantEditForm.contactName" />
              </div>
              <div class="form-group">
                <label class="form-label">Contact Email (Correspondence)</label>
                <input class="form-control" type="email" [(ngModel)]="tenantEditForm.contactEmail" />
              </div>
            </div>
            <div class="form-group">
              <label class="form-label">Time Zone</label>
              <app-select
                width="100%"
                [options]="standardTimezoneOptions"
                [(ngModel)]="tenantEditForm.timeZone"
              />
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('editTenant')">Cancel</button>
            <button class="btn btn-primary" (click)="saveEditTenant()" [disabled]="savingTenant()" [unchanged]="!modalChanged('editTenant', tenantEditForm)">
              {{ savingTenant() ? 'Saving…' : 'Save Changes' }}
            </button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: SUPER ADMIN TENANT DETAILS & EMPLOYEES -->
    @if (showTenantDetail()) {
      @if (tenantDetail(); as d) {
        <div class="modal-overlay open" (click)="closeTenantDetail()">
          <div class="modal" style="max-width: 860px;" (click)="$event.stopPropagation()">
            <div class="modal-header">
              <div style="display: flex; align-items: center; gap: 10px;">
                @if (d.logoUrl) {
                  <div style="width: 36px; height: 36px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); display: flex; align-items: center; justify-content: center; overflow: hidden; flex-shrink: 0;">
                    <img [src]="d.logoUrl" alt="Logo" style="max-width: 100%; max-height: 100%; object-fit: contain; padding: 2px;" />
                  </div>
                }
                <div style="font-size: 1.15rem; font-weight: 700; color: var(--text);">{{ d.name }}</div>
                <span class="badge" style="background: var(--p-soft); color: var(--p); font-weight: 700;">{{ d.code }}</span>
                <span class="badge" [ngClass]="statusBadge(d.status)">{{ d.status }}</span>
                @if (d.isDefault) {
                  <span class="badge badge-info">Default</span>
                }
              </div>
              <button class="btn btn-ghost btn-sm" (click)="closeTenantDetail()"><span [appIcon]="'x'"></span></button>
            </div>
            <div class="modal-body" style="max-height: 75vh; overflow-y: auto;">
              <!-- Company Details Grid -->
              <div class="grid grid-2" style="gap: 12px; margin-bottom: 20px; background: var(--bg); padding: 16px; border-radius: 8px; border: 1px solid var(--border);">
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Company Code</div>
                  <div style="font-weight: 700; font-size: 13.5px; color: var(--text);">{{ d.code }}</div>
                </div>
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Status</div>
                  <div><span class="badge" [ngClass]="statusBadge(d.status)">{{ d.status }}</span></div>
                </div>
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Dedicated Database</div>
                  <div style="font-family: monospace; font-size: 12.5px; font-weight: 600; color: var(--p);">{{ d.databaseName || '—' }}</div>
                </div>
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Time Zone</div>
                  <div style="font-size: 13px; font-weight: 600; color: var(--text);">{{ d.timeZone || 'UTC' }}</div>
                </div>
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Administrator</div>
                  <div style="font-size: 13px; font-weight: 600; color: var(--text);">{{ d.adminFullName }}</div>
                  <div style="font-size: 11.5px; color: var(--muted);">{{ d.adminEmail }}</div>
                </div>
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Total Staff</div>
                  <div style="font-size: 13px; font-weight: 700; color: #10b981;">{{ d.employees?.length || d.employeeCount || 0 }} Employees</div>
                  <div style="font-size: 11.5px; color: var(--muted);">Live from tenant schema</div>
                </div>
                @if (d.contactName || d.contactEmail) {
                  <div>
                    <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Contact Person</div>
                    <div style="font-size: 13px; color: var(--text);">{{ d.contactName || '—' }} ({{ d.contactEmail || '—' }})</div>
                  </div>
                }
                <div>
                  <div style="font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Provisioned At</div>
                  <div style="font-size: 12.5px; color: var(--text);">{{ d.provisionedAtUtc ? (d.provisionedAtUtc | date: 'medium') : '—' }}</div>
                </div>
              </div>

              @if (d.provisioningError) {
                <div class="alert alert-danger" style="font-size: 12px; margin-bottom: 16px;">
                  {{ d.provisioningError }}
                </div>
              }

              <!-- Paginated Company Employees Directory -->
              <div style="margin-top: 8px;">
                <div style="display: flex; justify-content: space-between; align-items: center; margin-bottom: 12px; flex-wrap: wrap; gap: 8px;">
                  <div style="font-weight: 700; font-size: 14px; color: var(--text); display: flex; align-items: center; gap: 8px;">
                    <span [appIcon]="'user'"></span>
                    <span>Company Employees</span>
                    <span class="badge" style="background: var(--p-soft); color: var(--p); font-size: 11px; font-weight: 700;">
                      {{ d.employees?.length || 0 }} Total
                    </span>
                  </div>
                  @if (d.employees && d.employees.length > 5) {
                    <div style="max-width: 220px;">
                      <input
                        class="form-control"
                        type="text"
                        appNoAutofill
                        placeholder="Search employees..."
                        style="padding: 4px 10px; font-size: 12px; height: 32px;"
                        [ngModel]="tenantEmpSearch()"
                        (ngModelChange)="onTenantEmpSearchChange($event)"
                      />
                    </div>
                  }
                </div>

                @if (d.employees && d.employees.length > 0) {
                  @if (tenantPagedEmployees().length > 0) {
                    <div class="table-wrap" style="border: 1px solid var(--border); border-radius: 8px; overflow: hidden;">
                      <table style="width: 100%; border-collapse: collapse; font-size: 13px;">
                        <thead>
                          <tr style="background: var(--bg); border-bottom: 1px solid var(--border);">
                            <th style="padding: 10px 12px; text-align: left; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Code</th>
                            <th style="padding: 10px 12px; text-align: left; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Name</th>
                            <th style="padding: 10px 12px; text-align: left; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Email</th>
                            <th style="padding: 10px 12px; text-align: left; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Department</th>
                            <th style="padding: 10px 12px; text-align: left; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Role</th>
                            <th style="padding: 10px 12px; text-align: center; font-size: 11px; font-weight: 700; color: var(--muted); text-transform: uppercase;">Status</th>
                          </tr>
                        </thead>
                        <tbody>
                          @for (emp of tenantPagedEmployees(); track emp.id) {
                            <tr style="border-bottom: 1px solid var(--border);">
                              <td style="padding: 10px 12px; font-family: monospace; font-size: 12px; font-weight: 600;">
                                {{ emp.employeeCode }}
                              </td>
                              <td style="padding: 10px 12px; font-weight: 600; color: var(--text);">
                                {{ emp.fullName }}
                              </td>
                              <td style="padding: 10px 12px; color: var(--muted); font-size: 12px;">
                                {{ emp.email }}
                              </td>
                              <td style="padding: 10px 12px;">
                                @if (emp.department) {
                                  <span class="badge" style="background: rgba(100, 116, 139, 0.1); color: var(--text); font-size: 11px;">{{ emp.department }}</span>
                                } @else {
                                  <span style="color: var(--muted);">—</span>
                                }
                              </td>
                              <td style="padding: 10px 12px; color: var(--muted); font-size: 12px;">
                                {{ emp.designation || 'Staff' }}
                              </td>
                              <td style="padding: 10px 12px; text-align: center;">
                                <span class="badge" [class.badge-success]="emp.status.toLowerCase() === 'active'" [class.badge-warning]="emp.status.toLowerCase() !== 'active'" style="font-size: 11px;">
                                  {{ emp.status }}
                                </span>
                              </td>
                            </tr>
                          }
                        </tbody>
                      </table>
                    </div>

                    <!-- Pagination Controls -->
                    <div style="display: flex; justify-content: space-between; align-items: center; margin-top: 12px; font-size: 12.5px; color: var(--muted); flex-wrap: wrap; gap: 8px;">
                      <div>
                        Showing {{ tenantEmpStartIndex() }} to {{ tenantEmpEndIndex() }} of {{ tenantFilteredEmployees().length }} employees
                      </div>
                      <div style="display: flex; align-items: center; gap: 8px;">
                        <button
                          type="button"
                          class="btn btn-outline btn-sm"
                          style="padding: 4px 8px; font-size: 12px; display: inline-flex; align-items: center; justify-content: center; min-width: 32px;"
                          [disabled]="tenantEmpPage() <= 1"
                          (click)="changeTenantEmpPage(tenantEmpPage() - 1)"
                          title="Previous Page"
                          aria-label="Previous Page"
                        >
                          <span [appIcon]="'chevron_left'"></span>
                        </button>
                        <span style="font-weight: 600; color: var(--text); padding: 0 4px;">
                          Page {{ tenantEmpPage() }} of {{ tenantEmpTotalPages() }}
                        </span>
                        <button
                          type="button"
                          class="btn btn-outline btn-sm"
                          style="padding: 4px 8px; font-size: 12px; display: inline-flex; align-items: center; justify-content: center; min-width: 32px;"
                          [disabled]="tenantEmpPage() >= tenantEmpTotalPages()"
                          (click)="changeTenantEmpPage(tenantEmpPage() + 1)"
                          title="Next Page"
                          aria-label="Next Page"
                        >
                          <span [appIcon]="'chevron_right'"></span>
                        </button>
                      </div>
                    </div>
                  } @else {
                    <div style="text-align: center; padding: 24px; color: var(--muted); background: var(--bg); border-radius: 8px; border: 1px solid var(--border);">
                      No employees match "{{ tenantEmpSearch() }}"
                    </div>
                  }
                } @else {
                  <div style="text-align: center; padding: 32px; background: var(--bg); border-radius: 8px; border: 1px solid var(--border); color: var(--muted);">
                    <div style="font-size: 26px; margin-bottom: 6px;">👥</div>
                    <div style="font-weight: 600; color: var(--text); font-size: 13.5px;">No employees in this company yet</div>
                    <div style="font-size: 12px; margin-top: 4px;">Employees created by the company admin will appear here with live data from the tenant database.</div>
                  </div>
                }
              </div>
            </div>
            <div class="modal-footer">
              <button class="btn btn-outline" (click)="closeTenantDetail()">Close</button>
            </div>
          </div>
        </div>
      }
    }

    <!-- MODAL: SUPER ADMIN DELETE TENANT CONFIRM -->
    @if (showDeleteTenantConfirm()) {
      @if (tenantToDelete(); as c) {
        <div class="modal-overlay open" (click)="cancelDeleteTenant()">
          <div class="modal" style="max-width: 480px;" (click)="$event.stopPropagation()">
            <div class="modal-header">
              <div style="font-size: 1.1rem; font-weight: 700; color: var(--danger);">Delete Company</div>
              <button class="btn btn-ghost btn-sm" (click)="cancelDeleteTenant()"><span [appIcon]="'x'"></span></button>
            </div>
            <div class="modal-body">
              <p style="margin-bottom: 12px; font-size: 14px;">
                Are you sure you want to delete <strong>{{ c.name }}</strong> (<code>{{ c.code }}</code>)?
              </p>
              <div class="alert alert-danger" style="font-size: 12.5px; line-height: 1.4;">
                <strong>Warning:</strong> This will permanently delete the dedicated database
                <strong>{{ c.databaseName || 'associated' }}</strong> and all data inside it. This action cannot be undone.
              </div>
            </div>
            <div class="modal-footer">
              <button class="btn btn-outline" (click)="cancelDeleteTenant()">Cancel</button>
              <button class="btn btn-primary" style="background: var(--danger); border-color: var(--danger);" (click)="deleteTenantCompanyConfirmed()" [disabled]="savingTenant()">
                {{ savingTenant() ? 'Deleting…' : 'Delete Company & Database' }}
              </button>
            </div>
          </div>
        </div>
      }
    }

    <!-- MODAL: ADD / EDIT COMPANY (NON-SUPERADMIN DIRECTORY) -->
    @if (showCompanyModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'company')">
        <div class="modal" style="max-width: 600px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-weight: 700; font-size: 1.1rem;">{{ editingCompanyId() ? 'Edit Company' : 'Add Company' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('company')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="max-height: 70vh; overflow-y: auto;">
            <div style="font-weight: 700; font-size: 12px; color: var(--muted); text-transform: uppercase; margin-bottom: 12px; border-bottom: 1px solid var(--border); padding-bottom: 4px;">
              General Information
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Company Name *</label>
                <input class="form-control" [(ngModel)]="companyForm.name" placeholder="e.g. Firebird Technologies" />
              </div>
              <div class="form-group">
                <label class="form-label">Code *</label>
                <input class="form-control" [(ngModel)]="companyForm.code" placeholder="e.g. FIRD" />
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Proprietor / Director</label>
                <input class="form-control" [(ngModel)]="companyForm.proprietor" placeholder="e.g. John Doe" />
              </div>
              <div class="form-group">
                <label class="form-label">Brand Name</label>
                <input class="form-control" [(ngModel)]="companyForm.brandName" placeholder="e.g. Firebird" />
              </div>
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 12px;">
              <div class="form-group">
                <label class="form-label">Contact Email</label>
                <input class="form-control" type="email" [(ngModel)]="companyForm.contactEmail" placeholder="info@company.com" />
              </div>
              <div class="form-group">
                <label class="form-label">Contact Number</label>
                <input class="form-control" [(ngModel)]="companyForm.contactNumber" placeholder="+44 7700 900123" />
              </div>
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Address Line 1</label>
              <input class="form-control" [(ngModel)]="companyForm.addressLine1" placeholder="Building, Street name" />
            </div>
            <div class="grid grid-2" style="gap: 12px; margin-bottom: 16px;">
              <div class="form-group">
                <label class="form-label">Time Zone</label>
                <app-select
                  width="100%"
                  [options]="companyTimeZoneOptions"
                  [(ngModel)]="companyForm.timeZone"
                />
              </div>
              <div class="form-group">
                <label class="form-label">Registration Number</label>
                <input class="form-control" [(ngModel)]="companyForm.registrationNumber" placeholder="e.g. CR-9812450" />
              </div>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('company')">Cancel</button>
            <button class="btn btn-primary" [unchanged]="!!editingCompanyId() && !modalChanged('company', companyForm)" (click)="saveCompany()">Save</button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: ADD / EDIT DEPARTMENT -->
    @if (showDeptModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'dept')">
        <div class="modal" style="max-width: 440px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-weight: 700; font-size: 1.1rem;">{{ editingDeptId() ? 'Edit Department' : 'Add Department' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('dept')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Department Name *</label>
              <input class="form-control" maxlength="80" [(ngModel)]="deptForm.name" placeholder="e.g. Engineering, Sales, HR" />
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Code</label>
              <input class="form-control" maxlength="20" [(ngModel)]="deptForm.code" placeholder="e.g. ENG, SLS, HR" />
            </div>
            <div class="form-group">
              <label class="form-label">Description</label>
              <textarea class="form-control" maxlength="250" [(ngModel)]="deptForm.description" rows="3" placeholder="Department description..."></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('dept')">Cancel</button>
            <button class="btn btn-primary" [unchanged]="!!editingDeptId() && !modalChanged('dept', deptForm)" (click)="saveDepartment()">Save</button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: ADD / EDIT DESIGNATION -->
    @if (showDesigModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'desig')">
        <div class="modal" style="max-width: 440px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-weight: 700; font-size: 1.1rem;">{{ editingDesigId() ? 'Edit Designation' : 'Add Designation' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('desig')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Designation Name *</label>
              <input class="form-control" maxlength="80" [(ngModel)]="desigForm.name" placeholder="e.g. Senior Software Engineer" />
            </div>
            <div class="form-group" style="margin-bottom: 12px;">
              <label class="form-label">Department</label>
              <app-select
                width="100%"
                [options]="desigDeptOptions()"
                [(ngModel)]="desigForm.department"
              />
            </div>
            <div class="form-group">
              <label class="form-label">Description</label>
              <textarea class="form-control" maxlength="250" [(ngModel)]="desigForm.description" rows="2" placeholder="Responsibilities..."></textarea>
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('desig')">Cancel</button>
            <button class="btn btn-primary" [unchanged]="!!editingDesigId() && !modalChanged('desig', desigForm)" (click)="saveDesignation()">Save</button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: ADD / EDIT BRANCH -->
    @if (showBranchModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'branch')">
        <div class="modal" style="max-width: 560px;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-weight: 700; font-size: 1.1rem;">{{ editingBranch() ? 'Edit Branch' : 'Add Branch' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('branch')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body">
            <div class="form-group">
              <label class="form-label">Branch Name *</label>
              <input class="form-control" maxlength="80" [(ngModel)]="branchForm.name" placeholder="e.g. Surat Office" />
            </div>
            <div class="form-group">
              <label class="form-label">Branch Manager *</label>
              <input class="form-control" maxlength="120" [(ngModel)]="branchForm.managerName" placeholder="Full name" />
            </div>
            <div class="form-group">
              <label class="form-label">Address *</label>
              <input class="form-control" maxlength="120" [(ngModel)]="branchForm.location" placeholder="Building, street, area" />
            </div>
            <div style="display: flex; flex-wrap: wrap; gap: 0 16px;">
              <app-location-fields [value]="branchForm" (valueChange)="patchBranchLocation($event)" />
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('branch')">Cancel</button>
            <button class="btn btn-primary" [disabled]="savingBranch()" [unchanged]="!!editingBranch() && !modalChanged('branch', branchForm)" (click)="saveBranch()">Save</button>
          </div>
        </div>
      </div>
    }

    <!-- MODAL: ADD / EDIT HOLIDAY -->
    @if (showHolidayModal()) {
      <div class="modal-overlay open" (mousedown)="backdrop.onPointerDown($event)" (click)="onModalOverlayClick($event, 'holiday')">
        <div class="modal" style="max-width: 580px; overflow: visible;" (click)="$event.stopPropagation()">
          <div class="modal-header">
            <div style="font-weight: 700; font-size: 1.1rem;">{{ editingHolidayId() ? 'Edit Holiday' : 'Add Holiday' }}</div>
            <button type="button" class="btn btn-ghost btn-sm" (click)="requestCloseModal('holiday')"><span [appIcon]="'x'"></span></button>
          </div>
          <div class="modal-body" style="overflow: visible;">
            <div class="form-group" style="margin-bottom: 14px;">
              <label class="form-label">Name <span style="color: var(--danger);">*</span></label>
              <input class="form-control" maxlength="120" [(ngModel)]="holidayForm.name" placeholder="e.g. Diwali Vacation, Republic Day" />
            </div>
            <div class="form-group" style="margin-bottom: 14px; overflow: visible;">
              <label class="form-label">Date <span style="color: var(--danger);">*</span></label>
              <app-date-range-picker
                [fromDate]="holidayForm.date"
                [toDate]="holidayForm.endDate || holidayForm.date"
                (rangeChange)="onHolidayRangeChange($event)"
              />
            </div>
            <div class="form-group">
              <label class="form-label">Description (Optional)</label>
              <input class="form-control" maxlength="250" [(ngModel)]="holidayForm.description" placeholder="e.g. Celebrated across all offices" />
            </div>
          </div>
          <div class="modal-footer">
            <button type="button" class="btn btn-outline" (click)="requestCloseModal('holiday')">Cancel</button>
            <button class="btn btn-primary" [unchanged]="!!editingHolidayId() && !modalChanged('holiday', holidayForm)" (click)="saveHoliday()">Save</button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [`
    :host {
      display: flex;
      flex-direction: column;
      height: calc(100vh - var(--header-h) - 32px);
      overflow: hidden;
      box-sizing: border-box;
    }
    .company-page {
      display: flex;
      flex-direction: column;
      height: 100%;
      min-height: 0;
      overflow: hidden;
    }
    .company-tabs-bar {
      flex-shrink: 0;
      margin-bottom: 14px;
    }
    .company-content-scroll {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overflow-x: hidden;
      padding-right: 4px;
      padding-bottom: 14px;
    }
    .company-content-scroll::-webkit-scrollbar {
      width: 6px;
    }
    .company-content-scroll::-webkit-scrollbar-track {
      background: transparent;
    }
    .company-content-scroll::-webkit-scrollbar-thumb {
      background: var(--border);
      border-radius: 4px;
    }
    .company-content-scroll::-webkit-scrollbar-thumb:hover {
      background: var(--muted);
    }
    .icon-edit-btn {
      width: 28px;
      height: 28px;
      border: 1px solid rgba(16, 185, 129, 0.45);
      border-radius: 4px;
      background: var(--success-soft);
      color: var(--success-text);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      transition: all .15s;
    }
    .icon-edit-btn:hover {
      background: var(--success);
      color: white;
    }
    .icon-delete-btn {
      width: 28px;
      height: 28px;
      border: 1px solid rgba(239, 68, 68, 0.45);
      border-radius: 4px;
      background: var(--danger-soft);
      color: var(--danger-text);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      transition: all .15s;
    }
    .icon-delete-btn:hover {
      background: var(--danger);
      color: white;
    }
    .tab-btn:hover {
      color: var(--p) !important;
    }
    .tbl-btn {
      width: 28px;
      height: 28px;
      border-radius: 6px;
      border: 1px solid var(--border);
      background: var(--surface);
      color: var(--text);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      transition: all .15s;
      position: relative;
    }
    .tbl-btn:hover {
      border-color: var(--p);
      color: var(--p);
    }
    .tbl-btn.danger:hover {
      border-color: var(--danger);
      color: var(--danger);
      background: var(--danger-soft);
    }
    .tbl-btn.success {
      border-color: rgba(16, 185, 129, 0.4);
      color: var(--success-text);
      background: var(--success-soft);
    }
    .tbl-btn.success:hover {
      border-color: var(--success);
      color: var(--success-text);
      background: rgba(16, 185, 129, 0.22);
    }
    .action-icon-btn,
    .tbl-btn {
      position: relative;
    }
    .tbl-btn[data-tooltip]::after,
    .action-icon-btn[data-tooltip]::after {
      bottom: auto !important;
      top: calc(100% + 8px) !important;
      right: 0 !important;
      z-index: 1050 !important;
      white-space: nowrap !important;
      pointer-events: none !important;
      box-shadow: 0 4px 12px rgba(0, 0, 0, 0.18) !important;
      font-size: 11px !important;
      font-weight: 600 !important;
      padding: 5px 9px !important;
      border-radius: 5px !important;
    }
    .company-name-link {
      background: none;
      border: none;
      padding: 0;
      color: var(--p);
      font-weight: 700;
      font-size: 14px;
      cursor: pointer;
      text-align: left;
      transition: color .15s;
    }
    .company-name-link:hover {
      text-decoration: underline;
      color: var(--p-hover, #1d4ed8);
    }
    .company-save-bar {
      display: flex;
      justify-content: flex-end;
      gap: 12px;
      margin-top: 14px;
      position: sticky;
      bottom: 0;
      background: var(--surface);
      padding: 12px 16px;
      border: 1px solid var(--border);
      border-radius: var(--r);
      box-shadow: 0 1px 3px rgba(0,0,0,0.04);
      z-index: 10;
    }
    @media (max-width: 1024px) {
      :host {
        height: auto !important;
        max-height: none !important;
        overflow: visible !important;
      }
      .company-page {
        height: auto !important;
        overflow: visible !important;
      }
      .company-content-scroll {
        overflow: visible !important;
        height: auto !important;
      }
      .company-save-bar {
        position: static !important;
        margin-top: 16px !important;
        margin-bottom: 24px !important;
        width: 100% !important;
        box-sizing: border-box !important;
      }
      .company-save-bar button {
        width: 100% !important;
        justify-content: center !important;
      }
    }
    .desktop-tenant-table {
      display: block;
    }
    .mobile-sa-company-list {
      display: none;
    }
    @media (max-width: 768px) {
      .desktop-tenant-table {
        display: none !important;
      }
      .mobile-sa-company-list {
        display: flex !important;
        flex-direction: column;
        gap: 12px;
        padding: 12px;
      }
      .m-sa-company-card {
        background: var(--surface, #ffffff);
        border: 1px solid var(--border, #e2e8f0);
        border-radius: 12px;
        padding: 14px;
        box-shadow: 0 1px 3px rgba(0,0,0,0.03);
      }
      .m-sa-card-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 8px;
        margin-bottom: 12px;
      }
      .m-sa-card-body {
        display: flex;
        flex-direction: column;
        gap: 8px;
        padding: 10px 0;
        border-top: 1px solid var(--border, #f1f5f9);
        border-bottom: 1px solid var(--border, #f1f5f9);
      }
      .m-sa-info-row {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        font-size: 12px;
      }
      .m-sa-label {
        color: var(--muted, #64748b);
        font-weight: 600;
      }
      .m-sa-card-actions {
        display: flex;
        align-items: center;
        gap: 6px;
        margin-top: 12px;
        flex-wrap: wrap;
      }
      .sa-company-controls {
        width: 100% !important;
        flex-direction: column !important;
        align-items: stretch !important;
        gap: 8px !important;
      }
      .sa-search-box {
        max-width: 100% !important;
        width: 100% !important;
      }
      .sa-new-btn {
        width: 100% !important;
        justify-content: center !important;
      }
    }

    @keyframes progress-stripes {
      0% {
        background-position: 0 0;
      }
      100% {
        background-position: 18px 0;
      }
    }

    @keyframes spin-progress {
      0% {
        transform: rotate(0deg);
      }
      100% {
        transform: rotate(360deg);
      }
    }
  `],
})
export class CompanyComponent implements OnInit, OnDestroy, CanComponentDeactivate {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);
  private readonly session = inject(SessionService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly confirmDialog = inject(ConfirmDialogService);
  protected readonly perms = inject(PermissionService);
  protected readonly currencyService = inject(CurrencyService);
  protected readonly backdrop = new ModalBackdropTracker();

  protected readonly standardTimezones = STANDARD_TIMEZONES;
  private pollTimer: ReturnType<typeof setInterval> | null = null;

  protected readonly isSuperAdmin = computed(() => this.session.role() === 'Super Admin');

  protected readonly displayTabs = computed(() => {
    if (this.isSuperAdmin()) {
      return [
        { id: 'directory' as CompanyTab, label: 'Companies' },
      ];
    }
    return [
      { id: 'profile' as CompanyTab, label: 'Company Profile' },
      { id: 'departments' as CompanyTab, label: 'Departments' },
      { id: 'designations' as CompanyTab, label: 'Designations' },
      { id: 'branches' as CompanyTab, label: 'Branches' },
    ];
  });

  protected readonly activeTab = signal<CompanyTab>('directory');
  protected readonly showFilterRow = signal(false);

  // Company Profile State (for tenant Admin & HR)
  protected readonly loadingProfile = signal(false);
  protected readonly savingProfile = signal(false);
  protected readonly uploadingLogo = signal(false);
  protected readonly logoLoadFailed = signal(false);
  protected readonly canEditCompany = computed(() => {
    const role = this.session.activeRole();
    return ['Super Admin', 'Company Admin', 'HR Manager', 'HR'].includes(role) || this.perms.canEdit('Company');
  });

  protected profileForm: SaveCompanySettingsRequest = {
    companyName: '',
    hrEmail: '',
    timeZone: defaultTimeZone(),
    tradeLicense: '',
    trn: '',
    industry: '',
    foundedYear: null,
    website: '',
    address: '',
    city: '',
    state: '',
    stateCode: '',
    country: '',
    countryCode: '',
    phone: '',
    payrollCurrency: 'INR',
    logoUrl: null,
    taxNumberLabel: 'Tax Number',
    registrationNumberLabel: 'Registration Number',
    workingDaysPerWeek: 5.0,
    officeLatitude: null,
    officeLongitude: null,
    officeRadiusMeters: null,
    updateOfficeLocation: true,
  };
  protected readonly locating = signal(false);

  /** Fills the office location from this device, so nobody has to look up coordinates. */
  protected useCurrentLocation(): void {
    if (!navigator.geolocation) {
      this.toast.show('This browser cannot share its location. Type the coordinates instead.', 'warning');
      return;
    }
    this.locating.set(true);
    navigator.geolocation.getCurrentPosition(
      ({ coords }) => {
        this.locating.set(false);
        this.profileForm.officeLatitude = Number(coords.latitude.toFixed(6));
        this.profileForm.officeLongitude = Number(coords.longitude.toFixed(6));
        this.profileForm.officeRadiusMeters ??= 200;
        this.toast.show(`Location found (accurate to about ${Math.round(coords.accuracy)} m). Save to apply it.`, 'success');
      },
      () => {
        this.locating.set(false);
        this.toast.show('Location is blocked or unavailable. Allow it in the browser or type the coordinates.', 'danger');
      },
      { enableHighAccuracy: true, timeout: 15000 },
    );
  }
  protected readonly initialProfileSnapshot = signal('');

  // Pagination state (for non-SuperAdmin directory & tabs 2, 3, 4)
  protected readonly pageSize = tablePageSize;
  protected readonly currentPage = signal(1);

  // Filter models as reactive signals
  protected readonly companyFilterName = signal('');
  protected readonly companyFilterProprietor = signal('');
  protected readonly deptFilterName = signal('');
  protected readonly desigFilterName = signal('');
  protected readonly holidayFilterName = signal('');

  // Data signals
  protected readonly companies = signal<CompanyRow[]>([]);
  protected readonly departments = signal<DepartmentRow[]>([]);
  protected readonly holidays = signal<HolidayRow[]>([]);

  protected readonly standardTimezoneOptions: SelectOption[] = this.standardTimezones.map((tz) => ({
    v: tz.value,
    l: tz.label,
  }));
  protected readonly profileTimeZoneOptions: SelectOption[] = STANDARD_TIMEZONES.map((t) => ({ v: t.value, l: t.label }));
  protected readonly profileCurrencyOptions: SelectOption[] = [
    { v: 'INR', l: 'INR (₹) — Indian Rupee (Default)' },
    { v: 'USD', l: 'USD ($) — US Dollar' },
    { v: 'AED', l: 'AED (AED) — UAE Dirham' },
    { v: 'EUR', l: 'EUR (€) — Euro' },
    { v: 'GBP', l: 'GBP (£) — British Pound' },
    { v: 'SAR', l: 'SAR (SAR) — Saudi Riyal' },
    { v: 'CAD', l: 'CAD (C$) — Canadian Dollar' },
    { v: 'AUD', l: 'AUD (A$) — Australian Dollar' },
    { v: 'SGD', l: 'SGD (S$) — Singapore Dollar' },
  ];
  protected readonly workingDaysOptions: SelectOption[] = [
    { v: 5, l: '5 Days (Mon–Fri, Sat & Sun Week Off)' },
    { v: 5.5, l: '5.5 Days (Half Sat, Sun Week Off)' },
    { v: 6, l: '6 Days (Mon–Sat, Sun Week Off)' },
    { v: 7, l: '7 Days (No Weekly Off)' },
  ];
  protected readonly companyTimeZoneOptions: SelectOption[] = STANDARD_TIMEZONES.map((t) => ({ v: t.value, l: t.label }));
  protected readonly desigDeptOptions = computed<SelectOption[]>(() => [
    { v: '', l: 'All / No Specific Department' },
    ...this.departments().map((d) => ({ v: d.name, l: d.name })),
  ]);

  // Super Admin Tenant Database State
  protected readonly tenantSearch = signal('');

  private tenantSearchRef?: ElementRef<HTMLInputElement>;
  @ViewChild('tenantSearchInput') set tenantSearchSetter(ref: ElementRef<HTMLInputElement> | undefined) {
    this.tenantSearchRef = ref;
    if (ref?.nativeElement && !this.tenantSearch()) {
      ref.nativeElement.value = '';
      setTimeout(() => {
        if (ref?.nativeElement && !this.tenantSearch()) {
          ref.nativeElement.value = '';
        }
      }, 50);
    }
  }

  protected clearTenantSearch(): void {
    this.tenantSearch.set('');
    this.tenantPage.set(1);
    if (this.tenantSearchRef?.nativeElement) {
      this.tenantSearchRef.nativeElement.value = '';
    }
  }
  protected readonly tenantPage = signal<number>(1);
  protected readonly tenants = serverPage({
    page: this.tenantPage,
    active: computed(() => this.isSuperAdmin() && this.activeTab() === 'directory'),
    query: computed(() => ({ search: this.tenantSearch().trim() })),
    fetch: (query, page, pageSize) => this.api.page<CompanyListItem>('/companies', { ...query, page, pageSize }),
  });
  protected readonly showCreateTenant = signal(false);
  protected readonly showEditTenant = signal(false);
  protected readonly showDeleteTenantConfirm = signal(false);
  protected readonly showTenantDetail = signal(false);
  protected readonly tenantDetail = signal<CompanyDetail | null>(null);
  protected readonly editingTenant = signal<CompanyListItem | null>(null);
  protected readonly tenantToDelete = signal<CompanyListItem | null>(null);
  protected readonly savingTenant = signal(false);
  protected readonly tenantCreationProgress = signal<number>(0);
  protected readonly tenantCreationStage = signal<string>('Initializing database...');
  private tenantCreationTimer: ReturnType<typeof setInterval> | null = null;
  protected readonly busyTenantId = signal<string | null>(null);
  protected readonly activationUrl = signal<string | null>(null);
  /** Why the email with the link above failed, or null when it was sent. */
  protected readonly activationEmailError = signal<string | null>(null);

  // Tenant Company Employees Pagination in Modal
  protected readonly tenantEmpPage = signal<number>(1);
  protected readonly tenantEmpPageSize = signal<number>(8);
  protected readonly tenantEmpSearch = signal<string>('');

  private readonly foundTenantEmployees = serverSearch(this.tenantEmpSearch, (search) =>
    this.api.tenantCompanyEmployees(this.tenantDetail()!.id, search),
  );
  protected readonly tenantFilteredEmployees = computed(() => this.foundTenantEmployees() ?? this.tenantDetail()?.employees ?? []);

  protected readonly tenantEmpTotalPages = computed(() => {
    const count = this.tenantFilteredEmployees().length;
    const size = this.tenantEmpPageSize();
    return Math.max(1, Math.ceil(count / size));
  });

  protected readonly tenantPagedEmployees = computed(() => {
    const list = this.tenantFilteredEmployees();
    const page = this.tenantEmpPage();
    const size = this.tenantEmpPageSize();
    const start = (page - 1) * size;
    return list.slice(start, start + size);
  });

  protected readonly tenantEmpStartIndex = computed(() => {
    const total = this.tenantFilteredEmployees().length;
    if (total === 0) return 0;
    return (this.tenantEmpPage() - 1) * this.tenantEmpPageSize() + 1;
  });

  protected readonly tenantEmpEndIndex = computed(() => {
    const total = this.tenantFilteredEmployees().length;
    return Math.min(this.tenantEmpPage() * this.tenantEmpPageSize(), total);
  });

  protected changeTenantEmpPage(page: number): void {
    if (page >= 1 && page <= this.tenantEmpTotalPages()) {
      this.tenantEmpPage.set(page);
    }
  }

  protected onTenantEmpSearchChange(val: string): void {
    this.tenantEmpSearch.set(val);
    this.tenantEmpPage.set(1);
  }

  protected tenantCreateForm: CreateCompanyRequest = emptyTenantForm();
  protected tenantEditForm: UpdateCompanyRequest = {
    name: '',
    adminFullName: '',
    adminEmail: '',
    contactName: '',
    contactEmail: '',
    timeZone: '',
    logoUrl: '',
  };

  protected readonly uploadingTenantLogo = signal(false);
  protected readonly tenantLogoLoadFailed = signal(false);
  protected readonly editTenantLogoLoadFailed = signal(false);

  // Regular Company Modal signals
  protected readonly showCompanyModal = signal(false);
  protected readonly editingCompanyId = signal<string | null>(null);
  protected companyForm = {
    name: '',
    code: '',
    proprietor: '',
    brandName: '',
    contactEmail: '',
    contactNumber: '',
    addressLine1: '',
    addressLine2: '',
    timeZone: 'UTC',
    registrationNumber: '',
  };

  protected readonly showDeptModal = signal(false);
  protected readonly editingDeptId = signal<string | null>(null);
  protected deptForm = { name: '', code: '', description: '' };

  protected readonly showDesigModal = signal(false);
  protected readonly editingDesigId = signal<string | null>(null);
  protected desigForm = { name: '', department: '', description: '' };

  protected readonly showBranchModal = signal(false);
  protected readonly savingBranch = signal(false);
  protected readonly editingBranch = signal<BranchDto | null>(null);
  protected readonly branchFilterName = signal('');
  protected branchForm: LocationValue & { name: string; managerName: string; location: string } = { name: '', managerName: '', location: '', ...NEW_LOCATION };
  /** The server lets only HR and admins change branches. */
  protected readonly canManageBranches = computed(() => ['Super Admin', 'Company Admin', 'HR Manager', 'HR'].includes(this.session.activeRole()) && this.perms.canEdit('Company'));

  protected readonly showHolidayModal = signal(false);
  protected readonly editingHolidayId = signal<string | null>(null);
  protected readonly selectedHolidayMonth = signal<number | 'all'>('all');
  protected readonly monthCarouselItems = [
    { idx: 0, label: 'Jan' },
    { idx: 1, label: 'Feb' },
    { idx: 2, label: 'Mar' },
    { idx: 3, label: 'Apr' },
    { idx: 4, label: 'May' },
    { idx: 5, label: 'Jun' },
    { idx: 6, label: 'Jul' },
    { idx: 7, label: 'Aug' },
    { idx: 8, label: 'Sep' },
    { idx: 9, label: 'Oct' },
    { idx: 10, label: 'Nov' },
    { idx: 11, label: 'Dec' },
  ];
  protected holidayForm = { name: '', date: '', endDate: '', description: '' };
  private modalSnapshots: Record<string, string> = {};

  @HostListener('document:keydown.escape')
  protected onEscapePressed(): void {
    if (this.confirmDialog.state()) return;
    if (this.showCreateTenant()) void this.requestCloseModal('createTenant');
    else if (this.showEditTenant()) void this.requestCloseModal('editTenant');
    else if (this.showCompanyModal()) void this.requestCloseModal('company');
    else if (this.showDeptModal()) void this.requestCloseModal('dept');
    else if (this.showDesigModal()) void this.requestCloseModal('desig');
    else if (this.showBranchModal()) void this.requestCloseModal('branch');
    else if (this.showHolidayModal()) void this.requestCloseModal('holiday');
  }

  @HostListener('window:beforeunload', ['$event'])
  protected onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.isProfileDirty()) {
      event.preventDefault();
      event.returnValue = '';
    }
  }

  ngOnInit(): void {
    if (this.isSuperAdmin()) {
      this.activeTab.set('directory');
      this.loadTenantCompanies();

      // Dynamically poll tenant status and provisioning updates
      this.pollTimer = setInterval(() => {
        if (
          !document.hidden &&
          this.activeTab() === 'directory' &&
          !this.showTenantDetail() &&
          !this.showCreateTenant() &&
          !this.showEditTenant() &&
          !this.showDeleteTenantConfirm()
        ) {
          this.tenants.reload(true);
        }
      }, 15000);

      this.route.queryParams.subscribe((params) => {
        if (params['action'] === 'new' || params['create'] === 'true') {
          this.openCreateTenant();
        }
        if (params['edit']) {
          this.api.tenantCompanies().subscribe((list) => {
            const target = list.find((x) => x.id === params['edit']);
            if (target) this.editTenant(target);
          });
          // Take it out of the address, so a refresh does not open the form again.
          void this.router.navigate([], { queryParams: {}, replaceUrl: true });
        }
        if (params['id']) {
          const targetId = params['id'];
          this.api.tenantCompanies().subscribe({
            next: (list) => {
              const target = list?.find((x) => x.id === targetId);
              if (target) {
                this.viewTenant(target);
              }
            },
          });
        }
        if (params['search'] && typeof params['search'] === 'string' && params['search'].trim()) {
          this.tenantSearch.set(params['search'].trim());
        } else {
          this.tenantSearch.set('');
        }
      });
    } else {
      this.route.queryParams.subscribe((params) => {
        const tab = params['tab'] as CompanyTab | undefined;
        if (params['tab'] === 'holiday') {
          // Holidays moved to the Leave page; keep old links and bookmarks working.
          void this.router.navigate(['/leave'], { queryParams: { section: 'holidays' }, replaceUrl: true });
        } else if (tab && ['profile', 'departments', 'designations', 'branches'].includes(tab)) {
          this.selectTab(tab);
        } else {
          this.activeTab.set('profile');
          this.loadCompanyProfile();
        }
      });
    }
    this.loadBackendData();
  }

  ngOnDestroy(): void {
    if (this.pollTimer) {
      clearInterval(this.pollTimer);
      this.pollTimer = null;
    }
    this.stopTenantCreationProgress();
  }

  protected isProfileDirty(): boolean {
    const base = this.initialProfileSnapshot();
    if (!base || this.activeTab() !== 'profile' || this.isSuperAdmin()) return false;
    return formKey(this.profileForm) !== base;
  }

  async canDeactivate(): Promise<boolean> {
    if (this.isProfileDirty()) {
      const discard = await this.confirmDialog.confirmDiscardChanges('Company Profile');
      if (!discard) return false;
      this.initialProfileSnapshot.set('');
    }
    return true;
  }

  protected async selectTab(tab: CompanyTab): Promise<void> {
    if (tab !== this.activeTab() && this.isProfileDirty()) {
      const discard = await this.confirmDialog.confirmDiscardChanges('Company Profile');
      if (!discard) return;
      this.initialProfileSnapshot.set('');
    }
    this.activeTab.set(tab);
    this.currentPage.set(1);
    this.closeAndClearFilter();
    if (tab === 'directory' && this.isSuperAdmin()) {
      this.loadTenantCompanies();
    } else if (tab === 'profile' && !this.isSuperAdmin()) {
      this.loadCompanyProfile();
    }
  }

  protected currentHeaderTitle(): string {
    if (this.isSuperAdmin()) return 'Companies';
    switch (this.activeTab()) {
      case 'directory': return 'Companies';
      case 'profile': return 'Company Profile & Branding';
      case 'departments': return 'Departments';
      case 'designations': return 'Designations';
      case 'branches': return 'Branches';
    }
  }

  protected addTooltipText(): string {
    switch (this.activeTab()) {
      case 'departments': return 'Add Department';
      case 'designations': return 'Add Designation';
      case 'branches': return 'Add Branch';
      case 'directory': return 'New Company';
      default: return 'Add New';
    }
  }

  // --- Company Profile & Branding Methods (Tenant) ---
  protected loadCompanyProfile(): void {
    this.loadingProfile.set(true);
    this.logoLoadFailed.set(false);
    this.api.company().subscribe({
      next: (data) => {
        this.loadingProfile.set(false);
        if (data) {
          this.profileForm = {
            companyName: data.companyName || '',
            hrEmail: data.hrEmail || '',
            timeZone: data.timeZone || 'UTC',
            tradeLicense: data.tradeLicense || '',
            trn: data.trn || '',
            industry: data.industry || '',
            foundedYear: data.foundedYear || null,
            website: data.website || '',
            address: data.address || '',
            city: data.city || '',
            state: data.state || '',
            stateCode: data.stateCode || '',
            country: data.country || '',
            countryCode: data.countryCode || '',
            phone: data.phone || '',
            payrollCurrency: data.payrollCurrency || 'INR',
            logoUrl: data.logoUrl || null,
            taxNumberLabel: data.taxNumberLabel || 'Tax Number',
            registrationNumberLabel: data.registrationNumberLabel || 'Registration Number',
            workingDaysPerWeek: data.workingDaysPerWeek ?? 5.0,
            officeLatitude: data.officeLatitude ?? null,
            officeLongitude: data.officeLongitude ?? null,
            officeRadiusMeters: data.officeRadiusMeters ?? null,
            updateOfficeLocation: true,
          };
          this.initialProfileSnapshot.set(formKey(this.profileForm));
          if (data.logoUrl) {
            this.session.updateCompanyLogo(data.logoUrl);
          }
          if (data.payrollCurrency) {
            this.currencyService.setCurrency(data.payrollCurrency);
          }
        }
      },
      error: () => {
        this.loadingProfile.set(false);
        this.toast.show('Could not load company profile settings.', 'danger');
      },
    });
  }

  protected patchProfileLocation(location: LocationValue): void {
    this.profileForm = { ...this.profileForm, ...location };
  }

  protected saveCompanyProfile(): void {
    if (!this.canEditCompany()) {
      this.toast.show('You do not have permission to modify company settings.', 'danger');
      return;
    }
    if (!this.profileForm.companyName?.trim()) {
      this.toast.show('Company Name is required.', 'warning');
      return;
    }
    if (!isValidEmail(this.profileForm.hrEmail)) {
      this.toast.show('Please enter a valid Company HR Email (e.g. hr@company.com).', 'warning');
      return;
    }
    if (!this.profileForm.timeZone?.trim()) {
      this.toast.show('Time Zone is required.', 'warning');
      return;
    }

    this.savingProfile.set(true);
    const sent = formKey(this.profileForm);
    this.api.updateCompany(this.profileForm).subscribe({
      next: (res) => {
        this.savingProfile.set(false);
        this.initialProfileSnapshot.set(sent);
        this.toast.show('Company profile and branding saved successfully!', 'success');
        if (res.logoUrl !== undefined) {
          this.session.updateCompanyLogo(res.logoUrl);
        }
        if (res.companyName) {
          this.session.updateUser({ companyName: res.companyName });
        }
        if (res.payrollCurrency) {
          this.currencyService.setCurrency(res.payrollCurrency);
        }
      },
      error: (err) => {
        this.savingProfile.set(false);
        this.toast.show(extractApiError(err, 'Failed to save company profile.'), 'danger');
      },
    });
  }

  protected readonly acceptImgTypes = ACCEPT_IMG_TYPES;

  protected onLogoSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;

    const file = input.files[0];
    const check = validateImageFile(file);
    if (!check.valid) {
      this.toast.show(check.error || 'Invalid logo image.', 'danger');
      input.value = '';
      return;
    }

    this.uploadingLogo.set(true);
    this.api.uploadCompanyLogo(file).subscribe({
      next: (res) => {
        this.uploadingLogo.set(false);
        this.logoLoadFailed.set(false);
        this.profileForm.logoUrl = res.logoUrl;
        this.session.updateCompanyLogo(res.logoUrl);
        this.toast.show('Company logo uploaded and synchronized!', 'success');
        input.value = '';
      },
      error: (err) => {
        this.uploadingLogo.set(false);
        input.value = '';
        this.toast.show(err?.error?.title || 'Logo upload failed. Please ensure the file is a valid image.', 'danger');
      },
    });
  }

  protected removeLogo(): void {
    if (!this.canEditCompany()) return;
    this.profileForm.logoUrl = null;
    this.logoLoadFailed.set(false);
    this.session.updateCompanyLogo(null);
  }

  // --- Super Admin Tenant Companies Methods ---
  protected loadTenantCompanies(): void {
    this.tenants.reload();
  }

  protected onTenantLogoSelected(event: Event, isEdit: boolean = false): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;

    const file = input.files[0];
    const check = validateImageFile(file);
    if (!check.valid) {
      this.toast.show(check.error || 'Invalid logo image (JPG or PNG up to 2MB).', 'danger');
      input.value = '';
      return;
    }

    this.uploadingTenantLogo.set(true);
    const code = isEdit ? (this.editingTenant()?.code || 'HRNEXUS') : (this.tenantCreateForm.code || 'HRNEXUS');
    this.api.uploadFile(file, code, 'company-logo').subscribe({
      next: (res) => {
        this.uploadingTenantLogo.set(false);
        const url = res.cloudinaryUrl || res.url;
        if (isEdit) {
          this.tenantEditForm.logoUrl = url;
          this.editTenantLogoLoadFailed.set(false);
        } else {
          this.tenantCreateForm.logoUrl = url;
          this.tenantLogoLoadFailed.set(false);
        }
        this.toast.show('Company logo uploaded successfully!', 'success');
        input.value = '';
      },
      error: (err) => {
        this.uploadingTenantLogo.set(false);
        input.value = '';
        this.toast.show(err?.error?.message || err?.message || 'Logo upload failed. Please ensure file is valid JPG or PNG under 2MB.', 'danger');
      },
    });
  }

  protected removeTenantLogo(isEdit: boolean = false): void {
    if (isEdit) {
      this.tenantEditForm.logoUrl = '';
      this.editTenantLogoLoadFailed.set(false);
    } else {
      this.tenantCreateForm.logoUrl = '';
      this.tenantLogoLoadFailed.set(false);
    }
  }

  protected openCreateTenant(): void {
    this.tenantCreateForm = emptyTenantForm();
    this.tenantLogoLoadFailed.set(false);
    this.modalSnapshots['createTenant'] = formKey(this.tenantCreateForm);
    this.showCreateTenant.set(true);
  }

  private startTenantCreationProgress(): void {
    this.stopTenantCreationProgress();
    this.tenantCreationProgress.set(12);
    this.tenantCreationStage.set('Connecting to cluster & allocating database...');

    const stages = [
      { at: 600, pct: 32, label: 'Allocating dedicated database schema...' },
      { at: 1300, pct: 58, label: 'Applying EF Core migrations & system tables...' },
      { at: 2200, pct: 78, label: 'Configuring default roles & admin security...' },
      { at: 3000, pct: 92, label: 'Registering tenant in central company registry...' },
    ];

    const start = Date.now();
    this.tenantCreationTimer = setInterval(() => {
      const elapsed = Date.now() - start;
      for (let i = stages.length - 1; i >= 0; i--) {
        if (elapsed >= stages[i].at) {
          if (this.tenantCreationProgress() < stages[i].pct) {
            this.tenantCreationProgress.set(stages[i].pct);
            this.tenantCreationStage.set(stages[i].label);
          }
          break;
        }
      }
      if (this.tenantCreationProgress() >= 92 && this.tenantCreationProgress() < 96) {
        this.tenantCreationProgress.update((p) => Math.min(96, p + 1));
      }
    }, 250);
  }

  private stopTenantCreationProgress(): void {
    if (this.tenantCreationTimer) {
      clearInterval(this.tenantCreationTimer);
      this.tenantCreationTimer = null;
    }
  }

  protected saveTenant(): void {
    if (!this.tenantCreateForm.name?.trim() || !this.tenantCreateForm.adminFullName?.trim() || !this.tenantCreateForm.adminEmail?.trim()) {
      this.toast.show('Company name, administrator name and email are required.', 'warning');
      return;
    }

    const payload: CreateCompanyRequest = {
      name: this.tenantCreateForm.name.trim(),
      code: this.tenantCreateForm.code?.trim() || undefined,
      adminFullName: this.tenantCreateForm.adminFullName.trim(),
      adminEmail: this.tenantCreateForm.adminEmail.trim(),
      contactName: this.tenantCreateForm.contactName?.trim() || undefined,
      contactEmail: this.tenantCreateForm.contactEmail?.trim() || undefined,
      timeZone: this.tenantCreateForm.timeZone?.trim() || 'UTC',
      logoUrl: this.tenantCreateForm.logoUrl?.trim() || undefined,
    };

    this.savingTenant.set(true);
    this.startTenantCreationProgress();

    this.api.createTenantCompany(payload).subscribe({
      next: (result) => {
        this.stopTenantCreationProgress();
        this.tenantCreationProgress.set(100);
        this.tenantCreationStage.set('Provisioning complete!');

        setTimeout(() => {
          this.savingTenant.set(false);
          this.tenantCreationProgress.set(0);
          this.showCreateTenant.set(false);
          this.handleProvisioningResult(result);
          this.loadTenantCompanies();
        }, 450);
      },
      error: (error) => {
        this.stopTenantCreationProgress();
        this.savingTenant.set(false);
        this.tenantCreationProgress.set(0);
        this.toast.show(this.extractTenantApiError(error, 'Could not create the company.'), 'danger');
      },
    });
  }

  protected editTenant(company: CompanyListItem): void {
    this.editingTenant.set(company);
    this.editTenantLogoLoadFailed.set(false);
    const initial = {
      name: company.name,
      adminFullName: company.adminFullName,
      adminEmail: company.adminEmail,
      contactName: company.contactName ?? '',
      contactEmail: company.contactEmail ?? '',
      timeZone: company.timeZone ?? '',
      logoUrl: company.logoUrl ?? '',
    };
    this.tenantEditForm = { ...initial };
    this.modalSnapshots['editTenant'] = formKey(this.tenantEditForm);
    this.showEditTenant.set(true);

    this.api.tenantCompany(company.id).subscribe({
      next: (d) => {
        if (this.editingTenant()?.id !== company.id) return;
        const wasUntouched = formKey(this.tenantEditForm) === this.modalSnapshots['editTenant'];
        this.tenantEditForm = {
          name: this.tenantEditForm.name === initial.name ? d.name : this.tenantEditForm.name,
          adminFullName: this.tenantEditForm.adminFullName === initial.adminFullName ? d.adminFullName : this.tenantEditForm.adminFullName,
          adminEmail: this.tenantEditForm.adminEmail === initial.adminEmail ? d.adminEmail : this.tenantEditForm.adminEmail,
          contactName: this.tenantEditForm.contactName === initial.contactName ? (d.contactName ?? '') : this.tenantEditForm.contactName,
          contactEmail: this.tenantEditForm.contactEmail === initial.contactEmail ? (d.contactEmail ?? '') : this.tenantEditForm.contactEmail,
          timeZone: this.tenantEditForm.timeZone === initial.timeZone ? (d.timeZone ?? '') : this.tenantEditForm.timeZone,
          logoUrl: this.tenantEditForm.logoUrl === initial.logoUrl ? (d.logoUrl ?? initial.logoUrl) : this.tenantEditForm.logoUrl,
        };
        if (wasUntouched) {
          this.modalSnapshots['editTenant'] = formKey(this.tenantEditForm);
        }
      },
      error: () => { },
    });
  }

  protected closeEditTenant(): void {
    this.showEditTenant.set(false);
    this.editingTenant.set(null);
  }

  protected saveEditTenant(): void {
    const c = this.editingTenant();
    if (!c) return;
    if (!this.tenantEditForm.name?.trim() || !this.tenantEditForm.adminFullName?.trim() || !this.tenantEditForm.adminEmail?.trim()) {
      this.toast.show('Company name, administrator name, and administrator email are required.', 'warning');
      return;
    }

    const payload: UpdateCompanyRequest = {
      name: this.tenantEditForm.name.trim(),
      adminFullName: this.tenantEditForm.adminFullName.trim(),
      adminEmail: this.tenantEditForm.adminEmail.trim(),
      contactName: this.tenantEditForm.contactName?.trim() ?? '',
      contactEmail: this.tenantEditForm.contactEmail?.trim() ?? '',
      timeZone: this.tenantEditForm.timeZone?.trim() || undefined,
      logoUrl: this.tenantEditForm.logoUrl?.trim() ?? '',
    };
    const adminEmailChanged = payload.adminEmail!.toLowerCase() !== (c.adminEmail || '').trim().toLowerCase();

    this.savingTenant.set(true);
    this.api.updateTenantCompany(c.id, payload).subscribe({
      next: (updated) => {
        this.savingTenant.set(false);
        this.showEditTenant.set(false);
        this.editingTenant.set(null);
        if (adminEmailChanged) {
          this.activationUrl.set(updated.activationUrl ?? null);
          this.activationEmailError.set(updated.invitationError || null);
          if (updated.activationUrl && !updated.invitationError) {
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
        this.loadTenantCompanies();
      },
      error: (error) => {
        this.savingTenant.set(false);
        this.toast.show(this.extractTenantApiError(error, 'Could not update the company.'), 'danger');
      },
    });
  }

  private extractTenantApiError(error: any, fallback: string): string {
    const errObj = error?.error;
    if (errObj?.errors && typeof errObj.errors === 'object') {
      const details = Object.values(errObj.errors).flat().join(' ');
      if (details) return details;
    }
    return errObj?.message || errObj?.detail || errObj?.title || fallback;
  }

  protected confirmDeleteTenant(company: CompanyListItem): void {
    if (company.isDefault) {
      this.toast.show('The default company cannot be deleted.', 'warning');
      return;
    }
    this.tenantToDelete.set(company);
    this.showDeleteTenantConfirm.set(true);
  }

  protected cancelDeleteTenant(): void {
    this.tenantToDelete.set(null);
    this.showDeleteTenantConfirm.set(false);
  }

  protected deleteTenantCompanyConfirmed(): void {
    const c = this.tenantToDelete();
    if (!c) return;

    this.savingTenant.set(true);
    this.api.deleteTenantCompany(c.id).subscribe({
      next: () => {
        this.savingTenant.set(false);
        this.showDeleteTenantConfirm.set(false);
        this.tenantToDelete.set(null);
        this.toast.show(`Company "${c.name}" and dedicated database removed successfully.`, 'success');
        this.loadTenantCompanies();
      },
      error: (error) => {
        this.savingTenant.set(false);
        this.toast.show(error?.error?.title ?? 'Could not delete the company.', 'danger');
      },
    });
  }

  protected viewTenant(company: CompanyListItem): void {
    this.busyTenantId.set(company.id);
    this.tenantEmpPage.set(1);
    this.tenantEmpSearch.set('');
    this.api.tenantCompany(company.id).subscribe({
      next: (detail) => {
        this.busyTenantId.set(null);
        this.tenantDetail.set(detail);
        this.showTenantDetail.set(true);
      },
      error: () => {
        this.busyTenantId.set(null);
        this.toast.show('Could not load company details.', 'danger');
      },
    });
  }

  protected closeTenantDetail(): void {
    this.showTenantDetail.set(false);
    this.tenantDetail.set(null);
  }

  protected retryTenant(company: CompanyListItem): void {
    this.busyTenantId.set(company.id);
    this.api.retryProvisioning(company.id).subscribe({
      next: (result) => {
        this.busyTenantId.set(null);
        this.handleProvisioningResult(result);
        this.loadTenantCompanies();
      },
      error: (error) => {
        this.busyTenantId.set(null);
        this.toast.show(error?.error?.title ?? 'Retry failed.', 'danger');
      },
    });
  }

  protected canResendInvite(c: CompanyListItem): boolean {
    return !c.isDefault && !!c.databaseName && c.status !== 'Suspended' && c.invitationStatus !== 'Accepted';
  }

  /** Mail servers answer in technical terms: name the likely cause first, then keep the original words. */
  protected emailErrorText(error: string): string {
    const e = error.toLowerCase();
    if (e.includes('mail server could not be reached')) return error;
    if (/5\.7\.|authenticat|username and password|credentials/.test(e)) {
      return `The mail account refused the sign-in. Check the email password on the server. (${error})`;
    }
    if (/timed out|timeout|refused|unable to connect|no such host|failure sending mail|did not properly respond/.test(e)) {
      return `The server could not reach the mail service. (${error})`;
    }
    return error;
  }

  protected resendTenant(company: { id: string; name?: string }): void {
    this.busyTenantId.set(company.id);
    this.api.resendInvitation(company.id).subscribe({
      next: (result) => {
        this.busyTenantId.set(null);
        this.loadTenantCompanies();
        this.activationUrl.set(result.activationUrl ?? null);
        this.activationEmailError.set(result.error || null);
        if (result.error) {
          this.toast.show('The email could not be sent. The reason is shown on the page.', 'danger');
        } else {
          this.toast.show('Invitation email sent.', 'success');
        }
      },
      error: (error) => {
        this.busyTenantId.set(null);
        this.toast.show(error?.error?.title ?? 'Could not resend the invitation.', 'danger');
      },
    });
  }

  protected resendDetail(): void {
    const d = this.tenantDetail();
    if (!d) return;
    this.closeTenantDetail();
    this.resendTenant(d);
  }

  protected async toggleTenantStatus(company: CompanyListItem): Promise<void> {
    if (!(await this.confirmDialog.confirm(tenantStatusQuestion(company)))) return;

    const reactivating = company.status === 'Suspended';
    this.busyTenantId.set(company.id);
    const request = reactivating
      ? this.api.activateTenantCompany(company.id)
      : this.api.suspendTenantCompany(company.id);

    request.subscribe({
      next: () => {
        this.busyTenantId.set(null);
        this.toast.show(reactivating ? 'Company activated.' : 'Company suspended.', 'success');
        this.loadTenantCompanies();
      },
      error: (error) => {
        this.busyTenantId.set(null);
        this.toast.show(extractApiError(error, 'Action failed.'), 'danger');
      },
    });
  }

  protected copyActivationLink(): void {
    const url = this.activationUrl();
    if (!url) return;
    void navigator.clipboard
      ?.writeText(url)
      .then(() => this.toast.show('Activation link copied to clipboard.', 'success'))
      .catch(() => this.toast.show('Copy failed — select the link manually.', 'warning'));
  }

  protected dismissActivationLink(): void {
    this.activationUrl.set(null);
  }

  protected statusBadge(status: string): string {
    switch (status) {
      case 'Active': return 'badge-success';
      case 'Provisioning': return 'badge-warning';
      case 'Suspended': return 'badge-info';
      default: return 'badge-danger';
    }
  }

  protected inviteBadge(status: string): string {
    switch (status) {
      case 'Sent':
      case 'Accepted': return 'badge-success';
      case 'Pending': return 'badge-warning';
      case 'Failed': return 'badge-danger';
      default: return 'badge-info';
    }
  }

  private handleProvisioningResult(result: CompanyProvisioningResult): void {
    if (result.activationUrl) {
      this.activationEmailError.set(result.invitationStatus === 'Failed' ? 'Use “Resend email” below to try again.' : null);
      this.activationUrl.set(result.activationUrl);
    }
    if (result.status === 'Failed' || result.error) {
      this.toast.show(`Provisioning failed: ${result.error ?? 'unknown error'}`, 'danger');
    } else {
      this.toast.show(`"${result.databaseName}" provisioned and ready.`, 'success');
    }
  }

  // --- Non-SuperAdmin Company Directory Filter & CRUD ---
  protected readonly filteredCompanies = computed(() => {
    const rawName = (this.companyFilterName() || '').trim().toLowerCase();
    const rawProp = (this.companyFilterProprietor() || '').trim().toLowerCase();
    return this.companies().filter((c) => {
      const matchName = !rawName || (c.name || '').toLowerCase().includes(rawName);
      const matchProp = !rawProp || (c.proprietor || '').toLowerCase().includes(rawProp);
      return matchName && matchProp;
    });
  });

  protected readonly departmentPage = serverPage({
    page: this.currentPage,
    active: computed(() => this.activeTab() === 'departments'),
    query: computed(() => ({ search: this.deptFilterName().trim() })),
    fetch: (query, page, pageSize) =>
      this.api.page<DepartmentDto>('/organization/departments', { ...query, page, pageSize }).pipe(
        map((res) => ({ items: res.items.map((d, i) => this.toDepartmentRow(d, (page - 1) * pageSize + i)), total: res.total })),
      ),
  });

  protected readonly designationPage = serverPage({
    page: this.currentPage,
    active: computed(() => this.activeTab() === 'designations'),
    query: computed(() => ({ search: this.desigFilterName().trim() })),
    fetch: (query, page, pageSize) =>
      this.api.page<DesignationDto>('/organization/designations', { ...query, page, pageSize }).pipe(
        map((res) => ({
          items: res.items.map((ds, i): DesignationRow => ({
            id: ds.id,
            srNo: (page - 1) * pageSize + i + 1,
            name: ds.name,
            employeeCount: ds.employeeCount || 0,
            grade: ds.grade,
            department: ds.department || '',
            description: ds.description || '',
          })),
          total: res.total,
        })),
      ),
  });

  protected readonly branchPage = serverPage({
    page: this.currentPage,
    active: computed(() => this.activeTab() === 'branches'),
    query: computed(() => ({ search: this.branchFilterName().trim() })),
    fetch: (query, page, pageSize) =>
      this.api.page<BranchDto>('/organization/branches', { ...query, page, pageSize }).pipe(
        map((res) => ({
          items: res.items.map((b, i) => ({ ...b, srNo: (page - 1) * pageSize + i + 1, address: this.branchAddress(b) })),
          total: res.total,
        })),
      ),
  });

  /** Older branches have the city and state inside the address text, so those are not repeated. */
  private branchAddress(b: BranchDto): string {
    const written = b.location.toLowerCase();
    return [b.location, ...[b.city, b.state, b.country].filter((part) => part && !written.includes(part.toLowerCase()))].join(', ');
  }

  private toDepartmentRow(d: DepartmentDto, index: number): DepartmentRow {
    return {
      id: d.id,
      srNo: index + 1,
      name: d.name,
      code: d.code,
      employeeCount: d.employeeCount || 0,
      description: d.description || '',
    };
  }

  protected holidayIntersectsMonth(h: HolidayRow, monthIdx: number): boolean {
    if (!h.date) return false;
    const startM = parseInt(h.date.slice(5, 7), 10) - 1;
    const endIso = h.endDate && h.endDate >= h.date ? h.endDate : h.date;
    const endM = parseInt(endIso.slice(5, 7), 10) - 1;
    const startY = parseInt(h.date.slice(0, 4), 10);
    const endY = parseInt(endIso.slice(0, 4), 10);
    if (endY > startY) {
      return monthIdx >= startM || monthIdx <= endM;
    }
    return monthIdx >= startM && monthIdx <= endM;
  }

  protected holidayMonthCount(monthIdx: number): number {
    return this.holidays().filter((h) => this.holidayIntersectsMonth(h, monthIdx)).length;
  }

  protected isHolidayPast(h: HolidayRow): boolean {
    const d = new Date();
    const todayIso = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    const effectiveEnd = h.endDate && h.endDate >= h.date ? h.endDate : h.date;
    return Boolean(effectiveEnd && effectiveEnd < todayIso);
  }

  protected formatHolidayDisplayDate(h: HolidayRow): string {
    const fmt = (iso: string) => {
      const m = iso.match(/^(\d{4})-(\d{2})-(\d{2})$/);
      if (!m) return iso;
      const dt = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
      return dt.toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' });
    };
    if (!h.date) return '—';
    if (h.endDate && h.endDate > h.date) {
      const s = new Date(h.date);
      const e = new Date(h.endDate);
      const days = Math.max(2, Math.round((e.getTime() - s.getTime()) / (1000 * 60 * 60 * 24)) + 1);
      const fmtShort = (iso: string) => {
        const m = iso.match(/^(\d{4})-(\d{2})-(\d{2})$/);
        if (!m) return iso;
        return new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
      };
      return `${fmtShort(h.date)} – ${fmtShort(h.endDate)} (${days} days)`;
    }
    return fmt(h.date);
  }

  protected readonly filteredHolidays = computed(() => {
    let list = this.holidays();
    const selMonth = this.selectedHolidayMonth();
    if (selMonth !== 'all') {
      list = list.filter((h) => this.holidayIntersectsMonth(h, selMonth));
    }

    const raw = (this.holidayFilterName() || '')
      .replace(/[\u00A0\u1680\u180e\u2000-\u200b\u202f\u205f\u3000\ufeff]/g, ' ')
      .trim()
      .toLowerCase();
    const tokens = raw ? raw.split(/\s+/).filter(Boolean) : [];
    if (tokens.length === 0) return list;

    return list.filter((h) => {
      const text = `${h.name || ''} ${h.date || ''} ${h.endDate || ''} ${h.description || ''}`.toLowerCase();
      if (text.includes(raw)) return true;
      return tokens.every((t) => text.includes(t));
    });
  });

  // Paginated slices
  protected readonly paginatedCompanies = computed(() => {
    const list = this.filteredCompanies();
    const size = Number(this.pageSize());
    const start = (this.currentPage() - 1) * size;
    return list.slice(start, start + size);
  });

  protected readonly paginatedHolidays = computed(() => {
    const list = this.filteredHolidays();
    const size = Number(this.pageSize());
    const start = (this.currentPage() - 1) * size;
    return list.slice(start, start + size);
  });

  protected currentTotalCount(): number {
    switch (this.activeTab()) {
      case 'directory': return this.filteredCompanies().length;
      case 'profile': return 1;
      case 'departments': return this.departmentPage.total();
      case 'designations': return this.designationPage.total();
      case 'branches': return this.branchPage.total();
    }
  }

  protected currentStartIndex(): number {
    return (this.currentPage() - 1) * Number(this.pageSize());
  }

  protected currentEndIndex(): number {
    const count = this.currentTotalCount();
    if (count === 0) return 0;
    const end = this.currentStartIndex() + Number(this.pageSize());
    return end > count ? count : end;
  }

  protected totalPages(): number {
    const count = this.currentTotalCount();
    const size = Number(this.pageSize());
    return count > 0 ? Math.ceil(count / size) : 1;
  }

  protected readonly pageNumbers = computed<number[]>(() => {
    const total = this.totalPages();
    const current = this.currentPage();
    if (total <= 1) return [1];

    const pages: number[] = [];
    if (total <= 7) {
      for (let i = 1; i <= total; i++) pages.push(i);
      return pages;
    }

    const start = Math.max(1, current - 2);
    const end = Math.min(total, current + 2);
    for (let i = start; i <= end; i++) pages.push(i);
    return pages;
  });

  protected toggleFilterRow(): void {
    if (this.showFilterRow()) {
      this.closeAndClearFilter();
    } else {
      this.showFilterRow.set(true);
    }
  }

  // Closes filter row, clears all search terms, and resets pagination to page 1
  protected closeAndClearFilter(): void {
    this.deptFilterName.set('');
    this.desigFilterName.set('');
    this.branchFilterName.set('');
    this.holidayFilterName.set('');
    this.showFilterRow.set(false);
    this.currentPage.set(1);
  }

  protected clearDeptFilter(inputEl?: HTMLInputElement): void {
    this.deptFilterName.set('');
    if (inputEl) inputEl.value = '';
    this.currentPage.set(1);
  }

  protected clearBranchFilter(inputEl?: HTMLInputElement): void {
    this.branchFilterName.set('');
    if (inputEl) inputEl.value = '';
    this.currentPage.set(1);
  }

  protected clearDesigFilter(inputEl?: HTMLInputElement): void {
    this.desigFilterName.set('');
    if (inputEl) inputEl.value = '';
    this.currentPage.set(1);
  }

  protected clearHolidayFilter(inputEl?: HTMLInputElement): void {
    this.holidayFilterName.set('');
    if (inputEl) inputEl.value = '';
    this.currentPage.set(1);
  }

  protected resetCompanyFilters(): void {
    this.companyFilterName.set('');
    this.companyFilterProprietor.set('');
    this.currentPage.set(1);
  }

  protected openAddModal(): void {
    switch (this.activeTab()) {
      case 'directory':
        if (this.isSuperAdmin()) {
          this.openCreateTenant();
        } else {
          this.editingCompanyId.set(null);
          this.companyForm = {
            name: '',
            code: '',
            proprietor: '',
            brandName: '',
            contactEmail: '',
            contactNumber: '',
            addressLine1: '',
            addressLine2: '',
            timeZone: defaultTimeZone(),
            registrationNumber: '',
          };
          this.modalSnapshots['company'] = formKey(this.companyForm);
          this.showCompanyModal.set(true);
        }
        break;
      case 'branches':
        this.openBranch(null);
        break;
      case 'departments':
        this.editingDeptId.set(null);
        this.deptForm = { name: '', code: '', description: '' };
        this.modalSnapshots['dept'] = formKey(this.deptForm);
        this.showDeptModal.set(true);
        break;
      case 'designations':
        this.editingDesigId.set(null);
        this.desigForm = { name: '', department: '', description: '' };
        this.modalSnapshots['desig'] = formKey(this.desigForm);
        this.showDesigModal.set(true);
        break;
    }
  }

  protected onModalOverlayClick(event: MouseEvent, kind: string): void {
    if (!this.backdrop.shouldCloseOnClick(event)) return;
    void this.requestCloseModal(kind);
  }

  /** True once an open form differs from what it was opened with. */
  protected modalChanged(kind: string, state: unknown): boolean {
    return this.modalSnapshots[kind] !== undefined && formKey(state) !== this.modalSnapshots[kind];
  }

  protected async requestCloseModal(kind: string): Promise<void> {
    const map: Record<string, { label: string; getState: () => unknown; close: () => void }> = {
      createTenant: {
        label: 'Create Company',
        getState: () => this.tenantCreateForm,
        close: () => {
          if (!this.savingTenant()) this.showCreateTenant.set(false);
        },
      },
      editTenant: {
        label: 'Edit Company',
        getState: () => this.tenantEditForm,
        close: () => this.closeEditTenant(),
      },
      company: {
        label: 'Company Profile',
        getState: () => this.companyForm,
        close: () => this.showCompanyModal.set(false),
      },
      dept: {
        label: 'Department',
        getState: () => this.deptForm,
        close: () => this.showDeptModal.set(false),
      },
      desig: {
        label: 'Designation',
        getState: () => this.desigForm,
        close: () => this.showDesigModal.set(false),
      },
      branch: {
        label: 'Branch',
        getState: () => this.branchForm,
        close: () => this.showBranchModal.set(false),
      },
      holiday: {
        label: 'Holiday',
        getState: () => this.holidayForm,
        close: () => this.showHolidayModal.set(false),
      },
    };

    const entry = map[kind];
    if (!entry) return;
    if (kind === 'createTenant' && this.savingTenant()) return;

    if (this.modalChanged(kind, entry.getState())) {
      const discard = await this.confirmDialog.confirmDiscardChanges(entry.label);
      if (!discard) return;
    }
    delete this.modalSnapshots[kind];
    entry.close();
  }

  // Company Actions (Non-Super Admin Directory)
  protected openEditCompany(c: CompanyRow): void {
    this.editingCompanyId.set(c.id);
    this.companyForm = {
      name: c.name,
      code: c.code,
      proprietor: c.proprietor,
      brandName: c.brandName || c.name,
      contactEmail: c.contactEmail || '',
      contactNumber: c.contactNumber || '',
      addressLine1: c.addressLine1 || '',
      addressLine2: c.addressLine2 || '',
      timeZone: c.timeZone || defaultTimeZone(),
      registrationNumber: c.registrationNumber || '',
    };
    this.modalSnapshots['company'] = formKey(this.companyForm);
    this.showCompanyModal.set(true);
  }

  protected saveCompany(): void {
    if (!this.companyForm.name?.trim() || !this.companyForm.code?.trim()) {
      this.toast.show('Please provide company name and code', 'danger');
      return;
    }
    const body = {
      companyName: this.companyForm.name.trim(),
      tradeLicense: this.companyForm.proprietor?.trim() || '',
      trn: this.companyForm.registrationNumber?.trim() || '',
      industry: '',
      foundedYear: 2024,
      website: '',
      address: this.companyForm.addressLine1?.trim() || '',
      city: '',
      country: '',
      phone: this.companyForm.contactNumber?.trim() || '',
      hrEmail: this.companyForm.contactEmail?.trim() || '',
      timeZone: this.companyForm.timeZone || defaultTimeZone(),
      payrollCurrency: this.profileForm.payrollCurrency || this.currencyService.currencyCode() || 'INR',
    };
    this.api.updateCompany(body).subscribe({
      next: () => {
        this.toast.show('Company settings saved successfully');
        this.loadBackendData();
        delete this.modalSnapshots['company'];
        this.showCompanyModal.set(false);
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to update company settings'), 'danger');
      },
    });
  }

  protected async deleteCompany(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Remove Company Entry',
      message: 'Are you sure you want to delete this company entry?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;
    this.api.deleteCompany(id).subscribe({
      next: () => {
        this.toast.show('Company entry removed');
        this.loadBackendData();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to delete company'), 'danger');
      },
    });
  }

  // Department Actions
  protected openEditDepartment(d: DepartmentRow): void {
    this.editingDeptId.set(d.id);
    this.deptForm = { name: d.name, code: d.code, description: d.description || '' };
    this.modalSnapshots['dept'] = formKey(this.deptForm);
    this.showDeptModal.set(true);
  }

  protected saveDepartment(): void {
    const name = (this.deptForm.name || '').trim();
    if (!name) {
      this.toast.show('Please enter department name', 'danger');
      return;
    }
    const code = (this.deptForm.code || name.slice(0, 3)).trim().toUpperCase();
    const description = this.deptForm.description?.trim() || null;

    const editId = this.editingDeptId();
    if (editId && !editId.startsWith('d-')) {
      this.api.updateDepartment(editId, { name, code, description, isActive: true }).subscribe({
        next: () => {
          this.toast.show('Department updated successfully');
          this.loadBackendData();
          delete this.modalSnapshots['dept'];
          this.showDeptModal.set(false);
        },
        error: (err) => {
          this.toast.show(extractApiError(err, 'Failed to update department'), 'danger');
        },
      });
    } else {
      this.api.createDepartment({ name, code, description, isActive: true }).subscribe({
        next: () => {
          this.toast.show('Department created successfully');
          this.loadBackendData();
          delete this.modalSnapshots['dept'];
          this.showDeptModal.set(false);
        },
        error: (err) => {
          this.toast.show(extractApiError(err, 'Failed to create department'), 'danger');
        },
      });
    }
  }

  protected async deleteDepartment(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Department',
      message: 'Are you sure you want to delete this department?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;
    if (id.startsWith('d-')) {
      this.departments.update((list) => list.filter((d) => d.id !== id));
      this.toast.show('Department removed');
      return;
    }
    this.api.deleteDepartment(id).subscribe({
      next: () => {
        this.toast.show('Department deleted successfully');
        this.loadBackendData();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to delete department'), 'danger');
      },
    });
  }

  // Branch Actions
  protected openEditBranch(b: BranchDto): void {
    this.openBranch(b);
  }

  private openBranch(b: BranchDto | null): void {
    this.editingBranch.set(b);
    this.branchForm = b
      ? { name: b.name, managerName: b.managerName, location: b.location, country: b.country ?? '', countryCode: b.countryCode ?? '', state: b.state ?? '', stateCode: b.stateCode ?? '', city: b.city ?? '' }
      : { name: '', managerName: '', location: '', ...NEW_LOCATION };
    this.modalSnapshots['branch'] = formKey(this.branchForm);
    this.showBranchModal.set(true);
  }

  protected patchBranchLocation(location: LocationValue): void {
    this.branchForm = { ...this.branchForm, ...location };
  }

  protected saveBranch(): void {
    const form = this.branchForm;
    const name = form.name.trim();
    const managerName = form.managerName.trim();
    const location = form.location.trim();
    if (!name || !managerName || !location) {
      this.toast.show('Please enter the branch name, manager and address.', 'danger');
      return;
    }
    const editing = this.editingBranch();
    const body = { ...form, name, managerName, location, employeeCount: editing?.employeeCount ?? 0 };
    this.savingBranch.set(true);
    (editing ? this.api.updateBranch(editing.id, body) : this.api.createBranch(body)).subscribe({
      next: () => {
        this.savingBranch.set(false);
        this.toast.show(editing ? 'Branch updated successfully' : 'Branch created successfully');
        this.branchPage.reload();
        delete this.modalSnapshots['branch'];
        this.showBranchModal.set(false);
      },
      error: (err) => {
        this.savingBranch.set(false);
        this.toast.show(extractApiError(err, 'Failed to save branch'), 'danger');
      },
    });
  }

  // Designation Actions
  protected openEditDesignation(ds: DesignationRow): void {
    this.editingDesigId.set(ds.id);
    this.desigForm = {
      name: ds.name,
      department: ds.department || '',
      description: ds.description || '',
    };
    this.modalSnapshots['desig'] = formKey(this.desigForm);
    this.showDesigModal.set(true);
  }

  protected saveDesignation(): void {
    const name = (this.desigForm.name || '').trim();
    if (!name) {
      this.toast.show('Please enter a valid designation name.', 'danger');
      return;
    }
    if (name.length > 80) {
      this.toast.show('Designation name must be 80 characters or fewer.', 'warning');
      return;
    }
    const description = this.desigForm.description?.trim() || null;
    if (description && description.length > 250) {
      this.toast.show('Description must be 250 characters or fewer.', 'warning');
      return;
    }

    const grade = '';
    const dept = this.departments().find((d) => d.name === this.desigForm.department);
    const departmentId = dept?.id && !dept.id.startsWith('d-') ? dept.id : null;

    const editId = this.editingDesigId();
    const req$ = editId && !editId.startsWith('ds-')
      ? this.api.updateDesignation(editId, { name, grade, departmentId, description })
      : this.api.createDesignation({ name, grade, departmentId, description });

    req$.subscribe({
      next: () => {
        this.toast.show(editId && !editId.startsWith('ds-') ? 'Designation updated successfully' : 'Designation created successfully');
        this.loadBackendData();
        delete this.modalSnapshots['desig'];
        this.showDesigModal.set(false);
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to save designation'), 'danger');
      },
    });
  }

  protected async deleteDesignation(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Designation',
      message: 'Are you sure you want to delete this designation?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;
    if (id.startsWith('ds-')) {
      this.toast.show('Designation removed');
      return;
    }
    this.api.deleteDesignation(id).subscribe({
      next: () => {
        this.toast.show('Designation removed');
        this.loadBackendData();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to delete designation'), 'danger');
      },
    });
  }

  // Holiday Actions
  protected onHolidayRangeChange(range: DateRangeValue): void {
    this.holidayForm.date = range.fromDate;
    this.holidayForm.endDate = range.toDate;
  }

  protected openEditHoliday(h: HolidayRow): void {
    this.editingHolidayId.set(h.id);
    this.holidayForm = {
      name: h.name,
      date: h.date,
      endDate: h.endDate || h.date,
      description: h.description || '',
    };
    this.modalSnapshots['holiday'] = formKey(this.holidayForm);
    this.showHolidayModal.set(true);
  }

  protected saveHoliday(): void {
    const name = (this.holidayForm.name || '').trim();
    if (!name || !this.holidayForm.date) {
      this.toast.show('Please enter holiday name and date', 'danger');
      return;
    }
    const endDate = this.holidayForm.endDate && this.holidayForm.endDate >= this.holidayForm.date
      ? this.holidayForm.endDate
      : this.holidayForm.date;
    const body = {
      name,
      date: this.holidayForm.date,
      endDate: endDate > this.holidayForm.date ? endDate : null,
      description: this.holidayForm.description?.trim() || null,
    };

    const editId = this.editingHolidayId();
    const req$ = editId && !editId.startsWith('h-')
      ? this.api.updateHoliday(editId, body)
      : this.api.createHoliday(body);

    req$.subscribe({
      next: () => {
        this.toast.show(editId && !editId.startsWith('h-') ? 'Holiday updated successfully' : 'Holiday created successfully');
        this.loadBackendData();
        delete this.modalSnapshots['holiday'];
        this.showHolidayModal.set(false);
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to save holiday'), 'danger');
      },
    });
  }

  protected async deleteHoliday(id: string): Promise<void> {
    const ok = await this.confirmDialog.confirm({
      title: 'Delete Holiday',
      message: 'Are you sure you want to delete this holiday?',
      confirmText: 'Delete',
      tone: 'danger',
    });
    if (!ok) return;
    if (id.startsWith('h-')) {
      this.holidays.update((list) => list.filter((h) => h.id !== id));
      this.toast.show('Holiday removed');
      return;
    }
    this.api.deleteHoliday(id).subscribe({
      next: () => {
        this.toast.show('Holiday removed');
        this.loadBackendData();
      },
      error: (err) => {
        this.toast.show(extractApiError(err, 'Failed to delete holiday'), 'danger');
      },
    });
  }

  private loadBackendData(): void {
    if (!this.isSuperAdmin()) {
      this.api.company().subscribe({
        next: (comp) => {
          if (comp) {
            this.companies.set([
              {
                id: 'curr-1',
                srNo: 1,
                companyLogo: '',
                name: comp.companyName || this.session.user()?.companyName || 'My Company',
                code: this.session.user()?.companyCode || 'COMP',
                brandName: comp.companyName,
                proprietor: comp.tradeLicense || 'Admin',
                contactEmail: comp.hrEmail || '',
                contactNumber: comp.phone || '',
                addressLine1: comp.address ? `${comp.address}, ${comp.city}` : '',
                timeZone: defaultTimeZone(),
                registrationNumber: comp.trn || comp.tradeLicense || '',
              },
            ]);
          } else {
            this.companies.set([]);
          }
        },
        error: () => { },
      });
    }

    this.api.departments().subscribe({
      next: (list) => {
        this.departments.set((list || []).map((d, i) => this.toDepartmentRow(d, i)));
      },
      error: () => { },
    });

    this.departmentPage.reload();
    this.designationPage.reload();

    this.api.holidays().subscribe({
      next: (list) => {
        this.holidays.set(
          (list || []).map((h, i) => ({
            id: h.id,
            srNo: i + 1,
            name: h.name,
            date: h.date,
            endDate: h.endDate || null,
            dayLabel: h.dayLabel,
            description: h.description,
            icon: h.icon,
          }))
        );
      },
      error: () => { },
    });
  }
}
