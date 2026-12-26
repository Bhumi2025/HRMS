import { Injectable, signal } from '@angular/core';

/** Remembers that something on the current page failed to load, so the page can say so instead of showing zeros. */
@Injectable({ providedIn: 'root' })
export class LoadStatusService {
  private readonly _failed = signal(false);
  readonly failed = this._failed.asReadonly();

  markFailed(): void {
    this._failed.set(true);
  }

  clear(): void {
    this._failed.set(false);
  }
}
