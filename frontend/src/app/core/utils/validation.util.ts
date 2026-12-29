/** Letters of any language with their vowel signs and joiners, as the server allows (PersonName.cs). */
const PERSON_NAME_REGEX = /^\p{L}[\p{L}\p{M}\u200C\u200D\s'\u2019.-]*$/u;
const EMAIL_REGEX = /^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/;

export function validatePersonName(
  value: string | null | undefined,
  label: string,
  required = true,
  maxLength = 80
): string | null {
  const trimmed = (value ?? '').trim();
  if (!trimmed) {
    return required ? `${label} is required.` : null;
  }
  if (trimmed.length > maxLength) {
    return `${label} must be ${maxLength} characters or fewer.`;
  }
  if (!PERSON_NAME_REGEX.test(trimmed)) {
    return `${label} can only contain letters, spaces, apostrophes, periods, or hyphens (no numbers or special symbols).`;
  }
  return null;
}

/** The same word may not be used twice in the first, middle and last name. */
export function sameNameError(first?: string | null, middle?: string | null, last?: string | null): string | null {
  const words = [first, middle, last].map((w) => (w ?? '').trim().replace(/\s+/g, ' ').normalize('NFC').toLowerCase()).filter(Boolean);
  return new Set(words).size < words.length ? 'First, middle and last name cannot be the same word.' : null;
}

/** Phone numbers from any country: 7 to 15 digits, with an optional + and country code. */
export function isValidPhone(value: string | null | undefined): boolean {
  return /^(?:\+\d{8,15}|\d{7,15})$/.test((value ?? '').trim().replace(/[\s-]/g, ''));
}

export function isValidEmail(value: string | null | undefined): boolean {
  return EMAIL_REGEX.test((value ?? '').trim());
}

export function extractApiError(err: any, fallback = 'Operation failed. Please check your entries and try again.'): string {
  const body = err?.error;
  if (typeof body === 'string' && body.trim()) {
    return body.trim();
  }

  const direct = body?.message || body?.Message || body?.title || body?.Title || err?.message;
  if (body?.errors && typeof body.errors === 'object') {
    const messages: string[] = [];
    for (const key of Object.keys(body.errors)) {
      const val = body.errors[key];
      if (Array.isArray(val)) {
        for (const item of val) {
          if (typeof item === 'string' && item.trim()) {
            messages.push(item.trim());
          }
        }
      } else if (typeof val === 'string' && val.trim()) {
        messages.push(val.trim());
      }
    }
    if (messages.length > 0) {
      return messages.join(' ');
    }
  }

  if (typeof direct === 'string' && direct.trim() && !direct.startsWith('Http failure response')) {
    return direct.trim();
  }

  return fallback;
}

/**
 * Prevents accidental backdrop-close when the user selects text inside a modal
 * and releases the mouse button outside the dialog box.
 */
export class ModalBackdropTracker {
  private pointerDownOnOverlay = false;

  onPointerDown(event: MouseEvent): void {
    this.pointerDownOnOverlay = event.target === event.currentTarget;
  }

  shouldCloseOnClick(event: MouseEvent): boolean {
    const isOverlayClick = this.pointerDownOnOverlay && event.target === event.currentTarget;
    this.pointerDownOnOverlay = false;
    return isOverlayClick;
  }
}
