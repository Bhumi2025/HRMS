import { Injectable, computed, signal } from '@angular/core';
import { ApiUser } from '../api/api.models';
import { ROLE_LANDING } from '../data/nav-config';
import { Role, SessionUser } from '../models';
import { environment } from '../../../environments/environment';

/** Old copy of the role. No longer read: anyone could edit it in the browser. */
const LEGACY_ROLE_KEY = 'hrRole';
/** Role of the offline demo sign-in, which has no token. Only used where that sign-in is allowed. */
const DEMO_ROLE_KEY = 'hrms.demoRole';
const TOKEN_KEY = 'hrms.token';
const USER_KEY = 'hrms.user';

const USER_MAP: Record<Role, SessionUser> = {
  'Super Admin': { role: 'Super Admin', name: 'Super Admin', initials: 'SA' },
  'HR Manager': { role: 'HR Manager', name: 'HR Manager', initials: 'HR' },
  'Company Admin': { role: 'Company Admin', name: 'Company Admin', initials: 'CA' },
  Employee: { role: 'Employee', name: 'Employee', initials: 'EM' },
};

const ROLE_CLAIM = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role';

interface TokenClaims {
  role?: string;
  userId?: string;
  employeeId?: string;
  companyId?: string;
  companyCode?: string;
}

/** Reads what the server wrote into the token. The server checks the signature on every request. */
function readClaims(token: string | null): TokenClaims {
  try {
    const part = (token ?? '').split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const bytes = Uint8Array.from(atob(part), (c) => c.charCodeAt(0));
    const claims = JSON.parse(new TextDecoder().decode(bytes));
    return {
      role: claims[ROLE_CLAIM] ?? claims.role,
      userId: claims.sub,
      employeeId: claims.employeeId,
      companyId: claims.companyId,
      companyCode: claims.companyCode,
    };
  } catch {
    return {};
  }
}

function toRole(value: string | null | undefined): Role | null {
  const role = value === 'Manager' ? 'Company Admin' : value;
  return role && role in USER_MAP ? (role as Role) : null;
}

/**
 * Holds the signed-in user, role and JWT. Persists to sessionStorage so a
 * refresh keeps the session (until the tab closes). The role is always read from
 * the token, which only the server can sign, never from an editable copy.
 *
 * `setSession` is used for real API logins; `login(role)` remains as the
 * offline/demo fallback when the API is unreachable.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly _token = signal<string | null>(this.readStoredToken());
  private readonly _role = signal<Role | null>(this.readStoredRole());
  private readonly _user = signal<SessionUser | null>(this.readStoredUser());

  readonly role = this._role.asReadonly();
  readonly token = this._token.asReadonly();
  readonly isAuthenticated = computed(() => this._role() !== null);
  readonly user = computed<SessionUser | null>(() => this._user() ?? this.defaultUser(this._role()));

  /** Role used for layout decisions, defaulting to Super Admin like the original. */
  readonly activeRole = computed<Role>(() => this._role() ?? 'Super Admin');

  /** A role the company made itself. It uses the employee pages plus the modules it was given. */
  readonly isCustomRole = computed(() => {
    const role = readClaims(this._token()).role;
    return !!role && toRole(role) === null;
  });

  /** The built-in role that sees and approves only for the people who report to it. The server enforces it. */
  readonly isTeamManager = computed(() => readClaims(this._token()).role === 'Team Manager');

  /** HR and custom roles cannot approve their own requests. The server refuses them too. */
  isOwnRequest(employeeId: string | null | undefined): boolean {
    const role = this._role();
    return role !== 'Super Admin' && role !== 'Company Admin' && !!employeeId && employeeId === this.user()?.employeeId;
  }

  readonly landingPath = computed(() => ROLE_LANDING[this._role() ?? 'Super Admin']);
  readonly companyLogo = computed(() => this._user()?.companyLogoUrl ?? null);

  /** Stores the JWT + profile returned by `POST /api/auth/login`. */
  setSession(accessToken: string, apiUser: ApiUser): string {
    const role = toRole(readClaims(accessToken).role ?? apiUser.role) ?? 'Employee';
    const isSuperAdmin = role === 'Super Admin';
    if (isSuperAdmin && typeof sessionStorage !== 'undefined') {
      sessionStorage.removeItem('current_tenant');
    }

    const user: SessionUser = {
      id: apiUser.id,
      role,
      name: apiUser.fullName,
      email: apiUser.email,
      initials: apiUser.initials,
      employeeId: apiUser.employeeId ?? undefined,
      companyId: isSuperAdmin ? undefined : (apiUser.companyId ?? undefined),
      companyName: isSuperAdmin ? 'All Organizations' : (apiUser.companyName ?? undefined),
      companyCode: isSuperAdmin ? undefined : (apiUser.companyCode ?? undefined),
      companyLogoUrl: apiUser.companyLogoUrl ?? undefined,
    };

    sessionStorage.removeItem(DEMO_ROLE_KEY);
    sessionStorage.setItem(TOKEN_KEY, accessToken);
    sessionStorage.setItem(USER_KEY, JSON.stringify(user));

    this._role.set(role);
    this._token.set(accessToken);
    this._user.set(user);

    return ROLE_LANDING[role];
  }

  /** Updates the in-memory session user and updates sessionStorage. */
  updateUser(patch: Partial<SessionUser>): void {
    const current = this._user();
    if (!current) return;
    const updated = { ...current, ...patch };
    this._user.set(updated);
    if (typeof sessionStorage !== 'undefined') {
      sessionStorage.setItem(USER_KEY, JSON.stringify(updated));
    }
  }

  /** Updates the tenant company logo reactively across the whole shell without re-login. */
  updateCompanyLogo(logoUrl: string | null): void {
    this.updateUser({ companyLogoUrl: logoUrl ?? undefined });
  }

  /** Offline/demo login (no API token). */
  login(role: Role): string {
    sessionStorage.setItem(DEMO_ROLE_KEY, role);
    sessionStorage.removeItem(TOKEN_KEY);
    sessionStorage.removeItem(USER_KEY);

    this._role.set(role);
    this._token.set(null);
    this._user.set(null);

    return ROLE_LANDING[role];
  }

  logout(): void {
    sessionStorage.removeItem(DEMO_ROLE_KEY);
    sessionStorage.removeItem(TOKEN_KEY);
    sessionStorage.removeItem(USER_KEY);

    this._role.set(null);
    this._token.set(null);
    this._user.set(null);
  }

  private defaultUser(role: Role | null): SessionUser | null {
    return role ? USER_MAP[role] : null;
  }

  private readStoredRole(): Role | null {
    if (typeof sessionStorage === 'undefined') return null;
    sessionStorage.removeItem(LEGACY_ROLE_KEY);
    const token = this._token();
    if (token) {
      // A role the company made itself uses the employee pages, the same as right after signing in.
      const role = readClaims(token).role;
      return toRole(role) ?? (role ? 'Employee' : null);
    }
    return environment.allowOfflineFallback ? toRole(sessionStorage.getItem(DEMO_ROLE_KEY)) : null;
  }

  private readStoredToken(): string | null {
    if (typeof sessionStorage === 'undefined') return null;
    return sessionStorage.getItem(TOKEN_KEY);
  }

  private readStoredUser(): SessionUser | null {
    if (typeof sessionStorage === 'undefined') return null;
    const stored = sessionStorage.getItem(USER_KEY);
    if (!stored) return null;

    try {
      const u = JSON.parse(stored) as SessionUser;
      const role = this._role();
      if (!u || !role) return null;
      u.role = role;
      if (role !== 'Super Admin') {
        // Same rule as the role: which company and employee this is comes from the token.
        const claims = readClaims(this._token());
        u.id = claims.userId ?? u.id;
        u.employeeId = claims.employeeId;
        u.companyId = claims.companyId ?? u.companyId;
        u.companyCode = claims.companyCode ?? u.companyCode;
      } else {
        const ct = sessionStorage.getItem('current_tenant');
        if (!ct || ct.includes('"id":"all"')) {
          u.companyCode = undefined;
          u.companyId = undefined;
          u.companyName = 'All Organizations';
        }
      }
      return u;
    } catch {
      return null;
    }
  }
}
