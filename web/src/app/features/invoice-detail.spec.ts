import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from '../core/auth';
import { InvoiceDetail } from '../core/models';
import { InvoiceDetailPage } from './invoice-detail';

describe('InvoiceDetailPage', () => {
  const detail: InvoiceDetail = {
    currency: 'USD',
    createdAt: '2026-01-01T00:00:00Z',
    payments: [],
    invoice: {
      id: 'inv-1', number: 'INV-1', accountId: 'a', accountName: 'Acme', amount: 1000, fee: 25, total: 1025,
      amountPaid: 0, balance: 1025, dueDate: '2026-02-01', status: 'Open', isOverdue: false,
    },
  };

  function setup() {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    spyOn(TestBed.inject(AuthService), 'canWrite').and.returnValue(true);
    const fixture = TestBed.createComponent(InvoiceDetailPage);
    fixture.componentRef.setInput('id', 'inv-1');
    fixture.detectChanges();
    const backend = TestBed.inject(HttpTestingController);
    backend.expectOne('/api/invoices/inv-1').flush(detail);
    fixture.detectChanges();
    return { fixture, backend, page: fixture.componentInstance };
  }

  it('reuses the idempotency key when a payment request fails, so a retry cannot double charge', () => {
    const { fixture, backend, page } = setup();
    (page as unknown as { payment: { setValue(v: unknown): void } }).payment.setValue({ amount: 100, reference: '' });

    page.pay();
    const first = backend.expectOne((r) => r.url === '/api/invoices/inv-1/payments');
    first.flush(null, { status: 0, statusText: 'Network error' });

    page.pay();
    const retry = backend.expectOne((r) => r.url === '/api/invoices/inv-1/payments');

    expect(retry.request.headers.get('Idempotency-Key')).toBe(first.request.headers.get('Idempotency-Key'));
    retry.flush({ payment: { id: 'p', invoiceId: 'inv-1', amount: 100, reference: 'PAY-1', receivedAt: '' }, invoice: detail.invoice, replayed: true });
    backend.expectOne('/api/invoices/inv-1').flush(detail);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('already recorded');
  });

  it('uses a new key for the next payment after a success', () => {
    const { backend, page } = setup();
    const form = (page as unknown as { payment: { setValue(v: unknown): void } }).payment;

    form.setValue({ amount: 100, reference: '' });
    page.pay();
    const first = backend.expectOne((r) => r.url.endsWith('/payments'));
    first.flush({ payment: { id: 'p', invoiceId: 'inv-1', amount: 100, reference: 'PAY-1', receivedAt: '' }, invoice: detail.invoice, replayed: false });
    backend.expectOne('/api/invoices/inv-1').flush(detail);

    form.setValue({ amount: 50, reference: '' });
    page.pay();
    const second = backend.expectOne((r) => r.url.endsWith('/payments'));

    expect(second.request.headers.get('Idempotency-Key')).not.toBe(first.request.headers.get('Idempotency-Key'));
  });
});
