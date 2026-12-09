import { Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from './core/auth';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    @if (auth.user(); as user) {
      <header class="topbar">
        <a class="brand" routerLink="/">FinLedger</a>
        <nav>
          <a routerLink="/dashboard" routerLinkActive="active">Dashboard</a>
          <a routerLink="/invoices" routerLinkActive="active">Invoices</a>
          <a routerLink="/reconciliation" routerLinkActive="active">Reconciliation</a>
          @if (auth.isAdmin()) {
            <a routerLink="/admin/outbox" routerLinkActive="active">Event outbox</a>
          }
        </nav>
        <span class="user">
          {{ user.username }} <span class="badge">{{ user.role }}</span>
          <button type="button" class="link" (click)="auth.logout()">Sign out</button>
        </span>
      </header>
    }
    <main>
      <router-outlet />
    </main>
  `,
})
export class App {
  protected readonly auth = inject(AuthService);
}
