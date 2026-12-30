import { CommonModule } from '@angular/common';
import { Component, computed, input, output, signal } from '@angular/core';

export const TABLE_PAGE_SIZES = [5, 10, 20, 30, 50, 100];
const DEFAULT_TABLE_PAGE_SIZE = 10;
const STORAGE_KEY = 'hrms.rowsPerPage';

function savedPageSize(): number {
  try {
    const saved = Number(localStorage.getItem(STORAGE_KEY));
    return TABLE_PAGE_SIZES.includes(saved) ? saved : DEFAULT_TABLE_PAGE_SIZE;
  } catch {
    return DEFAULT_TABLE_PAGE_SIZE;
  }
}

const pageSizeSignal = signal(savedPageSize());

/** Rows per page, chosen under any table. It applies to every table and is remembered in this browser. */
export const tablePageSize = pageSizeSignal.asReadonly();

export function setTablePageSize(size: number): void {
  if (!TABLE_PAGE_SIZES.includes(size)) return;
  pageSizeSignal.set(size);
  try {
    localStorage.setItem(STORAGE_KEY, String(size));
  } catch {
    /* Storage is blocked: the choice lasts until the page is closed. */
  }
}

export function paginateSlice<T>(items: readonly T[], page: number, pageSize = tablePageSize()): T[] {
  if (items.length === 0) return [];
  const totalPages = Math.max(1, Math.ceil(items.length / pageSize));
  const safePage = Math.min(Math.max(1, page), totalPages);
  const start = (safePage - 1) * pageSize;
  return items.slice(start, start + pageSize);
}

/**
 * Shared table footer: rows per page, what is shown, and the page buttons.
 */
@Component({
  selector: 'app-table-pagination',
  imports: [CommonModule],
  template: `
    @if (total() > 0) {
      <div class="tp-bar">
        <div class="tp-left">
          <label class="tp-info tp-size">
            Rows per page
            <select class="tp-select" (change)="resize($any($event.target).value)">
              @for (size of sizes; track size) {
                <option [value]="size" [selected]="size === pageSize()">{{ size }}</option>
              }
            </select>
          </label>
          <span class="tp-info">Showing {{ startIndex() }} - {{ endIndex() }} of {{ total() }}</span>
        </div>
        <div class="tp-btns">
          <button
            type="button"
            class="pg-btn"
            [disabled]="safePage() <= 1"
            (click)="go(safePage() - 1)"
            aria-label="Previous page"
          >
            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">
              <polyline points="15 18 9 12 15 6" />
            </svg>
          </button>

          @for (p of pageNumbers(); track p) {
            <button
              type="button"
              class="pg-btn"
              [class.active]="p === safePage()"
              (click)="go(p)"
            >
              {{ p }}
            </button>
          }

          <button
            type="button"
            class="pg-btn"
            [disabled]="safePage() >= totalPages() || totalPages() <= 1"
            (click)="go(safePage() + 1)"
            aria-label="Next page"
          >
            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">
              <polyline points="9 18 15 12 9 6" />
            </svg>
          </button>
        </div>
      </div>
    }
  `,
  styles: [
    `
      .tp-bar {
        display: flex;
        align-items: center;
        justify-content: space-between;
        padding: 12px 18px;
        border-top: 1px solid var(--border);
        background: var(--surface);
        flex-wrap: wrap;
        gap: 10px;
      }
      .tp-info {
        font-size: 13px;
        color: var(--muted);
      }
      .tp-left {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 8px 18px;
      }
      .tp-size {
        display: inline-flex;
        align-items: center;
        gap: 8px;
      }
      .tp-select {
        height: 28px;
        padding: 0 6px;
        border: 1px solid var(--border);
        border-radius: var(--r-sm);
        background: var(--surface);
        color: var(--text);
        font: inherit;
        font-weight: 600;
        cursor: pointer;
      }
      .tp-select:hover,
      .tp-select:focus-visible {
        border-color: var(--p);
        outline: none;
      }
      .tp-btns {
        display: flex;
        align-items: center;
        gap: 4px;
      }
    `,
  ],
})
export class TablePaginationComponent {
  readonly total = input.required<number>();
  readonly page = input.required<number>();
  readonly pageChange = output<number>();

  protected readonly sizes = TABLE_PAGE_SIZES;
  protected readonly pageSize = tablePageSize;

  protected readonly totalPages = computed(() => Math.max(1, Math.ceil(this.total() / this.pageSize())));
  protected readonly safePage = computed(() => Math.min(Math.max(1, this.page()), this.totalPages()));

  protected readonly startIndex = computed(() =>
    this.total() === 0 ? 0 : (this.safePage() - 1) * this.pageSize() + 1,
  );

  protected readonly endIndex = computed(() =>
    Math.min(this.total(), this.safePage() * this.pageSize()),
  );

  protected readonly pageNumbers = computed<number[]>(() => {
    const total = this.totalPages();
    const current = this.safePage();
    if (total <= 1) return [1];
    if (total <= 7) {
      return Array.from({ length: total }, (_, i) => i + 1);
    }
    let start = Math.max(1, current - 2);
    const end = Math.min(total, start + 4);
    if (end - start < 4) {
      start = Math.max(1, end - 4);
    }
    return Array.from({ length: end - start + 1 }, (_, i) => start + i);
  });

  /** Page 3 of the old size is a different set of rows, so start again from the first page. */
  protected resize(size: string): void {
    setTablePageSize(Number(size));
    this.pageChange.emit(1);
  }

  protected go(target: number): void {
    if (target >= 1 && target <= this.totalPages() && target !== this.safePage()) {
      this.pageChange.emit(target);
    }
  }
}
