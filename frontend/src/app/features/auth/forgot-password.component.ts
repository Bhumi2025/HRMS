import { CommonModule } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api/api.service';
import { IconDirective } from '../../core/icons/icon.directive';
import { ToastService } from '../../core/services/toast.service';
import { extractApiError } from '../../core/utils/validation.util';

/** Forgot-password screen — ported from forgot-password.html. */
@Component({
  selector: 'app-forgot-password',
  imports: [CommonModule, FormsModule, RouterLink, IconDirective],
  template: `
    <div class="auth-forgot">
      <div class="card">
        <div [style.display]="sent() ? 'none' : 'block'">
          <div class="icon-wrap" [appIcon]="'key'"></div>
          <h1>Forgot Password?</h1>
          <p>No worries! Enter your email and we'll send you a reset link.</p>
          <label for="fpEmail">Email Address</label>
          <div class="iw">
            <span [appIcon]="'mail'"></span>
            <input id="fpEmail" required type="email" autocomplete="email" placeholder="you@company.com" [(ngModel)]="email" (keyup.enter)="sendReset()" />
          </div>
          <label for="fpCompany">Company Code (optional)</label>
          <div class="iw">
            <span [appIcon]="'building'"></span>
            <input id="fpCompany" type="text" placeholder="Needed if you belong to more than one company" [(ngModel)]="companyCode" (keyup.enter)="sendReset()" />
          </div>
          <button class="btn" [disabled]="sending()" (click)="sendReset()">{{ sending() ? 'Sending...' : 'Send Reset Link' }}</button>
          <a routerLink="/login" class="back">← Back to Sign In</a>
        </div>

        <div class="success-state" [class.show]="sent()">
          <div
            class="icon-wrap"
            [appIcon]="'inbox'"
            style="background: linear-gradient(135deg, rgba(16,185,129,.12), rgba(5,150,105,.12))"
          ></div>
          <h1>Check Your Email</h1>
          <p>
            If <strong>{{ email() }}</strong> has an account, a reset link is on its way. It works once and expires
            in 1 hour. If nothing arrives, check your spam folder or contact HR.
          </p>
          <button class="btn" (click)="backToSignIn()">Back to Sign In</button>
          <br />
          <a class="back" (click)="sendReset(true)">Didn't receive it? Resend</a>
        </div>
      </div>
    </div>
  `,
})
export class ForgotPasswordComponent {
  private readonly router = inject(Router);
  private readonly toast = inject(ToastService);
  private readonly api = inject(ApiService);

  protected readonly email = signal('');
  protected readonly companyCode = signal('');
  protected readonly sent = signal(false);
  protected readonly sending = signal(false);

  protected sendReset(again = false): void {
    const email = this.email().trim();
    if (!/^\S+@\S+\.\S+$/.test(email)) {
      this.toast.show('Please enter a valid email address.', 'danger');
      return;
    }
    if (this.sending()) return;
    this.sending.set(true);
    this.api.forgotPassword(email, this.companyCode().trim()).subscribe({
      next: () => {
        this.sending.set(false);
        this.sent.set(true);
        if (again) this.toast.show('Request sent again.');
      },
      error: (err) => {
        this.sending.set(false);
        this.toast.show(extractApiError(err, 'Could not send the request. Please try again.'), 'danger');
      },
    });
  }

  protected backToSignIn(): void {
    void this.router.navigateByUrl('/login');
  }
}
