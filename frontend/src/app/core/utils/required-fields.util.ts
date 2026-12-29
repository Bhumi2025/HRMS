/**
 * Shows which required fields are empty, for every form in the app.
 * A field is required when its label has a "*" or the box has the `required` attribute.
 */
const CONTROLS =
  'input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=file]), select, textarea, app-select, app-key-select, app-key-group-select';
const marked = new Map<HTMLElement, HTMLElement | null>();
let lastAction: { target: Element; at: number } | null = null;

function isEmpty(control: HTMLElement): boolean {
  if (control.tagName.startsWith('APP-')) return control.classList.contains('csel-empty');
  const { value, type, min } = control as HTMLInputElement;
  if (!value.trim()) return true;
  return type === 'number' && Number(min) > 0 && Number(value) === 0;
}

function isUsable(control: HTMLElement): boolean {
  return control.getClientRects().length > 0 && !(control as HTMLInputElement).disabled && !control.querySelector('button:disabled');
}

function requiredControls(scope: Element): Map<HTMLElement, string> {
  const found = new Map<HTMLElement, string>();
  const add = (control: HTMLElement | null | undefined, label: Element | null | undefined) => {
    if (!control || found.has(control) || !isUsable(control)) return;
    const name = (label?.textContent ?? '').replace(/\*/g, '').replace(/^\s*\d+\.\s*/, '').replace(/\s+/g, ' ').trim();
    found.set(control, name);
  };
  scope.querySelectorAll('label').forEach((label) => {
    if (label.textContent?.includes('*')) add(label.parentElement?.querySelector<HTMLElement>(CONTROLS), label);
  });
  scope.querySelectorAll<HTMLElement>('input[required], select[required], textarea[required]').forEach((control) => {
    const byId = control.id ? scope.querySelector(`label[for="${control.id}"]`) : null;
    add(control, byId ?? control.closest('.form-group, .fg')?.querySelector('label') ?? (control.closest('.iw') ?? control).previousElementSibling);
  });
  return found;
}

function unmark(control: HTMLElement): void {
  marked.get(control)?.remove();
  marked.delete(control);
  control.classList.remove('required-empty');
  control.removeAttribute('aria-invalid');
}

/** Drops the red mark as soon as a field is filled in or leaves the page. */
function refreshMarks(): void {
  for (const control of [...marked.keys()]) {
    if (!control.isConnected || !isEmpty(control)) unmark(control);
  }
}

/** Marks every empty required field in the form around `target` in red. Returns how many there are. */
export function markEmptyRequired(target: Element): number {
  let scope: Element | null = target.closest('form, .modal');
  for (let el = scope ? null : target.parentElement; el && !scope; el = el.parentElement) {
    if (requiredControls(el).size > 0) scope = el;
  }
  if (!scope) return 0;

  const empty = [...requiredControls(scope)].filter(([control]) => isEmpty(control));
  for (const [control, name] of empty) {
    if (marked.has(control)) continue;
    const box = control.closest<HTMLElement>('.iw, .input-group') ?? control;
    // Some forms already write their own message under the field.
    const hasOwnMessage = !!box.parentElement?.querySelector('.field-error-msg');
    let message: HTMLElement | null = null;
    if (!hasOwnMessage) {
      message = document.createElement('div');
      message.className = 'required-msg';
      message.setAttribute('role', 'alert');
      message.textContent = `${name || 'This field'} is required.`;
      box.after(message);
    }
    marked.set(control, message);
    control.classList.add('required-empty');
    control.setAttribute('aria-invalid', 'true');
  }
  const first = empty[0]?.[0];
  (first?.tagName.startsWith('APP-') ? first.querySelector('button') : first)?.focus({ preventScroll: true });
  first?.scrollIntoView({ block: 'center' }); // keeps the label clear of the title bar
  return empty.length;
}

/** Called when a form check fails right after a click: waits for the page to draw, then marks the fields. */
export function markAfterFailedCheck(): void {
  const action = lastAction;
  if (!action || Date.now() - action.at > 300) return; // a late answer from the server is not a form check
  setTimeout(() => action.target.isConnected && markEmptyRequired(action.target), 60);
}

if (typeof document !== 'undefined') {
  const remember = (event: Event) => {
    if (event instanceof KeyboardEvent && event.key !== 'Enter') return;
    if (event.target instanceof Element) lastAction = { target: event.target, at: Date.now() };
  };
  document.addEventListener('click', remember, true);
  document.addEventListener('keydown', remember, true);
  for (const name of ['input', 'change', 'click']) {
    document.addEventListener(name, () => marked.size > 0 && setTimeout(refreshMarks, 60), true);
  }
}
