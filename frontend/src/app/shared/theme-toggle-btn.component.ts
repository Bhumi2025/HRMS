import { CommonModule } from '@angular/common';
import { Component, inject } from '@angular/core';
import { ThemeService } from '../core/services/theme.service';

/**
 * Circular animated Sun/Moon theme switcher that triggers the radial
 * sunburst/moonbeam View Transition from its exact click coordinates.
 */
@Component({
  selector: 'app-theme-toggle',
  standalone: true,
  imports: [CommonModule],
  template: `
    <button
      type="button"
      class="celestial-toggle"
      [class.is-dark]="theme.isDark()"
      (click)="theme.toggle($event)"
      [attr.aria-label]="theme.isDark() ? 'Switch to Light Mode' : 'Switch to Dark Mode'"
      [attr.data-tooltip]="theme.isDark() ? 'Light Mode' : 'Dark Mode'"
    >
      <span class="celestial-halo" aria-hidden="true"></span>
      @if (!theme.isDark()) {
        <svg class="celestial-icon sun-icon" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="12" cy="12" r="4"></circle>
          <path d="M12 2v2"></path>
          <path d="M12 20v2"></path>
          <path d="m4.93 4.93 1.41 1.41"></path>
          <path d="m17.66 17.66 1.41 1.41"></path>
          <path d="M2 12h2"></path>
          <path d="M20 12h2"></path>
          <path d="m6.34 17.66-1.41 1.41"></path>
          <path d="m19.07 4.93-1.41 1.41"></path>
        </svg>
      } @else {
        <svg class="celestial-icon moon-icon" width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
          <path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"></path>
          <path d="M19 3v4" stroke-width="1.6"></path>
          <path d="M21 5h-4" stroke-width="1.6"></path>
        </svg>
      }
    </button>
  `,
  styles: [`
    .celestial-toggle {
      position: relative;
      width: 34px;
      height: 34px;
      border-radius: 50%;
      border: 1px solid var(--border-strong, rgba(15, 23, 42, 0.16));
      background: var(--surface-2, #f1f5f9);
      color: var(--text, #0f172a);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      transition: transform 0.22s var(--ease, ease), border-color 0.2s ease, background-color 0.2s ease, box-shadow 0.25s ease;
    }
    .celestial-toggle:hover {
      transform: translateY(-1px) scale(1.04);
      border-color: var(--p);
      box-shadow: 0 0 0 3px var(--p-soft, rgba(37, 99, 235, 0.14));
    }
    .celestial-toggle.is-dark {
      background: rgba(30, 41, 59, 0.85);
      border-color: rgba(148, 163, 184, 0.35);
      color: #e2e8f0;
      box-shadow: 0 0 14px rgba(148, 163, 184, 0.18);
    }
    .celestial-toggle.is-dark:hover {
      border-color: #93c5fd;
      box-shadow: 0 0 18px rgba(147, 197, 253, 0.32);
    }
    .celestial-icon {
      transition: transform 0.45s cubic-bezier(0.22, 1, 0.36, 1);
    }
    .celestial-toggle:hover .sun-icon {
      transform: rotate(30deg);
      color: #d97706;
    }
    .celestial-toggle:hover .moon-icon {
      transform: rotate(-12deg) scale(1.06);
      color: #93c5fd;
    }
  `],
})
export class ThemeToggleBtnComponent {
  protected readonly theme = inject(ThemeService);
}
