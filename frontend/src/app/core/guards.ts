import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of } from 'rxjs';
import { ApiService } from './api/api.service';
import { ROLE_LANDING } from './data/nav-config';
import { PermissionService } from './services/permission.service';
import { SessionService } from './services/session.service';

/** Blocks the app shell unless a role has been chosen at the login screen. */
export const authGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);
  return session.isAuthenticated() ? true : router.parseUrl('/login');
};

/** Sends `/` to the signed-in role's landing page (or to login when signed out). */
export const landingRedirectGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);
  const role = session.role();
  return router.parseUrl(role ? ROLE_LANDING[role] : '/login');
};

/**
 * Restricts platform administration (company management) to the Super Admin.
 * This is a UX guard only — the API enforces the same rule server-side.
 */
export const superAdminGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const router = inject(Router);
  return session.role() === 'Super Admin' ? true : router.parseUrl(session.landingPath());
};

/**
 * Restricts administrative HR/Company modules to Super Admin, Company Admin, and HR Manager.
 * Employees attempting to access admin routes are redirected to their employee self-service dashboard (`/me/dashboard`).
 */
export const nonEmployeeGuard: CanActivateFn = (_route, state) => {
  const session = inject(SessionService);
  const router = inject(Router);
  const perms = inject(PermissionService);
  const api = inject(ApiService);
  if (session.role() !== 'Employee') return true;

  const own = router.parseUrl('/me/dashboard');
  if (state.url.startsWith('/dashboard')) return own;
  if (!session.isTeamManager() && !session.isCustomRole()) {
    const plainBlocked = ['/attendance', '/leave', '/payslips', '/shift', '/settings'];
    if (plainBlocked.some((p) => state.url === p || state.url.startsWith(`${p}/`) || state.url.startsWith(`${p}?`))) {
      return own;
    }
  }

  // Any employee role (built-in or company-made) may open the modules the server gives it.
  if (perms.isSyncedForCurrentRole()) return perms.customRoleCanOpen(state.url) || own;
  return api.userNavigation().pipe(
    map((items) => {
      perms.syncFromUserNavigation(items || []);
      return perms.customRoleCanOpen(state.url) || own;
    }),
    catchError(() => of(own)),
  );
};

/** Restricts Company Settings (Key Groups, Navigation, Roles) to Super Admin and Company Admin only. */
export const adminOnlyGuard: CanActivateFn = () => {
  const session = inject(SessionService);
  const perms = inject(PermissionService);
  const api = inject(ApiService);
  const router = inject(Router);
  const role = session.role();
  if (role === 'Super Admin' || role === 'Company Admin') {
    return true;
  }
  if (perms.isSyncedForCurrentRole()) {
    return perms.hasModuleAccess('Settings') ? true : router.parseUrl(session.landingPath());
  }
  return api.userNavigation().pipe(
    map((items) => {
      perms.syncFromUserNavigation(items || []);
      return perms.hasModuleAccess('Settings') ? true : router.parseUrl(session.landingPath());
    }),
    catchError(() => of(router.parseUrl(session.landingPath())))
  );
};
