import { Signal, WritableSignal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { EMPTY, Observable, catchError, expand, map, of, reduce, switchMap, timer } from 'rxjs';
import { tablePageSize } from '../shared/table-pagination.component';
import { ToastService } from './services/toast.service';

export interface PageOf<T> {
  items: readonly T[];
  total: number;
}

export interface ServerPageOptions<Q extends object, T> {
  /** The page number the user is on. Set it back to 1 when a filter changes. */
  page: WritableSignal<number>;
  /** Search, filters and sorting. A new value loads the list again. */
  query: Signal<Q>;
  fetch: (query: Q, page: number, pageSize: number) => Observable<PageOf<T>>;
  /** While this is false nothing is loaded, for example a table on a tab that is not open. */
  active?: Signal<boolean>;
  /** For small lists that do not follow the rows-per-page choice. */
  pageSize?: number;
}

export interface ServerPage<T> {
  rows: Signal<T[]>;
  /** How many rows match on the server, not how many are loaded. */
  total: Signal<number>;
  /** False until the first answer, so an empty table is not mistaken for "nothing found". */
  loaded: Signal<boolean>;
  /** Loads the same page again. A silent reload does not complain when the server cannot be reached. */
  reload(silent?: boolean): void;
  /** Every matching row, for exports. */
  all(): Observable<T[]>;
}

const EXPORT_PAGE_SIZE = 100;

/**
 * A table whose paging, search, filters and sorting are done by the server: only the rows on screen are downloaded.
 * Call it while the component is being created.
 */
export function serverPage<Q extends object, T>(options: ServerPageOptions<Q, T>): ServerPage<T> {
  const toast = inject(ToastService);
  const rows = signal<T[]>([]);
  const total = signal(0);
  const loaded = signal(false);
  const again = signal({ silent: false });
  let lastSearch = '';
  let lastReload = again();

  const request = computed(() => ({
    active: options.active?.() ?? true,
    query: options.query(),
    page: options.page(),
    pageSize: options.pageSize ?? tablePageSize(),
    reload: again(),
  }));

  toObservable(request)
    .pipe(
      switchMap(({ active, query, page, pageSize, reload }) => {
        if (!active) return EMPTY;
        const silent = reload !== lastReload && reload.silent;
        lastReload = reload;
        const search = String((query as { search?: string }).search ?? '');
        // Wait for a pause in typing, so each word is one request and not one per letter.
        const pause = search === lastSearch ? of(0) : timer(250);
        lastSearch = search;
        return pause.pipe(
          switchMap(() => options.fetch(query, page, pageSize)),
          map((result) => ({ result, pageSize })),
          catchError(() => {
            if (!silent) toast.show('Could not load the list. Please try again.', 'danger');
            return EMPTY;
          }),
        );
      }),
      takeUntilDestroyed(),
    )
    .subscribe(({ result, pageSize }) => {
      const lastPage = Math.max(1, Math.ceil(result.total / pageSize));
      if (options.page() > lastPage) {
        // The last row of the last page was removed: step back to the page that now exists.
        options.page.set(lastPage);
        return;
      }
      rows.set([...result.items]);
      total.set(result.total);
      loaded.set(true);
    });

  return {
    rows: rows.asReadonly(),
    total: total.asReadonly(),
    loaded: loaded.asReadonly(),
    reload: (silent = false) => again.set({ silent }),
    all: () => {
      const query = options.query();
      return options.fetch(query, 1, EXPORT_PAGE_SIZE).pipe(
        expand((result, i) =>
          (i + 1) * EXPORT_PAGE_SIZE < result.total ? options.fetch(query, i + 2, EXPORT_PAGE_SIZE) : EMPTY,
        ),
        reduce((all, result) => [...all, ...result.items], [] as T[]),
      );
    },
  };
}
