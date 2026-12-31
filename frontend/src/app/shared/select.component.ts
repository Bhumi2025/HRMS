import { CommonModule } from '@angular/common';
import {
  Component,
  booleanAttribute,
  ElementRef,
  HostListener,
  Input,
  OnDestroy,
  ViewChild,
  computed,
  forwardRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import { IconDirective } from '../core/icons/icon.directive';
import {
  DROPDOWN_OPEN_EVENT,
  activateOpenedDropdownMenu,
  attachMenuToBody,
  computeDropdownCoords,
  restoreMenuToHost,
} from './dropdown-position.util';

export interface SelectOption {
  v: any;
  l: string;
  bg?: string;
  color?: string;
  disabled?: boolean;
  /** Stays in the menu whatever is typed in the search box. */
  pinned?: boolean;
}

/**
 * Standalone custom dropdown — always opens downward in a portal-positioned menu
 * with bounded height & scrollbar so native OS upward menus never clip outside modals.
 * Supports both `[value]`/`(valueChange)` and Angular `[(ngModel)]` (`ControlValueAccessor`).
 */
@Component({
  selector: 'app-select',
  imports: [CommonModule, IconDirective],
  host: {
    '[class.csel-host-open]': 'open()',
    '[class.csel-empty]': "currentValue() === '' || currentValue() === null",
  },
  providers: [
    {
      provide: NG_VALUE_ACCESSOR,
      useExisting: forwardRef(() => SelectComponent),
      multi: true,
    },
  ],
  template: `
    <div #wrapEl class="csel-wrap" [class.csel-open]="open()" [class.disabled]="isDisabled()" [style.width]="width() || null">
      <button
        #triggerBtn
        type="button"
        class="csel-btn"
        [class.open]="open()"
        [class.csel-compact]="compact()"
        [class.csel-pill]="pill()"
        [class.csel-dark]="dark()"
        [disabled]="isDisabled()"
        (click)="toggle()"
        [attr.aria-expanded]="open()"
      >
        <span class="csel-label">{{ selectedLabel() }}</span>
        <span class="csel-arrow" [class.up]="open()" appIcon="chevron"></span>
      </button>
      <div
        #menuEl
        class="csel-menu csel-fixed-portal"
        [class.csel-dark]="dark()"
        [class.drop-up]="dropUp()"
        style="position: fixed; z-index: 99999;"
        [style.display]="open() ? 'block' : 'none'"
        [style.top]="menuTop() ?? 'auto'"
        [style.bottom]="menuBottom() ?? 'auto'"
        [style.left.px]="menuLeft()"
        [style.min-width.px]="menuWidth()"
        [style.max-height.px]="menuMaxHeight()"
      >
        @if (searchable() && open()) {
          <input
            #searchEl
            type="text"
            class="form-control csel-search"
            placeholder="Search…"
            aria-label="Search the list"
            autocomplete="off"
            [value]="search()"
            (input)="type($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); pickFirst()"
            (keydown.escape)="$event.stopPropagation(); close()"
          />
          @if (hint()) { <div class="csel-hint">{{ hint() }}</div> }
        }
        @for (option of shownOptions(); track (option.v === null ? '__null__' : option.v) + '_' + $index) {
          <div
            class="csel-opt"
            [class.csel-active]="isSelected(option)"
            [class.csel-opt-disabled]="option.disabled"
            [style.background]="isSelected(option) ? null : (option.bg || null)"
            [style.color]="isSelected(option) ? null : (option.color || null)"
            (click)="!option.disabled && pick(option)"
          >
            {{ option.l }}
          </div>
        }
      </div>
    </div>
  `,
  styles: [`
    :host {
      display: inline-block;
      position: relative;
      max-width: 100%;
    }
    :host(.csel-host-open),
    :host(.csel-open) {
      z-index: 1000 !important;
    }
    .csel-wrap {
      width: 100%;
    }
    .csel-wrap.csel-open {
      z-index: 1050 !important;
      position: relative;
    }
    .csel-menu {
      background-color: var(--surface, #ffffff) !important;
      box-shadow: 0 10px 25px -5px rgba(0, 0, 0, 0.18), 0 8px 10px -6px rgba(0, 0, 0, 0.1) !important;
      z-index: 99999 !important;
      overflow-y: auto !important;
    }
    .csel-search {
      position: sticky;
      top: 0;
      z-index: 1;
      margin-bottom: 4px;
    }
    .csel-hint {
      padding: 4px 10px;
      font-size: 12px;
      color: var(--muted);
    }
    .csel-opt-disabled {
      opacity: 0.48;
      cursor: not-allowed !important;
    }
    .csel-btn[disabled],
    .csel-wrap.disabled .csel-btn {
      opacity: 0.65;
      cursor: not-allowed !important;
      background: var(--bg, #f1f5f9) !important;
      color: var(--muted, #64748b) !important;
      pointer-events: none;
    }
  `],
})
export class SelectComponent implements OnDestroy, ControlValueAccessor {
  private readonly elementRef = inject(ElementRef);
  @ViewChild('wrapEl') private wrapEl?: ElementRef<HTMLDivElement>;
  @ViewChild('triggerBtn') private triggerBtn?: ElementRef<HTMLButtonElement>;
  @ViewChild('searchEl') private searchEl?: ElementRef<HTMLInputElement>;
  @ViewChild('menuEl') private menuEl?: ElementRef<HTMLDivElement>;

  readonly options = input<SelectOption[]>([]);
  readonly width = input<string>('');
  readonly disabled = input<boolean>(false);
  readonly placeholder = input<string>('');
  readonly compact = input<boolean>(false);
  readonly pill = input<boolean>(false);
  readonly dark = input<boolean>(false);
  readonly minMenuWidth = input<number>(90);
  readonly maxHeight = input<number>(230);
  /** For long lists: a search box on top, and the options exist only while the menu is open. */
  readonly searchable = input(false, { transform: booleanAttribute });
  /** The page looks the text up on the server, so the list is shown as it is given. Needs `searchable`. */
  readonly remote = input(false, { transform: booleanAttribute });
  readonly hint = input('');
  readonly searchChange = output<string>();
  readonly opened = output<void>();
  readonly valueChange = output<any>();

  @Input() set value(val: any) {
    this.currentValue.set(val === undefined ? '' : val);
  }

  protected readonly currentValue = signal<any>('');
  private readonly cvaDisabled = signal<boolean>(false);
  protected readonly isDisabled = computed(() => this.disabled() || this.cvaDisabled());

  protected readonly search = signal('');
  protected readonly shownOptions = computed(() => {
    if (!this.searchable()) return this.options();
    if (!this.open()) return [];
    if (this.remote()) return this.options();
    const text = this.search().trim().toLowerCase();
    return text ? this.options().filter((o) => o.pinned || o.l.toLowerCase().includes(text)) : this.options();
  });

  private onChange: (value: any) => void = () => {};
  private onTouched: () => void = () => {};

  readonly open = signal(false);
  readonly dropUp = signal(false);
  readonly menuTop = signal<string | null>(null);
  readonly menuBottom = signal<string | null>(null);
  readonly menuLeft = signal(0);
  readonly menuWidth = signal(150);
  readonly menuMaxHeight = signal(230);

  private rafId: number | null = null;

  private readonly onViewportChange = (event?: Event): void => {
    if (!this.open()) return;
    const target = event?.target as Node | null;
    if (target && this.menuEl?.nativeElement &&
      (this.menuEl.nativeElement === target || this.menuEl.nativeElement.contains(target))) {
      return;
    }
    if (this.rafId !== null) return;
    this.rafId = requestAnimationFrame(() => {
      this.rafId = null;
      if (!this.open()) return;
      const anchor = this.triggerBtn?.nativeElement ?? (this.elementRef.nativeElement as HTMLElement);
      const rect = anchor.getBoundingClientRect();
      if (rect.width === 0 || rect.bottom < 0 || rect.top > window.innerHeight) {
        this.close();
        return;
      }
      this.updatePosition();
    });
  };

  protected isSelected(option: SelectOption): boolean {
    const cur = this.currentValue();
    if (option.v === cur) return true;
    if (cur !== '' && cur !== null && cur !== undefined && option.v !== null && option.v !== undefined) {
      return String(option.v) === String(cur);
    }
    return false;
  }

  readonly selectedLabel = computed(() => {
    const opts = this.options();
    const cur = this.currentValue();
    const match = opts.find((o) => {
      if (o.v === cur) return true;
      if ((o.v ?? '') === '' && (cur ?? '') === '') return true;
      if (cur !== '' && cur !== null && cur !== undefined && o.v !== null && o.v !== undefined) {
        return String(o.v) === String(cur);
      }
      return false;
    });
    if (match) return match.l;
    // Never the first option: it would look chosen although nothing is saved.
    return this.placeholder() || 'Select…';
  });

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (!this.open()) return;
    const target = event.target as Node | null;
    const insideHost = !!target && this.elementRef.nativeElement.contains(target);
    const insideMenu = !!target && !!this.menuEl?.nativeElement?.contains(target);
    if (!insideHost && !insideMenu) {
      this.close();
    }
  }

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.open()) {
      this.close();
    }
  }

  @HostListener(`document:${DROPDOWN_OPEN_EVENT}`, ['$event'])
  onSiblingDropdownOpen(event: CustomEvent<HTMLElement>): void {
    if (this.open() && event.detail !== this.menuEl?.nativeElement) {
      this.close();
    }
  }

  toggle(): void {
    if (this.isDisabled()) return;
    if (!this.open()) {
      const menu = this.menuEl?.nativeElement;
      attachMenuToBody(menu);
      this.updatePosition();
      this.open.set(true);
      this.opened.emit();
      activateOpenedDropdownMenu(menu);
      if (this.searchable()) {
        this.type('');
        setTimeout(() => this.searchEl?.nativeElement.focus({ preventScroll: true }));
      }
      document.addEventListener('scroll', this.onViewportChange, true);
      window.addEventListener('resize', this.onViewportChange);
      this.onTouched();
    } else {
      this.close();
    }
  }

  private updatePosition(): void {
    try {
      const anchor = this.triggerBtn?.nativeElement ?? (this.elementRef.nativeElement as HTMLElement);
      const coords = computeDropdownCoords(anchor, {
        minWidth: this.minMenuWidth(),
        maxHeight: this.maxHeight(),
      });
      this.dropUp.set(coords.dropUp);
      this.menuTop.set(coords.top);
      this.menuBottom.set(coords.bottom);
      this.menuLeft.set(coords.left);
      this.menuWidth.set(coords.width);
      this.menuMaxHeight.set(coords.maxHeight);
    } catch {
      this.dropUp.set(false);
    }
  }

  close(): void {
    this.open.set(false);
    restoreMenuToHost(this.menuEl?.nativeElement, this.wrapEl?.nativeElement);
    document.removeEventListener('scroll', this.onViewportChange, true);
    window.removeEventListener('resize', this.onViewportChange);
    if (this.rafId !== null) {
      cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
  }

  protected type(text: string): void {
    this.search.set(text);
    this.searchChange.emit(text);
  }

  protected pickFirst(): void {
    const first = this.shownOptions().find((o) => !o.disabled && !o.pinned && o.v !== '');
    if (this.search().trim() && first) this.pick(first);
  }

  pick(option: SelectOption): void {
    this.currentValue.set(option.v);
    this.onChange(option.v);
    this.valueChange.emit(option.v);
    this.close();
  }

  writeValue(val: any): void {
    this.currentValue.set(val === undefined ? '' : val);
  }

  registerOnChange(fn: (value: any) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(isDisabled: boolean): void {
    this.cvaDisabled.set(isDisabled);
  }

  ngOnDestroy(): void {
    this.close();
    const menu = this.menuEl?.nativeElement;
    if (menu && menu.parentElement === document.body) {
      menu.remove();
    }
  }
}
