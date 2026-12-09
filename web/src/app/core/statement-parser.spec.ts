import { parseStatement } from './statement-parser';

describe('parseStatement', () => {
  it('parses rows and skips the header, blank lines and comments', () => {
    const result = parseStatement(`reference,amount,date

# exported from bank portal
BANK-1, 100.50 ,2026-01-15
BANK-2,$2000,2026-01-16`);

    expect(result.errors).toEqual([]);
    expect(result.lines).toEqual([
      { reference: 'BANK-1', amount: 100.5, valueDate: '2026-01-15' },
      { reference: 'BANK-2', amount: 2000, valueDate: '2026-01-16' },
    ]);
  });

  it('reports every bad row with its row number', () => {
    const result = parseStatement(`BANK-1,abc,2026-01-15
,10,2026-01-15
BANK-3,10,15/01/2026
BANK-4,10`);

    expect(result.lines).toEqual([]);
    expect(result.errors).toEqual([
      'Row 1: "abc" is not a valid amount.',
      'Row 2: reference is empty.',
      'Row 3: date must be YYYY-MM-DD.',
      'Row 4: expected 3 columns (reference,amount,date).',
    ]);
  });

  it('rounds amounts to cents', () => {
    expect(parseStatement('A,10.005,2026-01-01').lines[0].amount).toBe(10.01);
  });
});
