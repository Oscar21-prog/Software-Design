// TypeScript models matching EBank.Aml.Application DTOs (spec §11.8.2).

export type AlertStatus = 'NEW' | 'IN_CASE' | 'CLOSED';
export type AlertReason = 'RULE_MATCH' | 'SCREENING_FAILED';
export type CaseStatus = 'IN_REVIEW' | 'CLOSED_FALSE_POSITIVE' | 'CLOSED_REPORTED';

export interface AlertQueueItemDto {
  id: string;
  riskScore: number;
  status: AlertStatus;
  reason: AlertReason;
  source: 'PAYMENT' | 'CARD';
  customerId: string;
  customerName: string;
  ruleCodes: string[];
  amount: string;
  currency: string;
  held: boolean;
  createdAt: string;
  caseId: string | null;
}

export interface AlertQueuePageDto {
  items: AlertQueueItemDto[];
  page: number;
  size: number;
  totalItems: number;
}

export interface AmlCaseDto {
  id: string;
  customerId: string;
  assignedEmployeeId: string;
  status: CaseStatus;
  comment: string | null;
  openedAt: string;
  closedAt: string | null;
}

export interface MatchedRuleDto {
  code: string;
  name: string;
  weight: number;
}

export interface CaseAlertDetailDto {
  id: string;
  riskScore: number;
  reason: AlertReason;
  held: boolean;
  rules: MatchedRuleDto[];
}

export interface CaseTransactionDetailDto {
  id: string;
  source: 'PAYMENT' | 'CARD';
  amount: string;
  currency: string;
  amountEur: string;
  counterpartyName: string | null;
  counterpartyIban: string | null;
  counterpartyCountry: string | null;
  status: string;
  createdAt: string;
}

export interface CaseCustomerDetailDto {
  id: string;
  name: string;
  type: 'INDIVIDUAL' | 'LEGAL_ENTITY';
  kycRiskLevel: 'LOW' | 'MEDIUM' | 'HIGH' | null;
  customerSince: string | null;
}

export interface EarlierCaseDto {
  id: string;
  status: CaseStatus;
  closedAt: string | null;
}

export interface DailyOutgoingHistoryDto {
  date: string;
  totalOutgoingAmountEur: string;
}

export interface CustomerTransactionSummaryDto {
  id: string;
  createdAt: string;
  direction: 'INCOMING' | 'OUTGOING';
  amount: string;
  currency: string;
  counterpartyName: string | null;
  status: string;
}

export interface CaseAuditEntryDto {
  time: string;
  employeeId: string;
  employeeName: string;
  action: string;
  oldValue: string | null;
  newValue: string | null;
}

export interface AmlCaseDetailsDto extends AmlCaseDto {
  alerts: CaseAlertDetailDto[];
  transaction: CaseTransactionDetailDto | null;
  customer: CaseCustomerDetailDto;
  earlierCases: EarlierCaseDto[];
  history: DailyOutgoingHistoryDto[];
  transactions: CustomerTransactionSummaryDto[];
  audit: CaseAuditEntryDto[];
}

export interface FiuReportResponseDto {
  fiuReportRef: string;
  reportedAt: string;
}

const vilniusDateTimeFormatter = new Intl.DateTimeFormat('lt-LT', {
  timeZone: 'Europe/Vilnius',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
  hour12: false,
});

export function formatVilniusDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return vilniusDateTimeFormatter.format(d);
}

export function formatRelativeAge(iso: string | null | undefined): string {
  if (!iso) return '—';
  const diffMs = Math.max(0, Date.now() - new Date(iso).getTime());
  const mins = Math.floor(diffMs / 60_000);
  if (mins < 1) return '< 1m';
  if (mins < 60) return `${mins}m`;
  const hours = Math.floor(mins / 60);
  if (hours < 24) return `${hours}h ${mins % 60}m`;
  const days = Math.floor(hours / 24);
  return `${days}d ${hours % 24}h`;
}
