import { HttpClient, HttpErrorResponse, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  Account,
  Dashboard,
  FeeQuote,
  InvoiceDetail,
  InvoiceQuery,
  InvoiceSummary,
  OutboxMessage,
  OutboxStatus,
  PagedResult,
  ReconciliationReport,
  RecordPaymentResult,
  StatementLine,
} from './models';

/** Typed client for the FinLedger API. Components never build URLs themselves. */
@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);

  dashboard(): Observable<Dashboard> {
    return this.http.get<Dashboard>('/api/dashboard');
  }

  accounts(): Observable<Account[]> {
    return this.http.get<Account[]>('/api/accounts');
  }

  createAccount(body: { name: string; billingEmail: string; currency: string }): Observable<Account> {
    return this.http.post<Account>('/api/accounts', body);
  }

  invoices(query: InvoiceQuery): Observable<PagedResult<InvoiceSummary>> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(query)) {
      if (value !== undefined && value !== null && value !== '' && value !== false) params = params.set(key, String(value));
    }
    return this.http.get<PagedResult<InvoiceSummary>>('/api/invoices', { params });
  }

  invoice(id: string): Observable<InvoiceDetail> {
    return this.http.get<InvoiceDetail>(`/api/invoices/${id}`);
  }

  createInvoice(body: { accountId: string; amount: number; dueDate: string }): Observable<InvoiceSummary> {
    return this.http.post<InvoiceSummary>('/api/invoices', body);
  }

  cancelInvoice(id: string): Observable<InvoiceSummary> {
    return this.http.post<InvoiceSummary>(`/api/invoices/${id}/cancel`, {});
  }

  recordPayment(invoiceId: string, idempotencyKey: string, body: { amount: number; reference?: string | null }) {
    return this.http.post<RecordPaymentResult>(`/api/invoices/${invoiceId}/payments`, body, {
      headers: new HttpHeaders({ 'Idempotency-Key': idempotencyKey }),
    });
  }

  quoteFee(amount: number): Observable<FeeQuote> {
    return this.http.get<FeeQuote>('/api/fees/quote', { params: { amount } });
  }

  reconcile(from: string, to: string, statementLines: StatementLine[]): Observable<ReconciliationReport> {
    return this.http.post<ReconciliationReport>('/api/reconciliations', { from, to, statementLines });
  }

  /** The ledger's payments for a period as CSV text, in the format the reconciliation screen accepts. */
  ledgerCsv(from: string, to: string): Observable<string> {
    return this.http.get('/api/reconciliations/ledger.csv', { params: { from, to }, responseType: 'text' });
  }

  outbox(status?: OutboxStatus | ''): Observable<OutboxMessage[]> {
    return this.http.get<OutboxMessage[]>('/api/admin/outbox', { params: status ? { status } : {} });
  }

  replay(id: string): Observable<OutboxMessage> {
    return this.http.post<OutboxMessage>(`/api/admin/outbox/${id}/replay`, {});
  }
}

/** Turns an RFC 9457 problem-details response into a message a user can act on. */
export function describeError(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'Something went wrong.';
  if (error.status === 0) return 'Cannot reach the server. Check that the API is running.';
  // Text requests (such as CSV downloads) receive the problem details as an unparsed string.
  const body: unknown = typeof error.error === 'string' ? safeParse(error.error) : error.error;
  const problem = body as { title?: string; detail?: string; errors?: Record<string, string[]> } | null;
  if (problem?.errors) return Object.values(problem.errors).flat().join(' ');
  return problem?.detail ?? problem?.title ?? `Request failed (${error.status}).`;
}

export function todayIso(offsetDays = 0): string {
  const d = new Date();
  d.setDate(d.getDate() + offsetDays);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

function safeParse(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}
