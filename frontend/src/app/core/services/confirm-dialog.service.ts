import { Injectable, signal } from '@angular/core';

export type ConfirmTone = 'primary' | 'warning' | 'danger';

export interface ConfirmDialogOptions {
  title: string;
  message: string;
  confirmText?: string;
  cancelText?: string;
  tone?: ConfirmTone;
}

export interface ConfirmDialogState extends Required<ConfirmDialogOptions> {
  resolve: (confirmed: boolean) => void;
}

@Injectable({ providedIn: 'root' })
export class ConfirmDialogService {
  readonly state = signal<ConfirmDialogState | null>(null);
  private pendingPromise: Promise<boolean> | null = null;

  confirm(options: ConfirmDialogOptions): Promise<boolean> {
    // If a confirmation dialog is already open, reuse its pending promise rather than stacking overlays.
    const existing = this.state();
    if (existing && this.pendingPromise) {
      return this.pendingPromise;
    }

    this.pendingPromise = new Promise<boolean>((resolve) => {
      this.state.set({
        title: options.title,
        message: options.message,
        confirmText: options.confirmText ?? 'Confirm',
        cancelText: options.cancelText ?? 'Cancel',
        tone: options.tone ?? 'primary',
        resolve,
      });
    });

    return this.pendingPromise;
  }

  alert(options: { title: string; message: string; confirmText?: string; tone?: ConfirmTone }): Promise<boolean> {
    return this.confirm({
      title: options.title,
      message: options.message,
      confirmText: options.confirmText ?? 'OK',
      cancelText: '',
      tone: options.tone ?? 'warning',
    });
  }

  confirmDiscardChanges(entityLabel?: string): Promise<boolean> {
    const scope = entityLabel ? ` in ${entityLabel}` : '';
    return this.confirm({
      title: 'Unsaved Changes',
      message: `You have unsaved changes${scope}. Are you sure you want to close without saving?`,
      confirmText: 'Discard Changes',
      cancelText: 'Keep Editing',
      tone: 'warning',
    });
  }

  close(confirmed: boolean): void {
    const current = this.state();
    this.state.set(null);
    this.pendingPromise = null;
    current?.resolve(confirmed);
  }
}
