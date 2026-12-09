import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ReconciliationPage } from './reconciliation';

describe('ReconciliationPage', () => {
  function setup() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(ReconciliationPage);
    fixture.detectChanges();
    return { fixture, page: fixture.componentInstance, backend: TestBed.inject(HttpTestingController) };
  }

  it('loads ledger payments for the chosen period into the statement', () => {
    const { fixture, page, backend } = setup();

    page.loadLedger();
    const req = backend.expectOne((r) => r.url === '/api/reconciliations/ledger.csv');
    expect(req.request.responseType).toBe('text');
    expect(req.request.params.get('from')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    req.flush('reference,amount,date\nBANK-1,10.00,2026-01-15\nBANK-2,20.50,2026-01-15\n');
    fixture.detectChanges();

    const submit: HTMLButtonElement = fixture.nativeElement.querySelector('button[type=submit]');
    expect(submit.textContent).toContain('Reconcile 2 lines');
    expect(submit.disabled).toBeFalse();
  });

  it('shows the API validation message when the period is invalid', () => {
    const { fixture, page, backend } = setup();

    page.loadLedger();
    backend
      .expectOne((r) => r.url === '/api/reconciliations/ledger.csv')
      .flush(JSON.stringify({ title: 'Validation', errors: { from: ["'From' must be on or before 'To'."] } }), {
        status: 400,
        statusText: 'Bad Request',
      });
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain("'From' must be on or before 'To'.");
  });
});
