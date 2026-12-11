export interface DropdownCoords {
  dropUp: boolean;
  top: string | null;
  bottom: string | null;
  left: number;
  width: number;
  maxHeight: number;
}

export interface DropdownPositionOptions {
  minWidth?: number;
  maxHeight?: number;
}

/**
 * Computes viewport-relative coordinates for a fixed-position dropdown menu,
 * always opening downward below the trigger element with a bounded scrollable height.
 */
export function computeDropdownCoords(
  anchor: HTMLElement,
  opts?: DropdownPositionOptions,
): DropdownCoords {
  const rect = anchor.getBoundingClientRect();
  const spaceBelow = Math.max(0, window.innerHeight - rect.bottom - 10);
  const cap = opts?.maxHeight ?? 230;
  const minW = opts?.minWidth ?? 90;

  const width = Math.max(minW, Math.round(rect.width));
  const left = Math.max(8, Math.min(Math.round(rect.left), window.innerWidth - width - 8));

  const maxHeight = Math.max(84, Math.min(cap, Math.floor(spaceBelow)));
  const topPx = Math.max(8, Math.round(rect.bottom + 4));

  return {
    dropUp: false,
    top: `${topPx}px`,
    bottom: null,
    left,
    width,
    maxHeight,
  };
}

export const DROPDOWN_OPEN_EVENT = 'hrms-dropdown-open';

/** Notifies sibling dropdowns to close and scrolls the active item cleanly into view. */
export function activateOpenedDropdownMenu(menu: HTMLElement | undefined): void {
  if (!menu || typeof document === 'undefined') return;
  document.dispatchEvent(new CustomEvent(DROPDOWN_OPEN_EVENT, { detail: menu }));
  requestAnimationFrame(() => {
    const active = menu.querySelector('.csel-active') as HTMLElement | null;
    if (active) {
      active.scrollIntoView({ block: 'nearest' });
    }
    const mRect = menu.getBoundingClientRect();
    if (mRect.width > 0 && mRect.right > window.innerWidth - 8) {
      const clampedLeft = Math.max(8, Math.round(window.innerWidth - mRect.width - 8));
      menu.style.left = `${clampedLeft}px`;
    }
  });
}

/**
 * Moves a dropdown menu element to document.body while open so ancestor
 * transform/overflow/z-index containers never clip or offset fixed coordinates,
 * and returns it safely to its host container when closed.
 */
export function attachMenuToBody(menu: HTMLElement | undefined): void {
  if (!menu || typeof document === 'undefined') return;
  if (menu.parentElement !== document.body) {
    document.body.appendChild(menu);
  }
}

export function restoreMenuToHost(menu: HTMLElement | undefined, hostWrap: HTMLElement | undefined): void {
  if (!menu || typeof document === 'undefined') return;
  if (hostWrap && hostWrap.isConnected) {
    if (menu.parentElement !== hostWrap) {
      hostWrap.appendChild(menu);
    }
  } else if (menu.parentElement === document.body) {
    menu.remove();
  }
}
