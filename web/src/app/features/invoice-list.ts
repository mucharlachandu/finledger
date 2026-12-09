import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, inject, input, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { catchError, debounceTime, distinctUntilChanged, map, merge, of, startWith, Subject, switchMap, tap } from 'rxjs';
import { ApiService, describeError } from '../core/api';
import { AuthService } from '../core/auth';
import { InvoiceStatus, InvoiceSummary, PagedResult } from '../core/models';
import { StatusBadge } from './status-badge';

@Component({
  selector: 'app-invoice-list',
  imports: [ReactiveFormsModule, RouterLink, CurrencyPipe, DatePipe, StatusBadge],
  template: `
    <div class="page-head">
      <h1>Invoices</h1>
      @if (auth.canWrite()) {
        <a class="button" routerLink="/invoices/new">New invoice</a>
      }
    </div>

    <form class="filters" [formGroup]="filters">
      <input type="search" formControlName="search" placeholder="Search number or account…" aria-label="Search" />
      <select formControlName="status" aria-label="Status">
        <option value="">All statuses</option>
        @for (s of statuses; track s) {
          <option [value]="s">{{ s }}</option>
        }
      </select>
      <label class="inline"><input type="checkbox" formControlName="overdueOnly" /> Overdue only</label>
    </form>

    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }

    <table [class.loading]="loading()">
      <thead>
        <tr>
          <th>Number</th><th>Account</th><th class="num">Total</th><th class="num">Balance</th><th>Due</th><th>Status</th>
        </tr>
      </thead>
      <tbody>
        @for (inv of result()?.items; track inv.id) {
          <tr>
            <td><a [routerLink]="['/invoices', inv.id]">{{ inv.number }}</a></td>
            <td>{{ inv.accountName }}</td>
            <td class="num">{{ inv.total | currency }}</td>
            <td class="num">{{ inv.balance | currency }}</td>
            <td [class.overdue]="inv.isOverdue">{{ inv.dueDate | date: 'mediumDate' }}</td>
            <td><app-status-badge [status]="inv.status" [overdue]="inv.isOverdue" /></td>
          </tr>
        } @empty {
          <tr><td colspan="6" class="muted">{{ loading() ? 'Loading…' : 'No invoices match these filters.' }}</td></tr>
        }
      </tbody>
    </table>

    @if (result(); as r) {
      <div class="pager">
        <button type="button" (click)="goTo(r.page - 1)" [disabled]="r.page <= 1">Previous</button>
        <span>Page {{ r.page }} of {{ r.totalPages || 1 }} · {{ r.totalCount }} invoices</span>
        <button type="button" (click)="goTo(r.page + 1)" [disabled]="r.page >= r.totalPages">Next</button>
      </div>
    }
  `,
})
export class InvoiceListPage implements OnInit {
  private readonly api = inject(ApiService);
  protected readonly auth = inject(AuthService);

  /** Bound from the ?overdue=true query parameter (dashboard link). */
  readonly overdue = input<string>();

  protected readonly statuses: InvoiceStatus[] = ['Open', 'PartiallyPaid', 'Paid', 'Cancelled'];
  protected readonly filters = inject(NonNullableFormBuilder).group({
    search: [''],
    status: ['' as InvoiceStatus | ''],
    overdueOnly: [false],
  });
  protected readonly result = signal<PagedResult<InvoiceSummary> | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);

  private readonly page$ = new Subject<number>();

  constructor() {
    // Filter changes reset to page 1; search typing is debounced. switchMap cancels the in-flight
    // request when a newer one starts, so a slow old response can never overwrite a newer one.
    const filters$ = this.filters.valueChanges.pipe(
      startWith(this.filters.getRawValue()),
      map(() => this.filters.getRawValue()),
      debounceTime(300),
      distinctUntilChanged((a, b) => JSON.stringify(a) === JSON.stringify(b)),
      map((f) => ({ ...f, page: 1 })),
    );
    const paging$ = this.page$.pipe(map((page) => ({ ...this.filters.getRawValue(), page })));

    merge(filters$, paging$)
      .pipe(
        tap(() => {
          this.loading.set(true);
          this.error.set(null);
        }),
        switchMap((query) =>
          this.api.invoices({ ...query, pageSize: 10 }).pipe(
            catchError((e) => {
              this.error.set(describeError(e));
              return of(null);
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((result) => {
        if (result) this.result.set(result);
        this.loading.set(false);
      });
  }

  ngOnInit(): void {
    if (this.overdue() === 'true') this.filters.controls.overdueOnly.setValue(true);
  }

  goTo(page: number): void {
    this.page$.next(page);
  }
}
