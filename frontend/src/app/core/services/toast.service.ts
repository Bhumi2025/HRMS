import { Injectable, signal } from '@angular/core';
import { Toast, ToastType } from '../models';
import { markAfterFailedCheck } from '../utils/required-fields.util';

/** Global toast notifications — replaces the original `showToast()` helper. */
@Injectable({ providedIn: 'root' })
export class ToastService {
  private readonly _toasts = signal<Toast[]>([]);
  readonly toasts = this._toasts.asReadonly();

  private seq = 0;
  private readonly timers = new Map<number, ReturnType<typeof setTimeout>>();

  show(message: string, type: ToastType = 'success'): void {
    // The same message again only stays a little longer, so repeated clicks do not fill the screen.
    const same = this._toasts().find((t) => t.message === message && t.type === type);
    const id = same?.id ?? ++this.seq;
    if (!same) this._toasts.update((list) => [...list, { id, message, type }]);
    clearTimeout(this.timers.get(id));
    this.timers.set(id, setTimeout(() => this.dismiss(id), 3000));

    if (type === 'danger' || type === 'warning') markAfterFailedCheck();
  }

  dismiss(id: number): void {
    clearTimeout(this.timers.get(id));
    this.timers.delete(id);
    this._toasts.update((list) => list.filter((t) => t.id !== id));
  }
}
