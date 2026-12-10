import { getAccessToken } from '../../shared/api/httpClient';

export type CustomerType = 'INDIVIDUAL' | 'LEGAL_ENTITY';
export type CustomerStatus = 'PROSPECT' | 'ONBOARDING' | 'ACTIVE' | 'RESTRICTED' | 'BLOCKED' | 'CLOSED';
export type KycStatus = 'NONE' | 'IN_PROGRESS' | 'APPROVED' | 'REJECTED' | 'EXPIRED';
export type RiskLevel = 'LOW' | 'MEDIUM' | 'HIGH';
export type RepRole = 'DIRECTOR' | 'ACCOUNTANT' | 'PROCURATOR';
export type ConsentPurpose = 'DATA_PROCESSING' | 'MARKETING' | 'E_STATEMENTS';
export type StatusReason =
  | 'KYC_EXPIRED'
  | 'KYC_APPROVED'
  | 'AUTHORITY_REQUEST'
  | 'SUSPECTED_FRAUD'
  | 'CUSTOMER_REQUEST'
  | 'DECEASED'
  | 'OTHER';

export interface AddressDto {
  type: 'RESIDENCE' | 'REGISTERED' | 'MAILING';
  street: string;
  city: string;
  postalCode: string;
  country: string;
}

export interface ConsentItem {
  purpose: ConsentPurpose;
  granted: boolean;
  grantedAt: string;
}

export interface CustomerProfileResponse {
  customerId: string;
  userId: string;
  firstName: string;
  lastName: string;
  personalCode: string | null;
  dateOfBirth: string | null;
  nationality: string | null;
  residenceCountry: string | null;
  address: AddressDto | null;
  email: string;
  phone: string;
  language: 'LT' | 'EN';
  status: CustomerStatus;
  kycStatus: KycStatus;
  version: number;
  consents: ConsentItem[];
}

export interface MyCompanySummary {
  companyCustomerId: string;
  legalName: string;
  registrationNumber: string;
  registrationCountry: string;
  status: CustomerStatus;
  role: RepRole;
}

export interface RepresentativeRecord {
  id: string;
  companyCustomerId: string;
  personCustomerId: string;
  role: RepRole;
  validFrom: string;
  validTo: string | null;
}

export interface BeneficialOwnerRecord {
  id: string;
  companyCustomerId: string;
  personCustomerId: string | null;
  name: string;
  personalCode: string | null;
  country: string;
  sharePercent: number;
  validFrom: string;
  validTo: string | null;
}

export interface CompanyDetailsResponse {
  customerId: string;
  legalName: string;
  registrationNumber: string;
  registrationCountry: string;
  legalForm: string;
  status: CustomerStatus;
  kycStatus: KycStatus;
  registeredAddress: AddressDto | null;
  representatives: RepresentativeRecord[];
  owners: BeneficialOwnerRecord[];
}

export interface DataRequestRecord {
  id: string;
  customerId: string;
  type: 'EXPORT' | 'ERASURE';
  status: 'OPEN' | 'COMPLETED' | 'REFUSED';
  reason: string | null;
  eligibleAt: string | null;
  fileRef: string | null;
  expiresAt: string | null;
  createdAt: string;
  completedAt: string | null;
}

export interface CustomerSearchItem {
  id: string;
  type: CustomerType;
  status: CustomerStatus;
  kycStatus: KycStatus;
  displayName: string;
  email: string | null;
  identifier: string | null;
}

export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  page: number;
  size: number;
}

export interface Customer360Response {
  id: string;
  userId: string;
  type: CustomerType;
  status: CustomerStatus;
  displayName: string;
  email: string | null;
  version: number;
  personProfile: {
    firstName: string;
    lastName: string;
    personalCode: string | null;
    dateOfBirth: string | null;
    nationality: string | null;
    residenceCountry: string | null;
    phone: string;
    language: 'LT' | 'EN';
  } | null;
  companyProfile: {
    legalName: string;
    registrationNumber: string;
    registrationCountry: string;
    legalForm: string;
  } | null;
  addresses: AddressDto[];
  representatives: RepresentativeRecord[];
  owners: BeneficialOwnerRecord[];
  consents: ConsentItem[];
  kycReplica: {
    kycStatus: KycStatus;
    riskLevel: RiskLevel;
    nextReviewDate: string | null;
  };
}

export interface ProductPanel<T> {
  available: boolean;
  items: T[];
}

export interface CustomerProductsResponse {
  accounts: ProductPanel<{ id: string; iban: string; type: string; currency: string; status: string; balance: number; availableBalance: number }>;
  cards: ProductPanel<{ id: string; type: string; last4: string; status: string; expiresAt: string }>;
  loans: ProductPanel<{ id: string; amount: string; status: string; nextDueDate: string | null }>;
}

export interface CustomerChangeLogRecord {
  id: string;
  changeType: string;
  field: string;
  oldValue: string | null;
  newValue: string | null;
  reason: string | null;
  actor: string;
  actorType: string;
  createdAt: string;
}

export interface CustomerNoteRecord {
  id: string;
  customerId: string;
  author: string;
  text: string;
  createdAt: string;
}

export function statusTone(status: string): 'neutral' | 'ok' | 'warn' | 'danger' {
  switch (status) {
    case 'ACTIVE':
    case 'APPROVED':
    case 'COMPLETED':
      return 'ok';
    case 'RESTRICTED':
    case 'ONBOARDING':
    case 'IN_PROGRESS':
    case 'OPEN':
      return 'warn';
    case 'BLOCKED':
    case 'REJECTED':
    case 'REFUSED':
    case 'EXPIRED':
      return 'danger';
    default:
      return 'neutral';
  }
}

export async function downloadAuthenticatedBlob(path: string, fallbackFileName: string) {
  const token = getAccessToken();
  const res = await fetch(path, {
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  });
  if (!res.ok) throw new Error(`Download failed (HTTP ${res.status})`);
  const blob = await res.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fallbackFileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}
