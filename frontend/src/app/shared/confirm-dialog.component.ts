import { Component, HostListener, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ConfirmDialogService } from '../core/services/confirm-dialog.service';

@Component({
  selector: 'app-confirm-dialog',
  standalone: true,
  imports: [CommonModule],
  template: `
    @if (dialog.state(); as s) {
      <div
        class="confirm-overlay"
        role="dialog"
        aria-modal="true"
        [attr.aria-labelledby]="'confirm-dialog-title'"
        (click)="dialog.close(false)">
        <div class="confirm-card" (click)="$event.stopPropagation()">
          <div class="confirm-header">
            <div class="confirm-icon" [class]="'tone-' + s.tone">
              @if (s.tone === 'danger') { ! } @else if (s.tone === 'warning') { ! } @else { ? }
            </div>
            <div class="confirm-title-wrap">
              <h3 id="confirm-dialog-title">{{ s.title }}</h3>
            </div>
          </div>
          <p class="confirm-message">{{ s.message }}</p>
          <div class="confirm-actions">
            @if (s.cancelText) {
              <button type="button" class="btn btn-secondary" (click)="dialog.close(false)">
                {{ s.cancelText }}
              </button>
            }
            <button
              type="button"
              class="btn"
              [class.btn-danger]="s.tone === 'danger'"
              [class.btn-warning]="s.tone === 'warning'"
              [class.btn-primary]="s.tone === 'primary'"
              (click)="dialog.close(true)">
              {{ s.confirmText }}
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .confirm-overlay {
        position: fixed;
        inset: 0;
        background: rgba(15, 23, 42, 0.55);
        backdrop-filter: blur(2px);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 16px;
        z-index: 12000;
      }

      .confirm-card {
        width: 100%;
        max-width: 440px;
        background: var(--card, #ffffff);
        color: var(--text, #0f172a);
        border: 1px solid var(--border, #e2e8f0);
        border-radius: 14px;
        box-shadow: 0 20px 50px rgba(15, 23, 42, 0.22);
        padding: 22px 24px;
        animation: confirmPop 120ms ease-out;
      }

      @keyframes confirmPop {
        from {
          opacity: 0;
          transform: scale(0.96);
        }
        to {
          opacity: 1;
          transform: scale(1);
        }
      }

      .confirm-header {
        display: flex;
        align-items: center;
        gap: 12px;
        margin-bottom: 10px;
      }

      .confirm-icon {
        width: 34px;
        height: 34px;
        border-radius: 999px;
        display: flex;
        align-items: center;
        justify-content: center;
        font-weight: 800;
        font-size: 16px;
        flex-shrink: 0;
      }

      .confirm-icon.tone-warning {
        background: var(--warning-soft);
        color: var(--warning-text);
      }

      .confirm-icon.tone-danger {
        background: var(--danger-soft);
        color: var(--danger-text);
      }

      .confirm-icon.tone-primary {
        background: var(--p-blue-soft);
        color: var(--info-text);
      }

      .confirm-title-wrap h3 {
        margin: 0;
        font-size: 17px;
        font-weight: 700;
      }

      .confirm-message {
        margin: 0 0 20px 0;
        color: var(--muted, #475569);
        font-size: 14px;
        line-height: 1.55;
        white-space: pre-line;
      }

      .confirm-actions {
        display: flex;
        justify-content: flex-end;
        gap: 10px;
      }

      .btn-warning {
        background: #d97706;
        color: #ffffff;
        border: 1px solid #b45309;
      }

      .btn-warning:hover {
        background: #b45309;
      }

      .btn-danger {
        background: #dc2626;
        color: #ffffff;
        border: 1px solid #b91c1c;
      }

      .btn-danger:hover {
        background: #b91c1c;
      }
    `,
  ],
})
export class ConfirmDialogComponent {
  readonly dialog = inject(ConfirmDialogService);

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.dialog.state()) {
      this.dialog.close(false);
    }
  }
}
