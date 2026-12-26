import { PayrollRunPreviewRow, Payslip } from '../api/api.models';

export function amountInWords(amount: number, currency: string = 'Rupees'): string {
  if (isNaN(amount) || amount === 0) return 'Zero ' + currency + ' Only';
  const val = Math.round(amount);
  const ones = [
    '', 'One', 'Two', 'Three', 'Four', 'Five', 'Six', 'Seven', 'Eight', 'Nine', 'Ten',
    'Eleven', 'Twelve', 'Thirteen', 'Fourteen', 'Fifteen', 'Sixteen', 'Seventeen', 'Eighteen', 'Nineteen'
  ];
  const tens = ['', '', 'Twenty', 'Thirty', 'Forty', 'Fifty', 'Sixty', 'Seventy', 'Eighty', 'Ninety'];

  function convertTwoDigits(n: number): string {
    if (n < 20) return ones[n];
    return tens[Math.floor(n / 10)] + (n % 10 !== 0 ? ' ' + ones[n % 10] : '');
  }

  function convertThreeDigits(n: number): string {
    const h = Math.floor(n / 100);
    const rest = n % 100;
    let res = '';
    if (h > 0) res += ones[h] + ' Hundred';
    if (rest > 0) res += (res ? ' ' : '') + convertTwoDigits(rest);
    return res;
  }

  let n = Math.abs(val);
  const parts: string[] = [];
  const crore = Math.floor(n / 10000000);
  n %= 10000000;
  const lakh = Math.floor(n / 100000);
  n %= 100000;
  const thousand = Math.floor(n / 1000);
  n %= 1000;
  const remainder = n;

  if (crore > 0) parts.push(convertThreeDigits(crore) + ' Crore');
  if (lakh > 0) parts.push(convertThreeDigits(lakh) + ' Lakh');
  if (thousand > 0) parts.push(convertThreeDigits(thousand) + ' Thousand');
  if (remainder > 0) parts.push(convertThreeDigits(remainder));

  return (parts.join(' ') + ' ' + currency + ' Only').trim();
}

const cents = (value: number): number => Math.round((value + Number.EPSILON) * 100) / 100;

/** Recalculates a row of the payroll run screen after an edit. Mirrors CalculatePay in PayrollService.cs. */
export function recalculatePreviewRow(row: PayrollRunPreviewRow, deductUnrecordedDays: boolean): PayrollRunPreviewRow {
  const share = row.monthDays > 0 ? row.employedDays / row.monthDays : 1;
  const basic = cents(row.basicSalary * share);
  const allowances = cents(row.allowances * share);
  const lossOfPayDays = row.unpaidLeaveDays + row.absentDays + (deductUnrecordedDays ? row.noRecordDays : 0);
  const unpaidDeduction = row.monthDays > 0 ? Math.min(basic, cents((lossOfPayDays * row.basicSalary) / row.monthDays)) : 0;
  const base = basic - unpaidDeduction + (row.percentageBase.toLowerCase() === 'basic' ? 0 : allowances);
  const fixedAmount = row.deductionType === 'Amount' && !(row.reductionPercent > 0);
  const groupReductionAmount = fixedAmount ? row.deductionAmount : cents((base * row.reductionPercent) / 100);
  const gross = cents(basic + allowances + row.bonus);
  const totalDeductions = Math.min(gross, cents(unpaidDeduction + groupReductionAmount + row.extraDeductions));
  return { ...row, lossOfPayDays, unpaidDeduction, groupReductionAmount, totalDeductions, netSalary: cents(gross - totalDeductions) };
}

type SlipAmounts = Pick<Payslip, 'basicSalary' | 'allowances' | 'deductions' | 'unpaidDays' | 'unpaidDeduction'>;

export function payslipEarnings(slip: SlipAmounts): [string, number][] {
  return [['Basic Salary', slip.basicSalary], ...(slip.allowances > 0 ? [['Allowances & Bonus', slip.allowances] as [string, number]] : [])];
}

/** Splits loss of pay from the rest. Payslips made before the split was stored show one line. */
export function payslipDeductions(slip: SlipAmounts): [string, number][] {
  const lossOfPay = slip.unpaidDeduction ?? 0;
  const other = cents(slip.deductions - lossOfPay);
  const lines: [string, number][] = [];
  if (lossOfPay > 0) lines.push([`Loss of Pay (${slip.unpaidDays ?? 0} day${slip.unpaidDays === 1 ? '' : 's'})`, lossOfPay]);
  if (other > 0) lines.push([lossOfPay > 0 ? 'Other Deductions' : 'Deductions', other]);
  return lines;
}
