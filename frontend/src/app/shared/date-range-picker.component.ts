import { CommonModule } from '@angular/common';
import { Component, ElementRef, HostListener, Input, OnChanges, SimpleChanges, inject, output, signal } from '@angular/core';

export interface DateRangeValue {
  fromDate: string;
  toDate: string;
}

interface CalendarCell {
  iso: string;
  day: number;
  inMonth: boolean;
  isWeekend: boolean;
  isToday: boolean;
}

/**
 * Dual-calendar ("From" and "To") date range picker styled for holiday and leave selection.
 * Supports clicking a single day or dragging/picking separate start and end dates across two side-by-side months.
 */
@Component({
  selector: 'app-date-range-picker',
  standalone: true,
  imports: [CommonModule],
  template: `
    <div class="drp-root">
      <div class="drp-trigger" (click)="toggleOpen()" [attr.aria-expanded]="isOpen()">
        <input
          type="text"
          class="form-control drp-input"
          [value]="displayLabel()"
          readonly
          placeholder="Select date or date range"
        />
        <button type="button" class="drp-cal-btn" tabindex="-1" aria-label="Open calendar">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
            <rect x="3" y="4" width="18" height="18" rx="2" ry="2"></rect>
            <line x1="16" y1="2" x2="16" y2="6"></line>
            <line x1="8" y1="2" x2="8" y2="6"></line>
            <line x1="3" y1="10" x2="21" y2="10"></line>
          </svg>
        </button>
      </div>

      @if (isOpen()) {
        <div class="drp-popover" (click)="$event.stopPropagation()">
          <div class="drp-panes">
            <!-- LEFT PANE: FROM -->
            <div class="drp-pane drp-pane-left">
              <div class="drp-pane-title">From</div>
              <div class="drp-nav">
                <div class="drp-nav-grp">
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('from', -12)" title="Previous Year">&laquo;</button>
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('from', -1)" title="Previous Month">&lsaquo;</button>
                </div>
                <div class="drp-month-label">{{ monthTitle(fromViewYear(), fromViewMonth()) }}</div>
                <div class="drp-nav-grp">
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('from', 1)" title="Next Month">&rsaquo;</button>
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('from', 12)" title="Next Year">&raquo;</button>
                </div>
              </div>
              <div class="drp-weekdays">
                @for (w of weekHeaders; track w) {
                  <div>{{ w }}</div>
                }
              </div>
              <div class="drp-grid">
                @for (c of buildCells(fromViewYear(), fromViewMonth()); track c.iso) {
                  @if (c.inMonth) {
                    <button
                      type="button"
                      class="drp-day"
                      [class.drp-weekend]="c.isWeekend"
                      [class.drp-today]="c.isToday"
                      [class.drp-selected-edge]="c.iso === draftFrom() || c.iso === draftTo()"
                      [class.drp-in-range]="isInRange(c.iso)"
                      (click)="selectFromDay(c.iso)"
                    >
                      <span>{{ c.day }}</span>
                      @if (c.isToday) {
                        <span class="drp-today-dot"></span>
                      }
                    </button>
                  } @else {
                    <div class="drp-empty"></div>
                  }
                }
              </div>
            </div>

            <!-- RIGHT PANE: TO -->
            <div class="drp-pane">
              <div class="drp-pane-title">To</div>
              <div class="drp-nav">
                <div class="drp-nav-grp">
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('to', -12)" title="Previous Year">&laquo;</button>
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('to', -1)" title="Previous Month">&lsaquo;</button>
                </div>
                <div class="drp-month-label">{{ monthTitle(toViewYear(), toViewMonth()) }}</div>
                <div class="drp-nav-grp">
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('to', 1)" title="Next Month">&rsaquo;</button>
                  <button type="button" class="drp-nav-btn" (click)="stepMonth('to', 12)" title="Next Year">&raquo;</button>
                </div>
              </div>
              <div class="drp-weekdays">
                @for (w of weekHeaders; track w) {
                  <div>{{ w }}</div>
                }
              </div>
              <div class="drp-grid">
                @for (c of buildCells(toViewYear(), toViewMonth()); track c.iso) {
                  @if (c.inMonth) {
                    <button
                      type="button"
                      class="drp-day"
                      [class.drp-weekend]="c.isWeekend"
                      [class.drp-today]="c.isToday"
                      [class.drp-selected-edge]="c.iso === draftFrom() || c.iso === draftTo()"
                      [class.drp-in-range]="isInRange(c.iso)"
                      (click)="selectToDay(c.iso)"
                    >
                      <span>{{ c.day }}</span>
                      @if (c.isToday) {
                        <span class="drp-today-dot"></span>
                      }
                    </button>
                  } @else {
                    <div class="drp-empty"></div>
                  }
                }
              </div>
            </div>
          </div>

          <div class="drp-footer">
            <span class="drp-range-summary">{{ displayLabel() }}</span>
            <div class="drp-footer-actions">
              <button type="button" class="btn btn-outline btn-xs" (click)="setToday()">Today</button>
              <button type="button" class="btn btn-primary btn-xs" (click)="isOpen.set(false)">Done</button>
            </div>
          </div>
        </div>
      }
    </div>
  `,
  styles: [`
    .drp-root {
      position: relative;
      width: 100%;
    }
    .drp-trigger {
      display: flex;
      align-items: stretch;
      width: 100%;
      cursor: pointer;
    }
    .drp-input {
      border-top-right-radius: 0 !important;
      border-bottom-right-radius: 0 !important;
      cursor: pointer;
      background: var(--surface);
      font-weight: 500;
    }
    .drp-cal-btn {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      padding: 0 11px;
      border: 1px solid var(--border-strong);
      border-left: none;
      border-radius: 0 8px 8px 0;
      background: var(--surface-2);
      color: var(--muted);
      cursor: pointer;
    }
    .drp-popover {
      position: absolute;
      top: calc(100% + 4px);
      left: 0;
      z-index: 950;
      background: var(--surface);
      border: 1px solid var(--border-strong);
      border-radius: 10px;
      box-shadow: var(--shadow-md);
      width: min(530px, 92vw);
      overflow: hidden;
    }
    .drp-panes {
      display: grid;
      grid-template-columns: 1fr 1fr;
    }
    @media (max-width: 560px) {
      .drp-panes {
        grid-template-columns: 1fr;
      }
      .drp-pane-left {
        border-right: none !important;
        border-bottom: 1px solid var(--border);
      }
    }
    .drp-pane {
      padding: 12px 14px;
    }
    .drp-pane-left {
      border-right: 1px solid var(--border);
    }
    .drp-pane-title {
      font-size: 13px;
      font-weight: 600;
      color: var(--muted);
      padding-bottom: 10px;
      margin-bottom: 10px;
      border-bottom: 1px solid var(--border);
    }
    .drp-nav {
      display: flex;
      align-items: center;
      justify-content: space-between;
      margin-bottom: 10px;
    }
    .drp-nav-grp {
      display: inline-flex;
      gap: 2px;
    }
    .drp-nav-btn {
      width: 24px;
      height: 24px;
      border: none;
      background: transparent;
      color: var(--muted);
      border-radius: 6px;
      cursor: pointer;
      font-size: 14px;
      line-height: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }
    .drp-nav-btn:hover {
      background: var(--surface-2);
      color: var(--text);
    }
    .drp-month-label {
      font-size: 13px;
      font-weight: 700;
      color: var(--text);
    }
    .drp-weekdays {
      display: grid;
      grid-template-columns: repeat(7, 1fr);
      text-align: center;
      font-size: 11px;
      font-weight: 600;
      color: var(--text-2);
      margin-bottom: 6px;
    }
    .drp-grid {
      display: grid;
      grid-template-columns: repeat(7, 1fr);
      gap: 2px;
    }
    .drp-empty {
      height: 30px;
    }
    .drp-day {
      position: relative;
      height: 30px;
      border: none;
      background: transparent;
      border-radius: 6px;
      font-size: 12px;
      font-weight: 500;
      color: var(--text);
      cursor: pointer;
      display: flex;
      align-items: center;
      justify-content: center;
      transition: background .12s, color .12s;
    }
    .drp-day:hover {
      background: var(--p-soft);
      color: var(--p);
    }
    .drp-day.drp-weekend {
      color: var(--danger);
    }
    .drp-day.drp-today {
      border: 1.5px solid var(--p);
      border-radius: 999px;
      color: var(--p);
      font-weight: 700;
    }
    .drp-today-dot {
      position: absolute;
      bottom: 2px;
      width: 3px;
      height: 3px;
      border-radius: 50%;
      background: var(--p);
    }
    .drp-day.drp-in-range {
      background: var(--p-soft);
      color: var(--info-text, var(--p));
      border-radius: 4px;
    }
    .drp-day.drp-selected-edge {
      background: var(--p) !important;
      color: #ffffff !important;
      font-weight: 700;
      border-radius: 999px;
    }
    .drp-day.drp-selected-edge .drp-today-dot {
      background: #ffffff;
    }
    .drp-footer {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
      padding: 8px 14px;
      background: var(--surface-2);
      border-top: 1px solid var(--border);
      font-size: 12px;
    }
    .drp-range-summary {
      font-weight: 600;
      color: var(--text-2);
    }
    .drp-footer-actions {
      display: inline-flex;
      gap: 6px;
    }
  `],
})
export class DateRangePickerComponent implements OnChanges {
  private readonly elRef = inject(ElementRef<HTMLElement>);

  @Input() fromDate = '';
  @Input() toDate = '';
  readonly rangeChange = output<DateRangeValue>();

  protected readonly isOpen = signal(false);
  protected readonly draftFrom = signal('');
  protected readonly draftTo = signal('');

  protected readonly fromViewYear = signal(new Date().getFullYear());
  protected readonly fromViewMonth = signal(new Date().getMonth());
  protected readonly toViewYear = signal(new Date().getFullYear());
  protected readonly toViewMonth = signal(new Date().getMonth());

  protected readonly weekHeaders = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  private readonly todayIso = formatIsoDate(new Date());

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['fromDate'] || changes['toDate']) {
      const f = this.fromDate || this.todayIso;
      const t = this.toDate && this.toDate >= f ? this.toDate : f;
      this.draftFrom.set(f);
      this.draftTo.set(t);
      this.syncViewsToDates(f, t);
    }
  }

  @HostListener('document:mousedown', ['$event'])
  protected onOutsideClick(event: MouseEvent): void {
    if (!this.isOpen()) return;
    const target = event.target as Node | null;
    if (target && !this.elRef.nativeElement.contains(target)) {
      this.isOpen.set(false);
    }
  }

  protected toggleOpen(): void {
    const next = !this.isOpen();
    if (next) {
      const f = this.draftFrom() || this.fromDate || this.todayIso;
      const t = this.draftTo() || this.toDate || f;
      this.syncViewsToDates(f, t);
    }
    this.isOpen.set(next);
  }

  private syncViewsToDates(fIso: string, tIso: string): void {
    const f = parseIsoDate(fIso);
    if (f) {
      this.fromViewYear.set(f.getFullYear());
      this.fromViewMonth.set(f.getMonth());
    }
    const t = parseIsoDate(tIso) || f;
    if (t) {
      this.toViewYear.set(t.getFullYear());
      this.toViewMonth.set(t.getMonth());
    }
  }

  protected stepMonth(pane: 'from' | 'to', deltaMonths: number): void {
    const yearSig = pane === 'from' ? this.fromViewYear : this.toViewYear;
    const monthSig = pane === 'from' ? this.fromViewMonth : this.toViewMonth;
    const d = new Date(yearSig(), monthSig() + deltaMonths, 1);
    yearSig.set(d.getFullYear());
    monthSig.set(d.getMonth());
  }

  protected selectFromDay(iso: string): void {
    let to = this.draftTo();
    if (!to || to < iso) {
      to = iso;
      this.syncViewsToDates(iso, to);
    }
    this.draftFrom.set(iso);
    this.draftTo.set(to);
    this.rangeChange.emit({ fromDate: iso, toDate: to });
  }

  protected selectToDay(iso: string): void {
    let from = this.draftFrom();
    let to = iso;
    if (!from) {
      from = iso;
    } else if (to < from) {
      from = iso;
      to = this.draftFrom();
    }
    this.draftFrom.set(from);
    this.draftTo.set(to);
    this.rangeChange.emit({ fromDate: from, toDate: to });
  }

  protected setToday(): void {
    this.draftFrom.set(this.todayIso);
    this.draftTo.set(this.todayIso);
    this.syncViewsToDates(this.todayIso, this.todayIso);
    this.rangeChange.emit({ fromDate: this.todayIso, toDate: this.todayIso });
  }

  protected isInRange(iso: string): boolean {
    const f = this.draftFrom();
    const t = this.draftTo();
    return Boolean(f && t && iso > f && iso < t);
  }

  protected monthTitle(year: number, monthIdx: number): string {
    return new Date(year, monthIdx, 1).toLocaleDateString('en-US', { month: 'short', year: 'numeric' });
  }

  protected displayLabel(): string {
    const f = this.draftFrom();
    const t = this.draftTo();
    if (!f) return '';
    if (!t || t === f) return formatHumanDate(f);
    const days = countRangeDays(f, t);
    return `${formatHumanDate(f)} - ${formatHumanDate(t)} (${days} days)`;
  }

  protected buildCells(year: number, monthIdx: number): CalendarCell[] {
    const firstDow = new Date(year, monthIdx, 1).getDay();
    const daysInMonth = new Date(year, monthIdx + 1, 0).getDate();
    const cells: CalendarCell[] = [];
    for (let i = 0; i < firstDow; i++) {
      cells.push({ iso: `pad-${year}-${monthIdx}-${i}`, day: 0, inMonth: false, isWeekend: false, isToday: false });
    }
    for (let d = 1; d <= daysInMonth; d++) {
      const dt = new Date(year, monthIdx, d);
      const iso = formatIsoDate(dt);
      const dow = dt.getDay();
      cells.push({
        iso,
        day: d,
        inMonth: true,
        isWeekend: dow === 0 || dow === 6,
        isToday: iso === this.todayIso,
      });
    }
    return cells;
  }
}

function parseIsoDate(iso: string): Date | null {
  const m = (iso || '').match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (!m) return null;
  return new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
}

function formatIsoDate(d: Date): string {
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

function formatHumanDate(iso: string): string {
  const d = parseIsoDate(iso);
  if (!d) return iso;
  return d.toLocaleDateString('en-GB', { day: '2-digit', month: 'short', year: 'numeric' });
}

function countRangeDays(fromIso: string, toIso: string): number {
  const f = parseIsoDate(fromIso);
  const t = parseIsoDate(toIso);
  if (!f || !t) return 1;
  return Math.max(1, Math.round((t.getTime() - f.getTime()) / (1000 * 60 * 60 * 24)) + 1);
}
