import { CommonModule } from '@angular/common';
import { Component, computed, forwardRef, input, output, signal } from '@angular/core';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import { SelectComponent, SelectOption } from './select.component';

/** Normalizes 24h ("14:00", "14.00", "14:00:00") or 12h ("2:00 PM") time strings to 24h "HH:mm". */
export function normalizeTime24h(raw?: string | null): string {
  if (!raw) return '';
  const trimmed = String(raw).trim();
  if (!trimmed) return '';

  const amPmMatch = trimmed.match(/^(\d{1,2})[:.](\d{1,2})(?::\d{1,2})?\s*(AM|PM)$/i);
  if (amPmMatch) {
    let h = parseInt(amPmMatch[1], 10);
    const m = Math.min(59, Math.max(0, parseInt(amPmMatch[2], 10)));
    const period = amPmMatch[3].toUpperCase();
    if (h < 1 || h > 12) return '';
    if (period === 'AM' && h === 12) h = 0;
    else if (period === 'PM' && h !== 12) h += 12;
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;
  }

  const h24Match = trimmed.match(/^(\d{1,2})[:.](\d{1,2})(?::\d{1,2})?$/);
  if (h24Match) {
    const h = Math.min(23, Math.max(0, parseInt(h24Match[1], 10)));
    const m = Math.min(59, Math.max(0, parseInt(h24Match[2], 10)));
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}`;
  }

  return '';
}

/** Formats a time string into readable 12-hour format such as "02:00 PM". */
export function formatTime12h(raw?: string | null): string {
  const norm = normalizeTime24h(raw);
  if (!norm) return raw?.trim() || '—';
  const [hStr, mStr] = norm.split(':');
  const h24 = parseInt(hStr, 10);
  const period = h24 >= 12 ? 'PM' : 'AM';
  const h12 = h24 % 12 === 0 ? 12 : h24 % 12;
  return `${String(h12).padStart(2, '0')}:${mStr} ${period}`;
}

/** User-friendly 12-hour AM/PM dropdown time picker emitting 24-hour "HH:mm" values. */
@Component({
  selector: 'app-time-picker',
  imports: [CommonModule, SelectComponent],
  providers: [
    {
      provide: NG_VALUE_ACCESSOR,
      useExisting: forwardRef(() => Time12hPickerComponent),
      multi: true,
    },
  ],
  template: `
    <div class="t12-wrap" [class.t12-disabled]="disabled()">
      <app-select
        class="t12-sel"
        width="100%"
        [compact]="true"
        [minMenuWidth]="68"
        [maxHeight]="210"
        [disabled]="disabled()"
        [options]="hourOptions()"
        [value]="hour12()"
        (valueChange)="onHourChange($event)"
      />
      <span class="t12-sep">:</span>
      <app-select
        class="t12-sel"
        width="100%"
        [compact]="true"
        [minMenuWidth]="68"
        [maxHeight]="210"
        [disabled]="disabled()"
        [options]="minuteOptions()"
        [value]="minute()"
        (valueChange)="onMinuteChange($event)"
      />
      <app-select
        class="t12-ampm"
        width="68px"
        [compact]="true"
        [minMenuWidth]="68"
        [maxHeight]="140"
        [disabled]="disabled()"
        [options]="periodOptions"
        [value]="period()"
        (valueChange)="onPeriodChange($event)"
      />
    </div>
  `,
  styles: [
    `
      :host {
        display: block;
        width: 100%;
      }
      .t12-wrap {
        display: flex;
        align-items: center;
        gap: 4px;
        width: 100%;
      }
      .t12-sel {
        flex: 1 1 0;
        min-width: 0;
      }
      .t12-ampm {
        flex: 0 0 68px;
      }
      .t12-sep {
        font-weight: 700;
        color: var(--muted);
        flex-shrink: 0;
      }
      .t12-disabled {
        opacity: 0.65;
        pointer-events: none;
      }
    `,
  ],
})
export class Time12hPickerComponent implements ControlValueAccessor {
  readonly hours = Array.from({ length: 12 }, (_, i) => String(i + 1).padStart(2, '0'));
  readonly minutes = Array.from({ length: 60 }, (_, i) => String(i).padStart(2, '0'));
  readonly periodOptions: SelectOption[] = [
    { v: 'AM', l: 'AM' },
    { v: 'PM', l: 'PM' },
  ];

  readonly value = input<string | null | undefined>(undefined);
  readonly disabled = input<boolean>(false);
  readonly valueChange = output<string>();

  protected readonly hour12 = signal<string>('');
  protected readonly minute = signal<string>('');
  protected readonly period = signal<'AM' | 'PM'>('AM');

  protected readonly hourOptions = computed<SelectOption[]>(() => {
    const base = this.hours.map((h) => ({ v: h, l: h }));
    return this.hour12() ? base : [{ v: '', l: 'HH' }, ...base];
  });

  protected readonly minuteOptions = computed<SelectOption[]>(() => {
    const base = this.minutes.map((m) => ({ v: m, l: m }));
    return this.minute() ? base : [{ v: '', l: 'MM' }, ...base];
  });

  private onChange: (val: string) => void = () => {};
  private onTouched: () => void = () => {};

  ngOnChanges(): void {
    const ext = this.value();
    if (ext !== undefined) {
      this.applyExternalValue(ext);
    }
  }

  writeValue(val: string | null | undefined): void {
    this.applyExternalValue(val);
  }

  registerOnChange(fn: (val: string) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  private applyExternalValue(raw: string | null | undefined): void {
    const norm = normalizeTime24h(raw);
    if (!norm) {
      this.hour12.set('');
      this.minute.set('');
      this.period.set('AM');
      return;
    }
    const [hStr, mStr] = norm.split(':');
    const h24 = parseInt(hStr, 10);
    const p: 'AM' | 'PM' = h24 >= 12 ? 'PM' : 'AM';
    const h12 = h24 % 12 === 0 ? 12 : h24 % 12;
    this.hour12.set(String(h12).padStart(2, '0'));
    this.minute.set(mStr);
    this.period.set(p);
  }

  protected onHourChange(h: string): void {
    if (!h) return;
    this.hour12.set(h);
    if (!this.minute()) this.minute.set('00');
    this.emitCombined();
  }

  protected onMinuteChange(m: string): void {
    if (!m) return;
    this.minute.set(m);
    if (!this.hour12()) this.hour12.set('09');
    this.emitCombined();
  }

  protected onPeriodChange(p: string): void {
    this.period.set(p === 'PM' ? 'PM' : 'AM');
    if (!this.hour12()) this.hour12.set('09');
    if (!this.minute()) this.minute.set('00');
    this.emitCombined();
  }

  private emitCombined(): void {
    const h12 = parseInt(this.hour12() || '9', 10);
    const m = parseInt(this.minute() || '0', 10);
    let h24 = h12;
    if (this.period() === 'AM' && h12 === 12) h24 = 0;
    else if (this.period() === 'PM' && h12 !== 12) h24 = h12 + 12;

    const val = `${String(h24).padStart(2, '0')}:${String(m).padStart(2, '0')}`;
    this.onChange(val);
    this.onTouched();
    this.valueChange.emit(val);
  }
}
