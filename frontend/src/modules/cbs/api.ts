import { apiFetch, getAccessToken } from '../../shared/api/httpClient';

// Types of the CBS + Payments API (spec §8.10.1). Money is a string with two decimals.

export type Permission = 'VIEW' | 'CREATE_PAYMENTS' | 'APPROVE_PAYMENTS';
export type MandateRole = 'ACCOUNTANT' | 'DIRECTOR' | 'ADMIN';
export type AccountStatus = 'OPEN' | 'FROZEN' | 'CLOSED';
export type PaymentType = 'INTERNAL' | 'SEPA' | 'SWIFT';
export type TransactionType = 'INTERNAL' | 'SEPA' | 'SWIFT' | 'CARD' | 'CARD_REPAYMENT' | 'LOAN';
export type OtpPurpose = 'PAYMENT' | 'PAYMENT_APPROVAL' | 'MANDATE_CHANGE';

export interface Account {
  id: string; customerId: string; iban: string; currency: string; balance: string; availableBalance: string;
  type: 'CURRENT' | 'SAVINGS'; status: AccountStatus; openedAt: string; permissions: Permission[];
}
export interface AccountDetails { account: Account; settings: { dailyLimit: string; dualSignatureRequired: boolean } }
export interface TransactionRow {
  id: string; createdAt: string; type: TransactionType; status: string; amount: string; currency: string;
  counterpartyName?: string; counterpartyIban?: string; fee?: string; fxRate?: string; purpose?: string;
  paymentId?: string; referenceId?: string;
}
export interface Page<T> { items: T[]; page: number; size: number; total: number }
export interface Payment {
  id: string; sourceAccountId: string; type: PaymentType; beneficiaryName: string; beneficiaryIban: string;
  beneficiaryBic?: string; amount: string; currency: string; purpose: string; fee: string; fxRate?: string;
  totalDebit: string; status: string; transactionStatus?: string; createdAt: string; createdById: string;
  expiresAt?: string; rejectionReason?: string;
}
export interface Beneficiary { id: string; name: string; iban: string; swiftBic?: string }
export interface Mandate { id: string; userId: string; role: MandateRole; permissions: Permission[] }
export interface HistoryFilter { from?: string; to?: string; type?: string; minAmount?: string; maxAmount?: string; q?: string }
export interface AdminAccount {
  account: Account; settings: { dailyLimit: string; dualSignatureRequired: boolean };
  activeHoldCount: number; activeHoldTotal: string;
  auditLog: { occurredAt: string; userId: string; action: string; oldValue?: string; newValue?: string }[];
}

const json = (body: unknown): RequestInit => ({ body: JSON.stringify(body) });
const sca = (token?: string): HeadersInit => (token ? { 'X-SCA-Token': token } : {});

function query(params: Record<string, string | number | undefined>) {
  const q = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => { if (v !== undefined && v !== '') q.set(k, String(v)); });
  const s = q.toString();
  return s ? `?${s}` : '';
}

export const cbsApi = {
  accounts: () => apiFetch<Account[]>('/api/v1/accounts'),
  account: (id: string) => apiFetch<AccountDetails>(`/api/v1/accounts/${id}`),
  openAccount: (type: string, currency: string, customerId?: string) =>
    apiFetch<Account>('/api/v1/accounts', { method: 'POST', ...json({ type, currency, customerId }) }),
  history: (id: string, f: HistoryFilter, page: number) =>
    apiFetch<Page<TransactionRow>>(`/api/v1/accounts/${id}/transactions${query({ ...f, page, size: 50 })}`),

  /** Downloads the statement with the access token and saves it as a file. */
  async statement(id: string, f: HistoryFilter, format: 'csv' | 'pdf') {
    const res = await fetch(`/api/v1/accounts/${id}/statement${query({ ...f, format })}`, {
      headers: { Authorization: `Bearer ${getAccessToken() ?? ''}` },
    });
    if (!res.ok) throw new Error((await res.json().catch(() => null))?.error?.message ?? res.statusText);
    const name = /filename="?([^";]+)"?/.exec(res.headers.get('Content-Disposition') ?? '')?.[1] ?? `statement.${format}`;
    const url = URL.createObjectURL(await res.blob());
    const a = document.createElement('a');
    a.href = url; a.download = name; a.click();
    URL.revokeObjectURL(url);
  },

  createPayment: (body: Record<string, unknown>) =>
    apiFetch<Payment>('/api/v1/payments', {
      method: 'POST', headers: { 'Idempotency-Key': crypto.randomUUID() }, ...json(body),
    }),
  submitPayment: (id: string, scaToken?: string) =>
    apiFetch<Payment>(`/api/v1/payments/${id}/submit`, { method: 'POST', headers: sca(scaToken) }),
  payments: (status?: string, accountId?: string) =>
    apiFetch<Page<Payment>>(`/api/v1/payments${query({ status, accountId })}`),
  approve: (id: string, scaToken: string) =>
    apiFetch<Payment>(`/api/v1/payments/${id}/approve`, { method: 'POST', headers: sca(scaToken) }),
  reject: (id: string, reason: string) =>
    apiFetch<Payment>(`/api/v1/payments/${id}/reject`, { method: 'POST', ...json({ reason }) }),

  beneficiaries: (q?: string) => apiFetch<Beneficiary[]>(`/api/v1/beneficiaries${query({ q })}`),
  saveBeneficiary: (b: Omit<Beneficiary, 'id'>, id?: string) =>
    apiFetch<Beneficiary>(id ? `/api/v1/beneficiaries/${id}` : '/api/v1/beneficiaries', { method: id ? 'PUT' : 'POST', ...json(b) }),
  deleteBeneficiary: (id: string) => apiFetch<void>(`/api/v1/beneficiaries/${id}`, { method: 'DELETE' }),

  mandates: (accountId: string) => apiFetch<Mandate[]>(`/api/v1/accounts/${accountId}/mandates`),
  replaceMandates: (accountId: string, dualSignatureRequired: boolean, mandates: Omit<Mandate, 'id'>[], scaToken: string) =>
    apiFetch<Mandate[]>(`/api/v1/accounts/${accountId}/mandates`, {
      method: 'PUT', headers: sca(scaToken), ...json({ dualSignatureRequired, mandates }),
    }),

  /** One-time code for an operation (F6): create the challenge, then verify the code to get a scaToken. */
  createChallenge: (purpose: OtpPurpose, referenceId: string) =>
    apiFetch<{ challengeId: string }>('/api/v1/sca/challenges', { method: 'POST', ...json({ purpose, referenceId }) }),
  verifyChallenge: (challengeId: string, code: string) =>
    apiFetch<{ scaToken: string }>(`/api/v1/sca/challenges/${challengeId}/verify`, { method: 'POST', ...json({ code }) }),

  adminFind: (iban: string) => apiFetch<AdminAccount>(`/api/v1/admin/accounts${query({ iban })}`),
  adminGet: (id: string) => apiFetch<AdminAccount>(`/api/v1/admin/accounts/${id}`),
  adminStatus: (id: string, status: AccountStatus, reason: string) =>
    apiFetch<Account>(`/api/v1/admin/accounts/${id}/status`, { method: 'PATCH', ...json({ status, reason }) }),
  adminLimit: (id: string, dailyLimit: string, reason: string) =>
    apiFetch(`/api/v1/admin/accounts/${id}/settings`, { method: 'PATCH', ...json({ dailyLimit, reason }) }),
};

/** BR-01 on blur: country length table and mod-97, same rule as the server. */
const IBAN_LENGTHS: Record<string, number> = {
  AD: 24, AT: 20, BE: 16, BG: 22, CH: 21, CY: 28, CZ: 24, DE: 22, DK: 18, EE: 20, ES: 24, FI: 18, FR: 27, GB: 22,
  GI: 23, GR: 27, HR: 21, HU: 28, IE: 22, IS: 26, IT: 27, LI: 21, LT: 20, LU: 20, LV: 21, MC: 27, MT: 31, NL: 18,
  NO: 15, PL: 28, PT: 25, RO: 24, SE: 24, SI: 19, SK: 24, SM: 27, VA: 22, AE: 23, GE: 22, IL: 23, SA: 24, TR: 26, UA: 29,
};
export function isValidIban(value: string): boolean {
  const v = value.replace(/\s/g, '').toUpperCase();
  if (!/^[A-Z]{2}\d{2}[A-Z0-9]+$/.test(v) || IBAN_LENGTHS[v.slice(0, 2)] !== v.length) return false;
  const digits = (v.slice(4) + v.slice(0, 4)).replace(/[A-Z]/g, (c) => String(c.charCodeAt(0) - 55));
  let rest = 0;
  for (const d of digits) rest = (rest * 10 + Number(d)) % 97;
  return rest === 1;
}

export const isAmount = (v: string) => /^\d+(\.\d{1,2})?$/.test(v) && Number(v) > 0;
export const fmtDate = (iso: string) => new Date(iso).toLocaleString('lt-LT', { timeZone: 'Europe/Vilnius' });
export const shortId = (id: string) => id.slice(0, 8);
