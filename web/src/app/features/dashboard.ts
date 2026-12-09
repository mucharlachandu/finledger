import { CurrencyPipe } from '@angular/common';
import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, of } from 'rxjs';
import { ApiService } from '../core/api';
import { AuthService } from '../core/auth';

@Component({
  selector: 'app-dashboard',
  imports: [CurrencyPipe, RouterLink],
  template: `
    <h1>Receivables overview</h1>
    @if (data(); as d) {
      <div class="tiles">
        <a class="tile" routerLink="/invoices">
          <span class="label">Outstanding</span>
          <span class="value">{{ d.outstandingBalance | currency }}</span>
          <span class="sub">{{ d.openInvoices }} open invoices</span>
        </a>
        <a class="tile warn" routerLink="/invoices" [queryParams]="{ overdue: true }">
          <span class="label">Overdue</span>
          <span class="value">{{ d.overdueBalance | currency }}</span>
          <span class="sub">{{ d.overdueInvoices }} invoices past due</span>
        </a>
        <div class="tile ok">
          <span class="label">Collected, last 30 days</span>
          <span class="value">{{ d.collectedLast30Days | currency }}</span>
        </div>
        <div class="tile" [class.bad]="d.deadLetteredEvents > 0">
          <span class="label">Event delivery</span>
          <span class="value">{{ d.pendingEvents }} pending</span>
          <span class="sub">
            {{ d.deadLetteredEvents }} dead-lettered
            @if (auth.isAdmin() && d.deadLetteredEvents > 0) {
              · <a routerLink="/admin/outbox">review</a>
            }
          </span>
        </div>
      </div>
    } @else {
      <p class="muted">Loading…</p>
    }
  `,
})
export class DashboardPage {
  protected readonly auth = inject(AuthService);
  protected readonly data = toSignal(inject(ApiService).dashboard().pipe(catchError(() => of(null))));
}
