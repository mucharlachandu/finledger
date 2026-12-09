import { CurrencyPipe, PercentPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { ApiService, describeError, todayIso } from '../core/api';
import { FeeQuote } from '../core/models';

@Component({
  selector: 'app-invoice-new',
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, PercentPipe],
  template: `
    <a routerLink="/invoices" class="back">← Invoices</a>
    <h1>New invoice</h1>
    <div class="two-col">
      <form class="card" [formGroup]="form" (ngSubmit)="submit()">
        <label>
          Account
          <select formControlName="accountId">
            <option value="" disabled>Select an account…</option>
            @for (a of accounts(); track a.id) {
              <option [value]="a.id">{{ a.name }} ({{ a.currency }})</option>
            }
          </select>
        </label>
        <label>
          Amount
          <input type="number" step="0.01" min="0.01" formControlName="amount" />
          @if (form.controls.amount.touched && form.controls.amount.invalid) {
            <small class="error">Enter an amount between 0.01 and 10,000,000.</small>
          }
        </label>
        <label>
          Due date
          <input type="date" formControlName="dueDate" [min]="today" />
        </label>
        @if (error()) {
          <p class="error" role="alert">{{ error() }}</p>
        }
        <button type="submit" [disabled]="form.invalid || saving()">{{ saving() ? 'Creating…' : 'Create invoice' }}</button>
      </form>

      <aside class="card">
        <h2>Fee preview</h2>
        @if (quote(); as q) {
          <table class="compact">
            <tbody>
              @for (band of q.breakdown; track band.from) {
                <tr>
                  <td>{{ band.from | currency: 'USD' : 'symbol' : '1.0-0' }} – {{ band.to | currency: 'USD' : 'symbol' : '1.0-0' }}</td>
                  <td class="num">{{ band.rate | percent: '1.2-2' }}</td>
                  <td class="num">{{ band.fee | currency }}</td>
                </tr>
              }
            </tbody>
            <tfoot>
              <tr><td colspan="2">Processing fee (min $1, cap $2,500)</td><td class="num">{{ q.fee | currency }}</td></tr>
              <tr><th colspan="2">Invoice total</th><th class="num">{{ q.total | currency }}</th></tr>
            </tfoot>
          </table>
        } @else {
          <p class="muted">Enter an amount to see the tiered fee.</p>
        }
      </aside>
    </div>
  `,
})
export class InvoiceNewPage {
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);

  protected readonly today = todayIso();
  protected readonly accounts = toSignal(this.api.accounts(), { initialValue: [] });
  protected readonly saving = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly quote = signal<FeeQuote | null>(null);

  protected readonly form = inject(NonNullableFormBuilder).group({
    accountId: ['', Validators.required],
    amount: [null as number | null, [Validators.required, Validators.min(0.01), Validators.max(10_000_000)]],
    dueDate: [todayIso(30), Validators.required],
  });

  constructor() {
    // Live fee quote from the server, so the UI never duplicates (and drifts from) the fee rules.
    this.form.controls.amount.valueChanges
      .pipe(
        debounceTime(250),
        distinctUntilChanged(),
        switchMap((amount) =>
          amount && amount > 0 ? this.api.quoteFee(amount).pipe(catchError(() => of(null))) : of(null),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((quote) => this.quote.set(quote));
  }

  submit(): void {
    const { accountId, amount, dueDate } = this.form.getRawValue();
    this.saving.set(true);
    this.error.set(null);
    this.api.createInvoice({ accountId, amount: amount!, dueDate }).subscribe({
      next: (invoice) => void this.router.navigate(['/invoices', invoice.id]),
      error: (e) => {
        this.error.set(describeError(e));
        this.saving.set(false);
      },
    });
  }
}
