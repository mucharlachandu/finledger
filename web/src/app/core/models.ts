export type Role = 'viewer' | 'operator' | 'admin';
export type InvoiceStatus = 'Open' | 'PartiallyPaid' | 'Paid' | 'Cancelled';
export type OutboxStatus = 'Pending' | 'Processed' | 'DeadLettered';
export type ReconciliationOutcome = 'Matched' | 'AmountMismatch' | 'MissingInLedger' | 'MissingInStatement';

export interface TokenResponse {
  accessToken: string;
  expiresAt: string;
  username: string;
  role: Role;
}

export interface Account {
  id: string;
  name: string;
  billingEmail: string;
  currency: string;
  createdAt: string;
}

export interface InvoiceSummary {
  id: string;
  number: string;
  accountId: string;
  accountName: string;
  amount: number;
  fee: number;
  total: number;
  amountPaid: number;
  balance: number;
  dueDate: string;
  status: InvoiceStatus;
  isOverdue: boolean;
}

export interface Payment {
  id: string;
  invoiceId: string;
  amount: number;
  reference: string;
  receivedAt: string;
}

export interface InvoiceDetail {
  invoice: InvoiceSummary;
  currency: string;
  createdAt: string;
  payments: Payment[];
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

export interface InvoiceQuery {
  search?: string;
  status?: InvoiceStatus | '';
  overdueOnly?: boolean;
  page?: number;
  pageSize?: number;
}

export interface RecordPaymentResult {
  payment: Payment;
  invoice: InvoiceSummary;
  replayed: boolean;
}

export interface FeeQuote {
  amount: number;
  fee: number;
  total: number;
  breakdown: { from: number; to: number; rate: number; fee: number }[];
}

export interface Dashboard {
  openInvoices: number;
  overdueInvoices: number;
  outstandingBalance: number;
  overdueBalance: number;
  collectedLast30Days: number;
  pendingEvents: number;
  deadLetteredEvents: number;
}

export interface StatementLine {
  reference: string;
  amount: number;
  valueDate: string;
}

export interface ReconciliationReport {
  items: {
    reference: string;
    outcome: ReconciliationOutcome;
    ledgerAmount: number | null;
    statementAmount: number | null;
    note: string | null;
  }[];
  matched: number;
  breaks: number;
  ledgerTotal: number;
  statementTotal: number;
  difference: number;
}

export interface OutboxMessage {
  id: string;
  type: string;
  status: OutboxStatus;
  attempts: number;
  occurredAt: string;
  nextAttemptAt: string;
  processedAt: string | null;
  lastError: string | null;
}
