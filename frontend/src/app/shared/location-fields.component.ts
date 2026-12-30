import { Component, computed, effect, input, output, signal, untracked } from '@angular/core';
import { getCitiesOfState, getCountries, getStatesOfCountry } from '@countrystatecity/countries-browser';
import { SelectComponent, SelectOption } from './select.component';

export interface LocationValue {
  country?: string | null;
  countryCode?: string | null;
  state?: string | null;
  stateCode?: string | null;
  city?: string | null;
}

interface Place {
  name: string;
  code: string;
}

const INDIA: Place = { name: 'India', code: 'IN' };
/** What a new address starts with. */
export const NEW_LOCATION = { country: INDIA.name, countryCode: INDIA.code, state: '', stateCode: '', city: '' };

const TYPE_IT = '__type__';
const NONE = '__none__';
/** The longest name an employee record can hold. */
const MAX = 60;

const same = (a: string, b: string): boolean => a.trim().toLowerCase() === b.trim().toLowerCase();

/** The place a saved text means. Old records may hold a code or another spelling of upper and lower case. */
const find = (list: readonly Place[], text: string): Place | undefined =>
  text.trim() ? (list.find((p) => same(p.name, text)) ?? list.find((p) => same(p.code, text))) : undefined;

/**
 * Country, state and city of an address. The lists come from @countrystatecity/countries-browser, which downloads
 * only the country and state that are open. Whatever has no list, or cannot be reached, can be typed.
 * A saved text that is not in the lists stays selected, and nothing is reported until the person changes something.
 */
@Component({
  selector: 'app-location-fields',
  imports: [SelectComponent],
  template: `
    <div class="form-group loc-field">
      <label class="form-label">Country</label>
      @if (countries()?.length === 0) {
        <input class="form-control" aria-label="Country" [attr.maxlength]="max" [disabled]="disabled()" [value]="country()" (change)="setCountry($any($event.target).value)" />
      } @else {
        <app-select width="100%" searchable [options]="countryOptions()" [value]="countryMatch()?.name ?? country()" [disabled]="disabled()" (valueChange)="setCountry($event)" />
      }
    </div>
    <div class="form-group loc-field">
      <label class="form-label">State</label>
      @if (states()?.length === 0) {
        <input class="form-control" aria-label="State" placeholder="Type the state" [attr.maxlength]="max" [disabled]="disabled()" [value]="state()" (change)="setState($any($event.target).value)" />
      } @else {
        <app-select width="100%" searchable [options]="stateOptions()" [value]="stateMatch()?.name ?? state()" [disabled]="disabled()" (valueChange)="setState($event)" />
      }
    </div>
    <div class="form-group loc-field">
      <label class="form-label">City</label>
      @if (typeCity()) {
        <input class="form-control" aria-label="City" [placeholder]="stateMatch() || !states()?.length ? 'Type the city' : 'Pick a state for a list, or type it'" [attr.maxlength]="max" [disabled]="disabled()" [value]="city()" (input)="change({ city: $any($event.target).value })" />
        @if (cities()?.length && !disabled()) {
          <button type="button" class="loc-link" (click)="typing.set(false)">Choose from the list</button>
        }
      } @else {
        <app-select width="100%" searchable [options]="cityOptions()" [value]="cityMatch() ?? city()" [disabled]="disabled()" (valueChange)="setCity($event)" />
      }
    </div>
    <div class="loc-credit">
      Location data from the
      <a href="https://github.com/dr5hn/countries-states-cities-database" target="_blank" rel="noopener noreferrer">Countries States Cities Database</a>,
      licensed under
      <a href="https://opendatacommons.org/licenses/odbl/1-0/" target="_blank" rel="noopener noreferrer">ODbL 1.0</a>.
    </div>
  `,
  styles: [`
    /* The fields sit directly in the grid or row of the form around them. */
    :host { display: contents; }
    .loc-field { flex: 1; min-width: 180px; }
    .loc-field app-select { display: block; }
    .loc-link { background: none; border: 0; padding: 4px 0 0; font-size: 12px; color: var(--p); cursor: pointer; }
    .loc-credit { grid-column: 1 / -1; flex-basis: 100%; font-size: 11px; color: var(--muted); margin-bottom: 12px; }
    .loc-credit a { color: inherit; text-decoration: underline; }
  `],
})
export class LocationFieldsComponent {
  readonly value = input.required<LocationValue>();
  readonly disabled = input(false);
  /** The whole location after a change, with an empty code where the name was typed. */
  readonly valueChange = output<Required<{ [K in keyof LocationValue]: string }>>();

  protected readonly max = MAX;

  // undefined while a list is loading, empty when there is none.
  protected readonly countries = signal<Place[] | undefined>(undefined);
  protected readonly states = signal<Place[] | undefined>(undefined);
  protected readonly cities = signal<string[] | undefined>(undefined);
  protected readonly typing = signal(false);

  /** An address without a country is shown as India. It is saved once something in the address is changed. */
  protected readonly country = computed(() => this.value().country?.trim() || INDIA.name);
  protected readonly state = computed(() => this.value().state?.trim() ?? '');
  protected readonly city = computed(() => this.value().city ?? '');

  protected readonly countryMatch = computed(() => find(this.countries()?.length ? this.countries()! : [INDIA], this.country()));
  protected readonly stateMatch = computed(() => find(this.states() ?? [], this.state()));
  protected readonly cityMatch = computed(() => this.cities()?.find((c) => same(c, this.city())));

  protected readonly countryOptions = computed(() => this.options((this.countries() ?? []).map((c) => c.name), this.country(), this.countryMatch()?.name));
  protected readonly stateOptions = computed(() => [{ v: '', l: 'Select state' }, ...this.options((this.states() ?? []).map((s) => s.name), this.state(), this.stateMatch()?.name)]);
  protected readonly cityOptions = computed(() => [
    { v: '', l: 'Select city' },
    { v: TYPE_IT, l: 'Not in the list? Type it', pinned: true },
    ...this.options(this.cities() ?? [], this.city(), this.cityMatch()),
  ]);
  protected readonly typeCity = computed(() => this.typing() || this.cities()?.length === 0);

  /** Without a list to check against, the code saved with the name is still right. */
  private readonly countryCode = computed(() => this.countryMatch()?.code ?? (this.countries()?.length ? '' : (this.value().countryCode ?? '')));
  private readonly stateCode = computed(() => this.stateMatch()?.code ?? (this.states()?.length ? '' : (this.value().stateCode ?? '')));

  /** The code to load a list for, NONE when there is nothing to load, or empty while that is not known yet. */
  private readonly countryKey = computed(() => this.countryCode() || (this.countries() ? NONE : ''));
  private readonly stateKey = computed(() => this.stateCode() || (this.states() ? NONE : ''));

  constructor() {
    effect(() => {
      if (this.disabled() || untracked(this.countries)) return;
      void this.load(this.countries, async () => (await getCountries()).map((c) => ({ name: c.name, code: c.iso2 })), () => true);
    });
    effect(() => {
      const country = this.countryKey();
      if (this.disabled()) return;
      this.states.set(country === NONE ? [] : undefined);
      if (!country || country === NONE) return;
      void this.load(this.states, async () => (await getStatesOfCountry(country)).map((s) => ({ name: s.name, code: s.iso2 })), () => this.countryKey() === country);
    });
    effect(() => {
      const country = this.countryCode();
      const state = this.stateKey();
      if (this.disabled()) return;
      this.cities.set(state === NONE ? [] : undefined);
      if (!state || state === NONE) return;
      void this.load(this.cities, async () => [...new Set((await getCitiesOfState(country, state)).map((c) => c.name))], () => this.countryCode() === country && this.stateKey() === state);
    });
  }

  protected setCountry(name: string): void {
    const picked = find(this.countries() ?? [INDIA], name)?.name ?? name.trim();
    if (same(picked, this.countryMatch()?.name ?? this.country())) this.change({ country: picked });
    else this.change({ country: picked, state: '', city: '' });
  }

  protected setState(name: string): void {
    const before = this.stateMatch()?.name ?? this.state();
    // A city saved without a state is kept: the person is only filling in what was missing.
    this.change({ state: name.trim(), ...(before && !same(before, name) ? { city: '' } : {}) });
  }

  protected setCity(name: string): void {
    if (name === TYPE_IT) this.typing.set(true);
    else this.change({ city: name });
  }

  protected change(part: { country?: string; state?: string; city?: string }): void {
    const country = part.country ?? this.country();
    const state = part.state ?? this.state();
    const sameCountry = same(country, this.countryMatch()?.name ?? this.country());
    const sameState = sameCountry && same(state, this.stateMatch()?.name ?? this.state());
    if (!sameState) this.typing.set(false);
    this.valueChange.emit({
      country,
      countryCode: sameCountry ? this.countryCode() : (find(this.countries()?.length ? this.countries()! : [INDIA], country)?.code ?? ''),
      state,
      stateCode: !state ? '' : sameState ? this.stateCode() : sameCountry ? (find(this.states() ?? [], state)?.code ?? '') : '',
      city: part.city ?? this.city(),
    });
  }

  /** Keeps a saved text that is not in the list as a choice of its own. */
  private options(names: readonly string[], saved: string, match: string | undefined): SelectOption[] {
    const own = match ?? saved;
    const list = names.map((name) => ({ v: name, l: name }));
    return own && !names.includes(own) ? [{ v: own, l: own }, ...list] : list;
  }

  private async load<T>(target: { set(value: T[]): void }, read: () => Promise<T[]>, stillWanted: () => boolean): Promise<void> {
    let list: T[] = [];
    try {
      list = await read();
    } catch {
      // No connection to the list: the field turns into a text box.
    }
    if (stillWanted()) target.set(list);
  }
}
