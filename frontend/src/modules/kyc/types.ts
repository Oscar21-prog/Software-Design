import { ApiError, getAccessToken } from '../../shared/api/httpClient';

export type CaseType = 'ONBOARDING' | 'PERIODIC_REVIEW' | 'CHANGE_REVIEW';
export type CaseStatus =
  | 'DRAFT'
  | 'SUBMITTED'
  | 'CHECKS_IN_PROGRESS'
  | 'PENDING_CUSTOMER'
  | 'MANUAL_REVIEW'
  | 'AWAITING_SECOND_APPROVAL'
  | 'APPROVED'
  | 'REJECTED'
  | 'EXPIRED';
export type RiskLevel = 'LOW' | 'MEDIUM' | 'HIGH';
export type SubjectType = 'INDIVIDUAL' | 'LEGAL_ENTITY';
export type DocType =
  | 'PASSPORT'
  | 'ID_CARD'
  | 'RESIDENCE_PERMIT'
  | 'SELFIE'
  | 'PROOF_OF_ADDRESS'
  | 'REGISTRY_EXTRACT'
  | 'UBO_DECLARATION';
export type DocStatus = 'UPLOADED' | 'VERIFIED' | 'REJECTED' | 'EXPIRED';
export type CheckType = 'IDENTITY_DOC' | 'LIVENESS' | 'SANCTIONS' | 'PEP' | 'REGISTRY' | 'UBO_MATCH';
export type CheckResult = 'PASS' | 'FAIL' | 'HIT' | 'ERROR';
export type RejectReason = 'SANCTIONS_MATCH' | 'FRAUD_SUSPECTED' | 'DOCUMENTS_INVALID' | 'OTHER';

export interface InformationRequestDto {
  id: string;
  caseId: string;
  documentTypesCsv: string;
  message: string;
  dueAt: string;
  status: 'OPEN' | 'FULFILLED' | 'EXPIRED';
  remindedAt: string | null;
  createdAt: string;
}

export interface CustomerKycCaseResponse {
  id: string;
  type: CaseType;
  status: CaseStatus;
  label: string;
  requiredDocuments: DocType[];
  openRequest: InformationRequestDto | null;
}

export interface DocumentMetadataResponse {
  id: string;
  type: DocType;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  status: DocStatus;
  expiresOn: string | null;
  rejectionReason: string | null;
  uploadedAt: string;
}

export interface KycCaseRecord {
  id: string;
  customerId: string;
  userId: string;
  subjectType: SubjectType;
  caseType: CaseType;
  status: CaseStatus;
  dueDate: string | null;
  riskScore: number;
  riskLevel: RiskLevel;
  idvAttempts: number;
  assignedOfficerId: string | null;
  nextReviewDate: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface VerificationCheckRecord {
  id: string;
  caseId: string;
  partyId: string | null;
  type: CheckType;
  result: CheckResult;
  externalRef: string | null;
  detailsJson: string | null;
  clearedById: string | null;
  clearComment: string | null;
  clearedAt: string | null;
  createdAt: string;
  isUnclearedHit: boolean;
}

export interface ReviewDecisionRecord {
  id: string;
  caseId: string;
  officerId: string;
  decision: 'APPROVE' | 'REJECT' | 'REQUEST_INFO';
  approvalOrder: number | null;
  comment: string | null;
  rejectReason: RejectReason | null;
  decidedAt: string;
}

export interface KycCaseDetailsResponse {
  case: KycCaseRecord;
  snapshot: {
    id: string;
    customerId: string;
    version: number;
    subjectType: SubjectType;
    displayName: string;
    personalCode: string | null;
    dateOfBirth: string | null;
    nationality: string | null;
    residenceCountry: string | null;
    registrationNumber: string | null;
    registrationCountry: string | null;
    addressText: string | null;
  } | null;
  parties: Array<{
    id: string;
    role: 'SUBJECT' | 'REPRESENTATIVE' | 'UBO';
    personCustomerId: string | null;
    name: string;
    personalCode: string | null;
    country: string;
    sharePercent: number | null;
  }>;
  checks: VerificationCheckRecord[];
  documents: DocumentMetadataResponse[];
  riskBreakdown: {
    totalScore: number;
    level: RiskLevel;
    matches: Array<{ code: string; factor: string; description: string; points: number }>;
  };
  decisions: ReviewDecisionRecord[];
  requests: InformationRequestDto[];
}

export interface KycAuditEventRecord {
  id: string;
  caseId: string;
  actor: string;
  actorType: string;
  action: string;
  oldValue: string | null;
  newValue: string | null;
  occurredAt: string;
}

export function kycTone(value: string): 'neutral' | 'ok' | 'warn' | 'danger' {
  switch (value) {
    case 'APPROVED':
    case 'VERIFIED':
    case 'PASS':
    case 'LOW':
      return 'ok';
    case 'PENDING_CUSTOMER':
    case 'INFORMATION REQUESTED':
    case 'MANUAL_REVIEW':
    case 'AWAITING_SECOND_APPROVAL':
    case 'IN REVIEW':
    case 'CHECKS_IN_PROGRESS':
    case 'CHECKING':
    case 'MEDIUM':
    case 'UPLOADED':
      return 'warn';
    case 'REJECTED':
    case 'NOT APPROVED':
    case 'EXPIRED':
    case 'FAIL':
    case 'HIT':
    case 'ERROR':
    case 'HIGH':
      return 'danger';
    default:
      return 'neutral';
  }
}

export async function uploadKycDocumentMultipart(
  customerId: string,
  docType: DocType,
  file: File
): Promise<DocumentMetadataResponse> {
  const form = new FormData();
  form.append('type', docType);
  form.append('file', file);

  const token = getAccessToken();
  const res = await fetch(`/api/v1/kyc/customers/${customerId}/documents`, {
    method: 'POST',
    headers: token ? { Authorization: `Bearer ${token}` } : {},
    body: form,
  });

  if (!res.ok) {
    try {
      const err = await res.json();
      if (err?.error?.code && err?.error?.message) {
        throw new ApiError(res.status, err.error.code, err.error.message);
      }
    } catch (e) {
      if (e instanceof ApiError) throw e;
    }
    throw new ApiError(res.status, `HTTP_${res.status}`, 'Document upload failed');
  }

  return (await res.json()) as DocumentMetadataResponse;
}

export async function downloadKycFile(path: string, fallbackName: string) {
  const token = getAccessToken();
  const res = await fetch(path, {
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  });
  if (!res.ok) throw new Error(`Download failed (HTTP ${res.status})`);
  const blob = await res.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fallbackName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}
