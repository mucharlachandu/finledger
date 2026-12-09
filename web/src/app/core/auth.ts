import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { Observable, catchError, tap, throwError } from 'rxjs';
import { Role, TokenResponse } from './models';

const STORAGE_KEY = 'finledger.session';

/** Holds the signed-in session in a signal; persisted to sessionStorage so a refresh keeps you signed in. */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly session = signal<TokenResponse | null>(this.restore());

  readonly user = computed(() => this.session());
  readonly isSignedIn = computed(() => this.session() !== null);
  readonly canWrite = computed(() => this.hasRole('operator', 'admin'));
  readonly isAdmin = computed(() => this.hasRole('admin'));

  get token(): string | null {
    return this.session()?.accessToken ?? null;
  }

  login(username: string, password: string): Observable<TokenResponse> {
    return this.http.post<TokenResponse>('/api/auth/token', { username, password }).pipe(
      tap((session) => {
        sessionStorage.setItem(STORAGE_KEY, JSON.stringify(session));
        this.session.set(session);
      }),
    );
  }

  logout(redirect = true): void {
    sessionStorage.removeItem(STORAGE_KEY);
    this.session.set(null);
    if (redirect) void this.router.navigate(['/login']);
  }

  hasRole(...roles: Role[]): boolean {
    const role = this.session()?.role;
    return !!role && roles.includes(role);
  }

  private restore(): TokenResponse | null {
    try {
      const session = JSON.parse(sessionStorage.getItem(STORAGE_KEY) ?? 'null') as TokenResponse | null;
      return session && new Date(session.expiresAt) > new Date() ? session : null;
    } catch {
      return null;
    }
  }
}

/** Attaches the bearer token to API calls and signs the user out when the API says the token is no longer valid. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const token = auth.token;
  const isApi = req.url.startsWith('/api/') && !req.url.startsWith('/api/auth/');
  const request = isApi && token ? req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : req;

  return next(request).pipe(
    catchError((error: unknown) => {
      if (isApi && error instanceof HttpErrorResponse && error.status === 401) auth.logout();
      return throwError(() => error);
    }),
  );
};

export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  return auth.isSignedIn() || inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};

export const roleGuard =
  (...roles: Role[]): CanActivateFn =>
  () =>
    inject(AuthService).hasRole(...roles) || inject(Router).createUrlTree(['/']);
