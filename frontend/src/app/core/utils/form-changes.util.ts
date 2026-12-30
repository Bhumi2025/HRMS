import { signal } from '@angular/core';

/** Text form of a form's values. Empty, null and missing are the same, and so are 5 and "5". */
export function formKey(value: unknown): string {
  return JSON.stringify(value, (_, v) => (v === null || v === undefined ? '' : typeof v === 'number' ? String(v) : typeof v === 'string' ? v.trim() : v));
}

/** Remembers the values a form was loaded with, so Save can stay disabled until one of them differs. */
export class SavedForm {
  private readonly saved = signal<string | null>(null);

  set(value: unknown): void {
    this.saved.set(formKey(value));
  }

  clear(): void {
    this.saved.set(null);
  }

  /** False until the form has loaded. */
  changed(value: unknown): boolean {
    const saved = this.saved();
    return saved !== null && formKey(value) !== saved;
  }
}
