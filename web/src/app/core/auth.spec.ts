import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { authInterceptor, AuthService } from './auth';
import { TokenResponse } from './models';

describe('AuthService and authInterceptor', () => {
  let http: HttpClient;
  let backend: HttpTestingController;
  let auth: AuthService;

  const session = (role: TokenResponse['role'] = 'operator'): TokenResponse => ({
    accessToken: 'token-123',
    expiresAt: new Date(Date.now() + 60_000).toISOString(),
    username: 'operator',
    role,
  });

  function signIn(role: TokenResponse['role'] = 'operator') {
    auth.login('operator', 'pw').subscribe();
    backend.expectOne('/api/auth/token').flush(session(role));
  }

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    backend = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);
  });

  afterEach(() => backend.verify());

  it('stores the session and derives role permissions', () => {
    signIn('operator');

    expect(auth.isSignedIn()).toBeTrue();
    expect(auth.canWrite()).toBeTrue();
    expect(auth.isAdmin()).toBeFalse();
    expect(sessionStorage.getItem('finledger.session')).toContain('token-123');
  });

  it('viewers cannot write', () => {
    signIn('viewer');
    expect(auth.canWrite()).toBeFalse();
  });

  it('adds the bearer token to API requests only', () => {
    signIn();

    http.get('/api/invoices').subscribe();
    http.get('https://example.com/other').subscribe();

    expect(backend.expectOne('/api/invoices').request.headers.get('Authorization')).toBe('Bearer token-123');
    expect(backend.expectOne('https://example.com/other').request.headers.has('Authorization')).toBeFalse();
  });

  it('signs out when the API returns 401', () => {
    signIn();

    http.get('/api/invoices').subscribe({ error: () => undefined });
    backend.expectOne('/api/invoices').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(auth.isSignedIn()).toBeFalse();
    expect(sessionStorage.getItem('finledger.session')).toBeNull();
  });

  it('ignores an expired stored session', () => {
    sessionStorage.setItem('finledger.session', JSON.stringify({ ...session(), expiresAt: '2000-01-01T00:00:00Z' }));
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });

    expect(TestBed.inject(AuthService).isSignedIn()).toBeFalse();
  });
});
