import { CommonModule } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { validatePasswordStrength } from '../../core/utils/password-validation';
import { ApiService } from '../../core/api/api.service';
import { ActivationInfo } from '../../core/api/api.models';
import { IconDirective } from '../../core/icons/icon.directive';
import { SessionService } from '../../core/services/session.service';
import { ToastService } from '../../core/services/toast.service';

/**
 * Company admin account activation. Reached from the invitation email link
 * (/activate?token=…), it validates the one-time token and lets the admin set a
 * password, then signs them straight into their company's portal.
 */
@Component({
  selector: 'app-activate',
  imports: [CommonModule, FormsModule, RouterLink, IconDirective],
  styles: [
    `
      .iw-eye {
        position: relative;
      }
      .iw-eye input {
        padding-right: 40px;
      }
      .act-eye {
        position: absolute;
        right: 12px;
        top: 50%;
        transform: translateY(-50%);
        background: none;
        border: none;
        color: #94a3b8;
        cursor: pointer;
        padding: 4px;
        display: flex;
        align-items: center;
        justify-content: center;
      }
      .act-eye span {
        position: static;
        transform: none;
        left: auto;
        top: auto;
        color: inherit;
      }
      .act-eye:hover {
        color: var(--p);
      }
    `,
  ],
  template: `
    <div class="auth-forgot">
      <div class="card">
        @if (loading()) {
          <div class="icon-wrap" [appIcon]="'lock'"></div>
          <h1>Checking your link…</h1>
          <p>Please wait while we validate your activation link.</p>
        } @else if (info(); as i) {
          @if (!i.valid) {
            <div class="icon-wrap" [appIcon]="'x'" style="background: rgba(239,68,68,.1); color: var(--danger)"></div>
            <h1>Link Unavailable</h1>
            <p>{{ i.reason || 'This activation link is not valid.' }}</p>
            <a routerLink="/login" class="back">← Back to Sign In</a>
          } @else {
            <div class="icon-wrap" [appIcon]="'key'"></div>
            <h1>Activate Your Account</h1>
            <p>
              Set a password for <strong>{{ i.adminEmail }}</strong> to activate
              <strong>{{ i.companyName }}</strong>.
            </p>

            <label>New Password</label>
            <div class="iw iw-eye">
              <span [appIcon]="'lock'"></span>
              <input
                required
                [type]="showNewPassword() ? 'text' : 'password'"
                placeholder="At least 8 characters"
                [(ngModel)]="newPassword"
                autocomplete="new-password"
              />
              <button
                type="button"
                class="act-eye"
                (click)="showNewPassword.set(!showNewPassword())"
                [attr.aria-label]="showNewPassword() ? 'Hide password' : 'Show password'"
                [title]="showNewPassword() ? 'Hide password' : 'Show password'"
              >
                <span [appIcon]="showNewPassword() ? 'eye' : 'eye_off'"></span>
              </button>
            </div>

            <label>Confirm Password</label>
            <div class="iw iw-eye">
              <span [appIcon]="'lock'"></span>
              <input
                required
                [type]="showConfirmPassword() ? 'text' : 'password'"
                placeholder="Re-enter your password"
                [(ngModel)]="confirmPassword"
                autocomplete="new-password"
              />
              <button
                type="button"
                class="act-eye"
                (click)="showConfirmPassword.set(!showConfirmPassword())"
                [attr.aria-label]="showConfirmPassword() ? 'Hide confirm password' : 'Show confirm password'"
                [title]="showConfirmPassword() ? 'Hide confirm password' : 'Show confirm password'"
              >
                <span [appIcon]="showConfirmPassword() ? 'eye' : 'eye_off'"></span>
              </button>
            </div>

            <button class="btn" [disabled]="submitting()" (click)="submit()">
              {{ submitting() ? 'Activating…' : 'Set Password & Sign In' }}
            </button>
            <a routerLink="/login" class="back">← Back to Sign In</a>
          }
        }
      </div>
    </div>
  `,
})
export class ActivateComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(ApiService);
  private readonly session = inject(SessionService);
  private readonly toast = inject(ToastService);

  protected readonly loading = signal(true);
  protected readonly info = signal<ActivationInfo | null>(null);
  protected readonly submitting = signal(false);
  protected readonly showNewPassword = signal(false);
  protected readonly showConfirmPassword = signal(false);

  protected newPassword = '';
  protected confirmPassword = '';

  private token = '';

  ngOnInit(): void {
    this.token = this.route.snapshot.queryParamMap.get('token') ?? '';

    if (!this.token) {
      this.info.set({ valid: false, reason: 'This activation link is missing its token.' });
      this.loading.set(false);
      return;
    }

    this.api.validateActivation(this.token).subscribe({
      next: (info) => {
        this.info.set(info);
        this.loading.set(false);
      },
      error: () => {
        this.info.set({ valid: false, reason: 'We could not validate this activation link.' });
        this.loading.set(false);
      },
    });
  }

  protected submit(): void {
    if (this.submitting()) return;

    const strength = validatePasswordStrength(this.newPassword);
    if (!strength.valid) {
      this.toast.show(strength.error!, 'warning');
      return;
    }

    if (this.newPassword !== this.confirmPassword) {
      this.toast.show('Passwords do not match.', 'warning');
      return;
    }

    this.submitting.set(true);
    this.api.activateAccount(this.token, this.newPassword).subscribe({
      next: (response) => {
        const landing = this.session.setSession(response.accessToken, response.user);
        this.toast.show('Account activated. Welcome!', 'success');
        void this.router.navigateByUrl(landing);
      },
      error: (error) => {
        this.submitting.set(false);
        this.toast.show(error?.error?.title ?? 'Activation failed. Please try again.', 'danger');
      },
    });
  }
}
