import { Component, computed, inject, input, output, signal } from '@angular/core';
import { ApiService } from '../core/api/api.service';
import { serverPage } from '../core/server-page';
import { ToastService } from '../core/services/toast.service';
import { EmployeePurpose } from './employee-select.component';

/** Choose many employees. Ten rows at a time come from the server; the choice is kept while you search and page. */
@Component({
  selector: 'app-employee-checklist',
  template: `
    <div class="ecl-top">
      <input class="form-control ecl-search" type="search" placeholder="Search name, ID or email" aria-label="Search employees" autocomplete="off"
        [value]="search()" (input)="find($any($event.target).value)" />
      <button type="button" class="btn btn-outline btn-sm" [disabled]="busy() || list.total() === 0" (click)="addAll()">
        {{ busy() ? 'Selecting…' : 'Select ' + (search().trim() ? 'all found' : 'all') + ' (' + list.total() + ')' }}
      </button>
      <button type="button" class="btn btn-outline btn-sm" [disabled]="selected().size === 0" (click)="selectedChange.emit(nobody)">Clear</button>
    </div>
    <div class="ecl-list">
      @for (e of list.rows(); track e.id) {
        <label class="ecl-row">
          <input type="checkbox" [checked]="selected().has(e.id)" (change)="toggle(e.id)" />
          <span>{{ e.fullName }} <span class="ecl-muted">({{ e.employeeCode }}) · {{ e.department }}</span></span>
        </label>
      } @empty {
        <div class="ecl-muted ecl-row">{{ list.loaded() ? 'No employee found.' : 'Loading…' }}</div>
      }
    </div>
    @if (pages() > 1) {
      <div class="ecl-pages">
        <button type="button" class="btn btn-ghost btn-sm" [disabled]="page() <= 1" (click)="page.set(page() - 1)">Previous</button>
        <span class="ecl-muted">Page {{ page() }} of {{ pages() }}</span>
        <button type="button" class="btn btn-ghost btn-sm" [disabled]="page() >= pages()" (click)="page.set(page() + 1)">Next</button>
      </div>
    }
  `,
  styles: [
    `
      :host { display: block; }
      .ecl-top { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 6px; }
      .ecl-search { flex: 1 1 150px; min-width: 0; }
      .ecl-list { max-height: 210px; overflow-y: auto; border: 1px solid var(--border); border-radius: 8px; padding: 4px 10px; }
      .ecl-row { display: flex; align-items: center; gap: 8px; padding: 5px 0; font-size: 13px; cursor: pointer; }
      .ecl-muted { color: var(--muted); font-size: 12.5px; }
      .ecl-pages { display: flex; align-items: center; justify-content: space-between; margin-top: 4px; }
    `,
  ],
})
export class EmployeeChecklistComponent {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  readonly selected = input.required<ReadonlySet<string>>();
  readonly purpose = input<EmployeePurpose>('');
  readonly selectedChange = output<ReadonlySet<string>>();

  protected readonly nobody: ReadonlySet<string> = new Set<string>();
  protected readonly search = signal('');
  protected readonly page = signal(1);
  protected readonly busy = signal(false);
  protected readonly list = serverPage({
    page: this.page,
    pageSize: 10,
    query: computed(() => ({ search: this.search().trim(), for: this.purpose() })),
    fetch: (query, page, pageSize) => this.api.employees({ ...query, page, pageSize }),
  });
  protected readonly pages = computed(() => Math.ceil(this.list.total() / 10));

  protected find(text: string): void {
    this.search.set(text);
    this.page.set(1);
  }

  protected toggle(id: string): void {
    const next = new Set(this.selected());
    if (!next.delete(id)) next.add(id);
    this.selectedChange.emit(next);
  }

  protected addAll(): void {
    this.busy.set(true);
    this.list.all().subscribe({
      next: (people) => {
        this.busy.set(false);
        this.selectedChange.emit(new Set([...this.selected(), ...people.map((e) => e.id)]));
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Could not select everyone. Please try again.', 'danger');
      },
    });
  }
}
