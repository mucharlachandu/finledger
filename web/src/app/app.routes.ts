import { Routes } from '@angular/router';
import { authGuard, roleGuard } from './core/auth';

// Every feature is lazy loaded, so the initial bundle only contains the shell and the guards.
export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./features/login').then((m) => m.LoginPage), title: 'Sign in' },
  {
    path: '',
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      { path: 'dashboard', loadComponent: () => import('./features/dashboard').then((m) => m.DashboardPage), title: 'Dashboard' },
      { path: 'invoices', loadComponent: () => import('./features/invoice-list').then((m) => m.InvoiceListPage), title: 'Invoices' },
      {
        path: 'invoices/new',
        canActivate: [roleGuard('operator', 'admin')],
        loadComponent: () => import('./features/invoice-new').then((m) => m.InvoiceNewPage),
        title: 'New invoice',
      },
      {
        path: 'invoices/:id',
        loadComponent: () => import('./features/invoice-detail').then((m) => m.InvoiceDetailPage),
        title: 'Invoice',
      },
      {
        path: 'reconciliation',
        loadComponent: () => import('./features/reconciliation').then((m) => m.ReconciliationPage),
        title: 'Reconciliation',
      },
      {
        path: 'admin/outbox',
        canActivate: [roleGuard('admin')],
        loadComponent: () => import('./features/outbox').then((m) => m.OutboxPage),
        title: 'Event outbox',
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
