import { CurrencyPipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { map } from 'rxjs';
import { ApiService, describeError, todayIso } from '../core/api';
import { ReconciliationOutcome, ReconciliationReport } from '../core/models';
import { parseStatement } from '../core/statement-parser';

const SAMPLE = `reference,amount,date
BANK-5000,1234.56,${todayIso()}
BANK-9999,250.00,${todayIso()}`;

@Component({
  selector: 'app-reconciliation',
  imports: [ReactiveFormsModule, CurrencyPipe],
  template: `
    <h1>Bank reconciliation</h1>
    <p class="muted">
      Paste a bank statement export (CSV: reference, amount, date). Each line is matched against payments
      recorded in the ledger for the period, and every break is listed.
    </p>

    <form class="card" [formGroup]="form" (ngSubmit)="run()">
      <div class="row">
        <label>From <input type="date" formControlName="from" /></label>
        <label>To <input type="date" formControlName="to" /></label>
        <label class="inline">
          <input type="file" accept=".csv,text/csv" (change)="loadFile($event)" /> or upload a CSV
        </label>
        <button type="button" class="secondary" (click)="loadLedger()" [disabled]="loadingLedger()">
          {{ loadingLedger() ? 'Loading…' : 'Load ledger payments for this period' }}
        </button>
      </div>
      <label>
        Statement
        <textarea formControlName="csv" rows="8" spellcheck="false"></textarea>
      </label>
      @for (e of parsed().errors; track e) {
        <p class="error">{{ e }}</p>
      }
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      <button type="submit" [disabled]="form.invalid || parsed().errors.length > 0 || running()">
        {{ running() ? 'Reconciling…' : 'Reconcile ' + parsed().lines.length + ' lines' }}
      </button>
    </form>

    @if (report(); as r) {
      <div class="tiles">
        <div class="tile ok"><span class="label">Matched</span><span class="value">{{ r.matched }}</span></div>
        <div class="tile" [class.bad]="r.breaks > 0"><span class="label">Breaks</span><span class="value">{{ r.breaks }}</span></div>
        <div class="tile"><span class="label">Ledger total</span><span class="value">{{ r.ledgerTotal | currency }}</span></div>
        <div class="tile"><span class="label">Statement total</span><span class="value">{{ r.statementTotal | currency }}</span></div>
        <div class="tile" [class.bad]="r.difference !== 0"><span class="label">Difference</span><span class="value">{{ r.difference | currency }}</span></div>
      </div>
      <table>
        <thead><tr><th>Reference</th><th>Outcome</th><th class="num">Ledger</th><th class="num">Statement</th><th>Note</th></tr></thead>
        <tbody>
          @for (item of r.items; track $index) {
            <tr>
              <td><code>{{ item.reference }}</code></td>
              <td><span class="status" [class]="'status ' + outcomeCss[item.outcome]">{{ outcomeLabel[item.outcome] }}</span></td>
              <td class="num">{{ item.ledgerAmount | currency }}</td>
              <td class="num">{{ item.statementAmount | currency }}</td>
              <td class="muted">{{ item.note }}</td>
            </tr>
          }
        </tbody>
      </table>
    }
  `,
})
export class ReconciliationPage {
  private readonly api = inject(ApiService);

  protected readonly form = inject(NonNullableFormBuilder).group({
    from: [todayIso(-30), Validators.required],
    to: [todayIso(), Validators.required],
    csv: [SAMPLE, Validators.required],
  });
  private readonly csv = toSignal(this.form.controls.csv.valueChanges.pipe(map((v) => v ?? '')), {
    initialValue: SAMPLE,
  });
  protected readonly parsed = computed(() => parseStatement(this.csv()));
  protected readonly report = signal<ReconciliationReport | null>(null);
  protected readonly running = signal(false);
  protected readonly loadingLedger = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly outcomeLabel: Record<ReconciliationOutcome, string> = {
    Matched: 'Matched',
    AmountMismatch: 'Amount mismatch',
    MissingInLedger: 'Not in ledger',
    MissingInStatement: 'Not on statement',
  };
  protected readonly outcomeCss: Record<ReconciliationOutcome, string> = {
    Matched: 'paid',
    AmountMismatch: 'overdue',
    MissingInLedger: 'partiallypaid',
    MissingInStatement: 'partiallypaid',
  };

  loadFile(event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0];
    if (file) void file.text().then((text) => this.form.controls.csv.setValue(text));
  }

  /**
   * Fills the statement with the ledger's own payments for the period. Reconciling it unchanged gives zero
   * breaks; editing an amount or deleting a row shows how each kind of break is reported.
   */
  loadLedger(): void {
    const { from, to } = this.form.getRawValue();
    this.loadingLedger.set(true);
    this.error.set(null);
    this.api.ledgerCsv(from, to).subscribe({
      next: (csv) => {
        this.form.controls.csv.setValue(csv.trimEnd());
        this.report.set(null);
        this.loadingLedger.set(false);
      },
      error: (e) => {
        this.error.set(describeError(e));
        this.loadingLedger.set(false);
      },
    });
  }

  run(): void {
    const { from, to } = this.form.getRawValue();
    this.running.set(true);
    this.error.set(null);
    this.api.reconcile(from, to, this.parsed().lines).subscribe({
      next: (r) => {
        this.report.set(r);
        this.running.set(false);
      },
      error: (e) => {
        this.error.set(describeError(e));
        this.running.set(false);
      },
    });
  }
}
