import { Signal, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { EMPTY, Observable, catchError, map, of, switchMap, timer } from 'rxjs';
import { ToastService } from './services/toast.service';

/**
 * Runs a search box on the server. Gives the rows the server found, or null while the box is empty,
 * so a page shows `found() ?? allRows()`. Searches again when `reload` changes, for example after an edit.
 * Call it while the component is being created.
 */
export function serverSearch<T>(
  term: Signal<string>,
  fetch: (search: string) => Observable<readonly T[]>,
  reload?: Signal<unknown>,
): Signal<T[] | null> {
  const toast = inject(ToastService);
  const found = signal<T[] | null>(null);
  const request = computed(() => ({ search: term().trim(), reload: reload?.() }));

  toObservable(request)
    .pipe(
      switchMap(({ search }) =>
        search
          ? // Wait for a pause in typing, so each word is one request and not one per letter.
            timer(250).pipe(
              switchMap(() => fetch(search)),
              map((rows): T[] | null => [...(rows ?? [])]),
              catchError(() => {
                toast.show('Search is not available right now. Please try again.', 'danger');
                return EMPTY;
              }),
            )
          : of(null),
      ),
      takeUntilDestroyed(),
    )
    .subscribe((rows) => found.set(rows));

  return found.asReadonly();
}
