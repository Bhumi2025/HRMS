import { Injectable, signal } from '@angular/core';

export type ThemeMode = 'light' | 'dark';

const THEME_KEY = 'hrmsTheme';

/**
 * Portal-wide Light/Dark theme controller using circular View Transitions
 * paired with a subtle sunburst (to-light) or moonlight (to-dark) ray reveal.
 */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly _mode = signal<ThemeMode>(this.readStoredTheme());

  readonly mode = this._mode.asReadonly();
  readonly isDark = () => this._mode() === 'dark';

  toggle(event?: MouseEvent): void {
    this.set(this._mode() === 'dark' ? 'light' : 'dark', event);
  }

  set(mode: ThemeMode, event?: MouseEvent): void {
    if (this._mode() === mode) return;

    const root = document.documentElement;
    const { x, y } = this.resolveOrigin(event);
    root.style.setProperty('--tx', `${x}px`);
    root.style.setProperty('--ty', `${y}px`);

    const prefersReducedMotion =
      typeof window !== 'undefined' &&
      window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;

    const doc = document as Document & {
      startViewTransition?: (cb: () => void) => { ready: Promise<void>; finished: Promise<void> };
    };

    const applyThemeDom = () => {
      root.setAttribute('data-theme', mode);
      localStorage.setItem(THEME_KEY, mode);
      this._mode.set(mode);
    };

    if (!prefersReducedMotion && typeof doc.startViewTransition === 'function') {
      this.spawnCelestialRays(mode, x, y);
      const endRadius = Math.hypot(
        Math.max(x, window.innerWidth - x),
        Math.max(y, window.innerHeight - y),
      );

      const transition = doc.startViewTransition(applyThemeDom);
      transition.ready
        .then(() => {
          document.documentElement.animate(
            {
              clipPath: [
                `circle(0px at ${x}px ${y}px)`,
                `circle(${endRadius}px at ${x}px ${y}px)`,
              ],
            },
            {
              duration: 560,
              easing: 'cubic-bezier(0.22, 1, 0.36, 1)',
              pseudoElement: '::view-transition-new(root)',
            },
          );
        })
        .catch(() => {
          /* View transition skipped if aborted mid-frame */
        });
      return;
    }

    root.classList.add('theme-transitioning');
    applyThemeDom();
    if (!prefersReducedMotion) {
      this.spawnCelestialRays(mode, x, y);
    }
    setTimeout(() => root.classList.remove('theme-transitioning'), 340);
  }

  private resolveOrigin(event?: MouseEvent): { x: number; y: number } {
    if (event) {
      const target = (event.currentTarget as HTMLElement | null) ?? (event.target as HTMLElement | null);
      if (target && typeof target.getBoundingClientRect === 'function') {
        const rect = target.getBoundingClientRect();
        if (rect.width > 0 && rect.height > 0) {
          return { x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 };
        }
      }
      if (event.clientX > 0 || event.clientY > 0) {
        return { x: event.clientX, y: event.clientY };
      }
    }
    return {
      x: typeof window !== 'undefined' ? window.innerWidth - 110 : 800,
      y: 28,
    };
  }

  private spawnCelestialRays(mode: ThemeMode, x: number, y: number): void {
    if (typeof document === 'undefined') return;
    const existing = document.querySelectorAll('.theme-celestial-burst');
    existing.forEach((el) => el.remove());

    const burst = document.createElement('div');
    burst.className = `theme-celestial-burst ${mode === 'light' ? 'to-light' : 'to-dark'}`;
    burst.style.setProperty('--tx', `${x}px`);
    burst.style.setProperty('--ty', `${y}px`);
    document.body.appendChild(burst);
    setTimeout(() => burst.remove(), 950);
  }

  private readStoredTheme(): ThemeMode {
    if (typeof localStorage === 'undefined') return 'light';
    return (localStorage.getItem(THEME_KEY) as ThemeMode) ?? 'light';
  }
}
