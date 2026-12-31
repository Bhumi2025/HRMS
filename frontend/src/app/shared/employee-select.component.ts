import { Component, computed, effect, forwardRef, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from '@angular/forms';
import { EMPTY, catchError, map, switchMap, timer } from 'rxjs';
import { ApiService } from '../core/api/api.service';
import { EmployeeListItem } from '../core/api/api.models';
import { SelectComponent, SelectOption } from './select.component';

/** Rows asked from the server for one search. */
const FOUND_AT_ONCE = 10;

/** Which people a list offers: `profile` leaves out records the user may not open, `attendance` leaves out their own. */
export type EmployeePurpose = '' | 'profile' | 'attendance' | 'working';

/**
 * Choose one employee. The search runs on the server and brings at most ten people, so it works the same with
 * twenty employees and with twenty thousand. The value is the employee's id.
 */
@Component({
  selector: 'app-employee-select',
  imports: [SelectComponent],
  providers: [{ provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => EmployeeSelectComponent), multi: true }],
  template: `
    <app-select
      searchable
      remote
      [options]="options()"
      [value]="current()"
      [width]="width()"
      [placeholder]="placeholder()"
      [dark]="dark()"
      [disabled]="disabled() || formDisabled()"
      [hint]="hint()"
      (searchChange)="search.set($event)"
      (opened)="wasOpened.set(true)"
      (valueChange)="choose($event)"
    />
  `,
  styles: [`:host { display: inline-block; max-width: 100%; }`],
  host: { '[style.width]': 'width() || null' },
})
export class EmployeeSelectComponent implements ControlValueAccessor {
  private readonly api = inject(ApiService);

  readonly value = input<string | null | undefined>(undefined);
  readonly purpose = input<EmployeePurpose>('');
  readonly width = input('100%');
  readonly placeholder = input('Select Employee');
  readonly disabled = input(false);
  readonly dark = input(false);
  /** Fixed choices on top, for example "All Employees". */
  readonly pinned = input<SelectOption[]>([]);
  readonly valueChange = output<string>();
  /** The whole row of the person that was chosen. */
  readonly picked = output<EmployeeListItem>();

  protected readonly current = signal('');
  protected readonly formDisabled = signal(false);
  protected readonly search = signal('');
  protected readonly wasOpened = signal(false);
  private readonly loading = signal(false);
  private readonly found = signal<EmployeeListItem[]>([]);
  private readonly total = signal(0);
  /** People whose name is already known, so the button can show it. */
  private readonly known = signal<ReadonlyMap<string, EmployeeListItem>>(new Map());

  protected readonly options = computed<SelectOption[]>(() => {
    const list = this.pinned().map((o) => ({ ...o, pinned: true }));
    const rows = this.found().map((e) => ({ v: e.id, l: this.label(e) }));
    const chosen = this.known().get(this.current());
    // Kept in the list so the button can show the name; the search result may not hold this person.
    const extra = chosen && !this.search().trim() && !rows.some((r) => r.v === chosen.id) ? [{ v: chosen.id, l: this.label(chosen) }] : [];
    return [...list, ...extra, ...rows];
  });

  protected readonly hint = computed(() =>
    this.loading() ? 'Searching…'
    : this.found().length === 0 ? 'No employee found.'
    : this.total() > this.found().length ? `Showing ${this.found().length} of ${this.total()}. Type a name or ID to find others.`
    : '',
  );

  private onChange: (value: string) => void = () => {};
  private onTouched: () => void = () => {};

  constructor() {
    effect(() => {
      const value = this.value();
      if (value !== undefined) untracked(() => this.current.set(value ?? ''));
    });

    // The list is asked for when the menu is opened for the first time, and again for each search.
    toObservable(computed(() => ({ open: this.wasOpened(), search: this.search().trim(), purpose: this.purpose() })))
      .pipe(
        switchMap(({ open, search, purpose }) => {
          if (!open) return EMPTY;
          this.loading.set(true);
          return timer(search ? 250 : 0).pipe(
            switchMap(() => this.api.employees({ search, for: purpose, page: 1, pageSize: FOUND_AT_ONCE })),
            catchError(() => {
              this.loading.set(false);
              return EMPTY;
            }),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((res) => {
        this.loading.set(false);
        this.found.set(res.items);
        this.total.set(res.total);
        this.remember(res.items);
      });

    // The name of a person who was chosen elsewhere, for example from a link.
    toObservable(this.current)
      .pipe(
        switchMap((id) => {
          // Fixed choices such as "All Employees" are not ids.
          if (!/^[0-9a-f-]{36}$/i.test(id) || this.known().has(id)) return EMPTY;
          return this.api.employees({ id, page: 1, pageSize: 1 }).pipe(map((res) => res.items), catchError(() => EMPTY));
        }),
        takeUntilDestroyed(),
      )
      .subscribe((items) => this.remember(items));
  }

  protected choose(id: string): void {
    this.current.set(id);
    this.onChange(id);
    this.onTouched();
    this.valueChange.emit(id);
    const person = this.known().get(id);
    if (person) this.picked.emit(person);
  }

  private remember(items: readonly EmployeeListItem[]): void {
    this.known.update((map) => new Map([...map, ...items.map((e) => [e.id, e] as const)]));
  }

  private label(e: EmployeeListItem): string {
    return `${e.fullName} (${e.employeeCode})`;
  }

  writeValue(value: string | null): void {
    this.current.set(value ?? '');
  }

  registerOnChange(fn: (value: string) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(disabled: boolean): void {
    this.formDisabled.set(disabled);
  }
}
