import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, effect, inject, input, signal } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService, describeError } from '../core/api';
import { AuthService } from '../core/auth';
import { InvoiceDetail } from '../core/models';
import { StatusBadge } from './status-badge';

@Component({
  selector: 'app-invoice-detail',
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, DatePipe, StatusBadge],
  template: `
    <a routerLink="/invoices" class="back">← Invoices</a>
    @if (detail(); as d) {
      <div class="page-head">
        <h1>{{ d.invoice.number }} <app-status-badge [status]="d.invoice.status" [overdue]="d.invoice.isOverdue" /></h1>
        @if (auth.canWrite() && d.invoice.status === 'Open') {
          <button type="button" class="secondary" (click)="cancel()">Cancel invoice</button>
        }
      </div>
      <dl class="facts">
        <div><dt>Account</dt><dd>{{ d.invoice.accountName }}</dd></div>
        <div><dt>Amount</dt><dd>{{ d.invoice.amount | currency: d.currency }}</dd></div>
        <div><dt>Fee</dt><dd>{{ d.invoice.fee | currency: d.currency }}</dd></div>
        <div><dt>Total</dt><dd>{{ d.invoice.total | currency: d.currency }}</dd></div>
        <div><dt>Paid</dt><dd>{{ d.invoice.amountPaid | currency: d.currency }}</dd></div>
        <div><dt>Balance</dt><dd class="strong">{{ d.invoice.balance | currency: d.currency }}</dd></div>
        <div><dt>Due</dt><dd [class.overdue]="d.invoice.isOverdue">{{ d.invoice.dueDate | date: 'mediumDate' }}</dd></div>
      </dl>

      <div class="two-col">
        <section class="card">
          <h2>Payments</h2>
          <table class="compact">
            <thead><tr><th>Reference</th><th>Received</th><th class="num">Amount</th></tr></thead>
            <tbody>
              @for (p of d.payments; track p.id) {
                <tr><td><code>{{ p.reference }}</code></td><td>{{ p.receivedAt | date: 'medium' }}</td><td class="num">{{ p.amount | currency: d.currency }}</td></tr>
              } @empty {
                <tr><td colspan="3" class="muted">No payments yet.</td></tr>
              }
            </tbody>
          </table>
        </section>

        @if (auth.canWrite() && d.invoice.balance > 0 && d.invoice.status !== 'Cancelled') {
          <form class="card" [formGroup]="payment" (ngSubmit)="pay()">
            <h2>Record payment</h2>
            <label>
              Amount
              <input type="number" step="0.01" formControlName="amount" />
            </label>
            <button type="button" class="link" (click)="payment.controls.amount.setValue(d.invoice.balance)">
              Pay full balance ({{ d.invoice.balance | currency: d.currency }})
            </button>
            <label>
              Bank reference (optional)
              <input formControlName="reference" maxlength="64" placeholder="e.g. BANK-12345" />
            </label>
            @if (message(); as m) {
              <p [class]="m.kind" role="status">{{ m.text }}</p>
            }
            <button type="submit" [disabled]="payment.invalid || saving()">{{ saving() ? 'Saving…' : 'Record payment' }}</button>
            <p class="hint">
              Each submission carries an Idempotency-Key, so a retry after a timeout or double click
              can never record the payment twice.
            </p>
          </form>
        }
      </div>
    } @else if (loadError()) {
      <p class="error" role="alert">{{ loadError() }}</p>
    } @else {
      <p class="muted">Loading…</p>
    }
  `,
})
export class InvoiceDetailPage {
  private readonly api = inject(ApiService);
  protected readonly auth = inject(AuthService);

  /** Route parameter, bound via withComponentInputBinding(). */
  readonly id = input.required<string>();

  protected readonly detail = signal<InvoiceDetail | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly saving = signal(false);
  protected readonly message = signal<{ kind: 'ok' | 'error'; text: string } | null>(null);
  protected readonly payment = inject(NonNullableFormBuilder).group({
    amount: [null as number | null, [Validators.required, Validators.min(0.01)]],
    reference: [''],
  });

  /** One key per payment attempt; it is only renewed after the server has accepted the payment. */
  private idempotencyKey = crypto.randomUUID();

  constructor() {
    effect(() => this.load(this.id()));
  }

  pay(): void {
    const { amount, reference } = this.payment.getRawValue();
    this.saving.set(true);
    this.message.set(null);
    this.api.recordPayment(this.id(), this.idempotencyKey, { amount: amount!, reference: reference || null }).subscribe({
      next: (result) => {
        this.idempotencyKey = crypto.randomUUID();
        this.payment.reset();
        this.saving.set(false);
        this.message.set({
          kind: 'ok',
          text: result.replayed
            ? `This payment was already recorded (${result.payment.reference}); nothing was charged twice.`
            : `Payment ${result.payment.reference} recorded.`,
        });
        this.load(this.id());
      },
      error: (e) => {
        // Keep the same key: if the first request actually reached the server, the retry is deduplicated.
        this.saving.set(false);
        this.message.set({ kind: 'error', text: describeError(e) });
      },
    });
  }

  cancel(): void {
    if (!confirm('Cancel this invoice? It can no longer be paid.')) return;
    this.api.cancelInvoice(this.id()).subscribe({
      next: () => this.load(this.id()),
      error: (e) => this.message.set({ kind: 'error', text: describeError(e) }),
    });
  }

  private load(id: string): void {
    this.api.invoice(id).subscribe({
      next: (d) => this.detail.set(d),
      error: (e) => this.loadError.set(describeError(e)),
    });
  }
}
