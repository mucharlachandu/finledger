import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { catchError, of, startWith, Subject, switchMap } from 'rxjs';
import { ApiService, describeError } from '../core/api';
import { OutboxMessage, OutboxStatus } from '../core/models';

@Component({
  selector: 'app-outbox',
  imports: [ReactiveFormsModule, DatePipe],
  template: `
    <h1>Event outbox</h1>
    <p class="muted">
      Domain events are written in the same transaction as the change, then delivered by a background worker
      with exponential backoff. Messages that keep failing are dead-lettered here for review and replay.
    </p>
    <div class="filters">
      <select [formControl]="status" aria-label="Status">
        <option value="">All</option>
        <option value="Pending">Pending</option>
        <option value="Processed">Processed</option>
        <option value="DeadLettered">Dead-lettered</option>
      </select>
      <button type="button" class="secondary" (click)="refresh$.next()">Refresh</button>
    </div>
    @if (error()) {
      <p class="error" role="alert">{{ error() }}</p>
    }
    <table>
      <thead><tr><th>Type</th><th>Status</th><th>Attempts</th><th>Occurred</th><th>Last error</th><th></th></tr></thead>
      <tbody>
        @for (m of messages(); track m.id) {
          <tr>
            <td><code>{{ m.type }}</code></td>
            <td><span class="status" [class]="'status ' + m.status.toLowerCase()">{{ m.status }}</span></td>
            <td>{{ m.attempts }}</td>
            <td>{{ m.occurredAt | date: 'short' }}</td>
            <td class="muted">{{ m.lastError }}</td>
            <td>
              @if (m.status === 'DeadLettered') {
                <button type="button" class="secondary" (click)="replay(m)">Replay</button>
              }
            </td>
          </tr>
        } @empty {
          <tr><td colspan="6" class="muted">No messages.</td></tr>
        }
      </tbody>
    </table>
  `,
})
export class OutboxPage {
  private readonly api = inject(ApiService);
  protected readonly status = new FormControl<OutboxStatus | ''>('', { nonNullable: true });
  protected readonly messages = signal<OutboxMessage[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly refresh$ = new Subject<void>();

  constructor() {
    this.refresh$
      .pipe(
        startWith(undefined),
        switchMap(() => this.api.outbox(this.status.value).pipe(catchError((e) => (this.error.set(describeError(e)), of([]))))),
        takeUntilDestroyed(),
      )
      .subscribe((m) => this.messages.set(m));
    this.status.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => this.refresh$.next());
  }

  replay(message: OutboxMessage): void {
    this.api.replay(message.id).subscribe({
      next: () => this.refresh$.next(),
      error: (e) => this.error.set(describeError(e)),
    });
  }
}
