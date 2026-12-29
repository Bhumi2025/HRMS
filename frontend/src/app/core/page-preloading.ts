import { Injectable, inject } from '@angular/core';
import { NavigationError, PreloadingStrategy, Route } from '@angular/router';
import { EMPTY, Observable, catchError, switchMap, timer } from 'rxjs';
import { SessionService } from './services/session.service';

/** Downloads the other pages in the background once someone is signed in, so opening them feels instant. */
@Injectable({ providedIn: 'root' })
export class SignedInPreloading implements PreloadingStrategy {
  private readonly session = inject(SessionService);

  preload(route: Route, load: () => Observable<unknown>): Observable<unknown> {
    const role = this.session.role();
    const path = route.path ?? '';
    if (!role || (role === 'Employee') !== path.startsWith('me/')) return EMPTY;
    return timer(2000).pipe(
      switchMap(() => load()),
      catchError(() => EMPTY),
    );
  }
}

/** A tab left open during an update asks for page files that are gone: reload it once to get the new version. */
export function reloadAfterUpdate(error: NavigationError): void {
  const message = String((error.error as Error)?.message ?? '');
  if (!/dynamically imported module|module script|error loading/i.test(message)) return;
  const key = 'hrmsReloadedAt';
  if (Date.now() - Number(sessionStorage.getItem(key) ?? 0) < 60_000) return;
  sessionStorage.setItem(key, String(Date.now()));
  location.assign(error.url);
}
