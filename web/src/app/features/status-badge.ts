import { Component, computed, input } from '@angular/core';
import { InvoiceStatus } from '../core/models';

@Component({
  selector: 'app-status-badge',
  template: `<span class="status" [class]="css()">{{ label() }}</span>`,
})
export class StatusBadge {
  readonly status = input.required<InvoiceStatus>();
  readonly overdue = input(false);

  protected readonly label = computed(() =>
    this.overdue() ? 'Overdue' : this.status() === 'PartiallyPaid' ? 'Partially paid' : this.status(),
  );
  protected readonly css = computed(() => 'status ' + (this.overdue() ? 'overdue' : this.status().toLowerCase()));
}
