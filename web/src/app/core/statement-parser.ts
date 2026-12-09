import { StatementLine } from './models';

export interface ParseResult {
  lines: StatementLine[];
  errors: string[];
}

/**
 * Parses a bank statement export in CSV form: reference,amount,date (header row optional).
 * Reports every bad row instead of stopping at the first, so the user can fix the file in one pass.
 */
export function parseStatement(csv: string): ParseResult {
  const lines: StatementLine[] = [];
  const errors: string[] = [];

  csv
    .split(/\r?\n/)
    .map((row) => row.trim())
    .forEach((row, index) => {
      const rowNumber = index + 1;
      if (!row || row.startsWith('#')) return;

      const [reference, rawAmount, rawDate, ...rest] = row.split(',').map((cell) => cell.trim());
      if (index === 0 && /^reference$/i.test(reference)) return; // header

      if (rest.length > 0 || rawDate === undefined) {
        errors.push(`Row ${rowNumber}: expected 3 columns (reference,amount,date).`);
        return;
      }
      const amount = Number(rawAmount.replace(/[$\s]/g, ''));
      if (!reference) errors.push(`Row ${rowNumber}: reference is empty.`);
      else if (!rawAmount || Number.isNaN(amount)) errors.push(`Row ${rowNumber}: "${rawAmount}" is not a valid amount.`);
      else if (!/^\d{4}-\d{2}-\d{2}$/.test(rawDate)) errors.push(`Row ${rowNumber}: date must be YYYY-MM-DD.`);
      else lines.push({ reference, amount: Math.round(amount * 100) / 100, valueDate: rawDate });
    });

  return { lines, errors };
}
