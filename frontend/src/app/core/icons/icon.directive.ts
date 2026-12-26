import { Directive, ElementRef, inject, input, effect } from '@angular/core';
import { ICONS, IconName } from './icons';

const ICON_LABELS: Record<string, string> = { x: 'Close', eye: 'View', trash: 'Delete', check: 'Confirm', plus: 'Add', chevron: 'Open' };

/**
 * Replaces the original `ICONS[name]` string interpolation with an attribute
 * directive so templates can do `<span class="nav-icon" [appIcon]="item.icon"></span>`,
 * matching the original markup structure exactly.
 */
@Directive({
  selector: '[appIcon]',
})
export class IconDirective {
  private readonly el = inject(ElementRef<HTMLElement>);

  /** Icon name from the ICONS registry. */
  readonly appIcon = input<IconName | string>();

  constructor() {
    effect(() => {
      const name = this.appIcon();
      this.el.nativeElement.innerHTML = name ? (ICONS[name as IconName] ?? '') : '';
      if (name) queueMicrotask(() => this.labelIconOnlyButton(name));
    });
  }

  /** A button that shows only an icon has no name for screen readers, so borrow its tooltip or the icon's meaning. */
  private labelIconOnlyButton(name: string): void {
    const button = (this.el.nativeElement as HTMLElement).closest('button, a');
    if (!button || button.hasAttribute('aria-label') || button.textContent?.trim()) return;
    const label = button.getAttribute('data-tooltip') || button.getAttribute('title') || ICON_LABELS[name] || name.replace(/[_-]/g, ' ');
    button.setAttribute('aria-label', label);
  }
}
