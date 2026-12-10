import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { useAuth } from '../../shared/auth/AuthContext';
import { Button, EmptyState, ErrorBanner, FieldError, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureKycTranslations } from './i18n';
import {
  CustomerKycCaseResponse,
  DocType,
  DocumentMetadataResponse,
  kycTone,
  uploadKycDocumentMultipart,
} from './types';

interface SubjectOption {
  customerId: string;
  label: string;
  isCompany: boolean;
}

const INDIVIDUAL_DOC_OPTIONS: DocType[] = ['PASSPORT', 'ID_CARD', 'RESIDENCE_PERMIT', 'SELFIE', 'PROOF_OF_ADDRESS'];
const COMPANY_DOC_OPTIONS: DocType[] = ['REGISTRY_EXTRACT', 'UBO_DECLARATION'];

export function KycCustomerPage() {
  ensureKycTranslations();
  const { t } = useTranslation();
  const { session } = useAuth();

  const [subjects, setSubjects] = useState<SubjectOption[]>([]);
  const [selectedCustomerId, setSelectedCustomerId] = useState<string>('');
  const [kycCase, setKycCase] = useState<CustomerKycCaseResponse | null>(null);
  const [docs, setDocs] = useState<DocumentMetadataResponse[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const [docType, setDocType] = useState<DocType>('PASSPORT');
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [uploading, setUploading] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    (async () => {
      setLoading(true);
      try {
        const opts: SubjectOption[] = [];
        try {
          const prof = await apiFetch<{ customerId: string; firstName: string; lastName: string }>('/api/v1/profile');
          opts.push({
            customerId: prof.customerId,
            label: `${prof.firstName} ${prof.lastName} (${t('kycMod.personalSubject')})`,
            isCompany: false,
          });
        } catch {
          if (session?.customerId) {
            opts.push({ customerId: session.customerId, label: t('kycMod.personalSubject'), isCompany: false });
          }
        }
        const comps = await apiFetch<Array<{ companyCustomerId: string; legalName: string }>>('/api/v1/companies').catch(() => []);
        for (const c of comps) {
          opts.push({ customerId: c.companyCustomerId, label: `${c.legalName} (LEGAL_ENTITY)`, isCompany: true });
        }
        setSubjects(opts);
        if (opts.length > 0) {
          setSelectedCustomerId(opts[0].customerId);
          setDocType(opts[0].isCompany ? 'REGISTRY_EXTRACT' : 'PASSPORT');
        }
      } finally {
        setLoading(false);
      }
    })();
  }, []);

  async function loadCaseData(customerId: string) {
    if (!customerId) return;
    setLoading(true);
    setError(null);
    try {
      const c = await apiFetch<CustomerKycCaseResponse>(`/api/v1/kyc/customers/${customerId}/case`);
      setKycCase(c);
      const d = await apiFetch<DocumentMetadataResponse[]>(`/api/v1/kyc/customers/${customerId}/documents`).catch(() => []);
      setDocs(d);
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) {
        setKycCase(null);
        setDocs([]);
      } else {
        setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Failed to load KYC case.');
      }
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    if (selectedCustomerId) {
      const subj = subjects.find((s) => s.customerId === selectedCustomerId);
      setDocType(subj?.isCompany ? 'REGISTRY_EXTRACT' : 'PASSPORT');
      void loadCaseData(selectedCustomerId);
    }
  }, [selectedCustomerId]);

  const currentSubject = subjects.find((s) => s.customerId === selectedCustomerId);
  const isCompany = currentSubject?.isCompany ?? false;
  const docOptions = isCompany ? COMPANY_DOC_OPTIONS : INDIVIDUAL_DOC_OPTIONS;

  function validateFile(file: File | null): boolean {
    if (!file) return false;
    if (file.size > 10 * 1024 * 1024) {
      setFileError(t('kycMod.fileTooLarge'));
      return false;
    }
    const lower = file.name.toLowerCase();
    const okExt = lower.endsWith('.pdf') || lower.endsWith('.jpg') || lower.endsWith('.jpeg') || lower.endsWith('.png');
    if (!okExt) {
      setFileError(t('kycMod.invalidFileType'));
      return false;
    }
    setFileError(null);
    return true;
  }

  async function handleUpload(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedCustomerId || !selectedFile || !validateFile(selectedFile)) return;
    setUploading(true);
    setError(null);
    setNotice(null);
    try {
      await uploadKycDocumentMultipart(selectedCustomerId, docType, selectedFile);
      setSelectedFile(null);
      await loadCaseData(selectedCustomerId);
    } catch (err) {
      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Upload failed.');
    } finally {
      setUploading(false);
    }
  }

  const activeDocTypes = new Set(docs.filter((d) => d.status === 'UPLOADED' || d.status === 'VERIFIED').map((d) => d.type));
  const hasRequiredDocs = isCompany
    ? activeDocTypes.has('REGISTRY_EXTRACT') && activeDocTypes.has('UBO_DECLARATION')
    : (activeDocTypes.has('PASSPORT') || activeDocTypes.has('ID_CARD') || activeDocTypes.has('RESIDENCE_PERMIT'))
      && activeDocTypes.has('SELFIE')
      && activeDocTypes.has('PROOF_OF_ADDRESS');

  const canSubmit = kycCase !== null
    && (kycCase.status === 'DRAFT' || kycCase.status === 'PENDING_CUSTOMER')
    && hasRequiredDocs;

  return (
    <div>
      <PageHeader title={t('more.kyc')} backTo="/app/more" />

      {/* K-W1.2 "For" Subject Switcher */}
      {subjects.length > 0 && (
        <div className="eb-card">
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label">{t('kycMod.subjectLabel')}</label>
            <select
              className="eb-select"
              value={selectedCustomerId}
              onChange={(e) => setSelectedCustomerId(e.target.value)}
            >
              {subjects.map((s) => (
                <option key={s.customerId} value={s.customerId}>{s.label}</option>
              ))}
            </select>
          </div>
        </div>
      )}

      <ErrorBanner message={error} />
      {notice && <div className="eb-banner-info">{notice}</div>}

      {loading ? (
        <LoadingRows count={4} />
      ) : !kycCase ? (
        <div className="eb-card">
          <p>{t('kycMod.noCaseYet')}</p>
          {selectedCustomerId && (
            <Button
              variant="primary"
              type="button"
              onClick={async () => {
                try {
                  await apiFetch(`/api/v1/kyc/customers/${selectedCustomerId}/cases`, { method: 'POST' });
                  await loadCaseData(selectedCustomerId);
                } catch (err) {
                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                }
              }}
            >
              {t('kycMod.startAgain')}
            </Button>
          )}
        </div>
      ) : (
        <>
          {/* K-W1.3 Status Card */}
          <div className="eb-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '.5rem' }}>
            <div>
              <div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{t('kycMod.caseType')}: <strong>{kycCase.type}</strong></div>
              <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>ID: <code>{kycCase.id.slice(0, 8)}</code></div>
            </div>
            <div style={{ display: 'flex', gap: '.5rem', alignItems: 'center' }}>
              <StatusLabel status={kycCase.label} tone={kycTone(kycCase.label)} />
              {kycCase.status === 'EXPIRED' && (
                <Button
                  variant="primary"
                  type="button"
                  onClick={async () => {
                    try {
                      await apiFetch(`/api/v1/kyc/customers/${selectedCustomerId}/cases`, { method: 'POST' });
                      await loadCaseData(selectedCustomerId);
                    } catch (err) {
                      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                    }
                  }}
                >
                  {t('kycMod.startAgain')}
                </Button>
              )}
            </div>
          </div>

          {/* K-W1.4 Information Request Banner (KYC-06) */}
          {kycCase.openRequest && (
            <div className="eb-banner-error">
              <strong>{t('kycMod.infoRequestTitle')}</strong>
              <p style={{ margin: '.35rem 0' }}>{kycCase.openRequest.message}</p>
              <div style={{ fontSize: '.8rem' }}>
                Documents: <code>{kycCase.openRequest.documentTypesCsv}</code> · {t('kycMod.dueDate')}: <strong>{kycCase.openRequest.dueAt.slice(0, 10)}</strong>
              </div>
            </div>
          )}

          {/* K-W1.5 Document List */}
          <div className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('kycMod.requiredDocsTitle')}</h2>
            <p style={{ fontSize: '.82rem', color: 'var(--muted)', marginTop: 0 }}>
              {isCompany ? 'REGISTRY_EXTRACT + UBO_DECLARATION' : 'PASSPORT / ID_CARD / RESIDENCE_PERMIT + SELFIE + PROOF_OF_ADDRESS'}
            </p>
            {docs.length === 0 ? (
              <EmptyState />
            ) : (
              <div className="eb-table-wrap">
                <table className="eb-table">
                  <thead><tr><th>Type</th><th>File</th><th>{t('common.status')}</th></tr></thead>
                  <tbody>
                    {docs.map((d) => (
                      <tr key={d.id}>
                        <td><strong>{d.type}</strong></td>
                        <td>
                          {d.fileName}
                          {d.rejectionReason && <div style={{ fontSize: '.75rem', color: 'var(--danger)' }}>{d.rejectionReason}</div>}
                        </td>
                        <td><StatusLabel status={d.status} tone={kycTone(d.status)} /></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {/* K-W1.6, K-W1.7, K-W1.8 Upload Area & Selfie */}
          {(kycCase.status === 'DRAFT' || kycCase.status === 'PENDING_CUSTOMER') && (
            <form onSubmit={handleUpload} className="eb-card">
              <div className="eb-field">
                <label className="eb-label">{t('kycMod.docType')}</label>
                <select className="eb-select" value={docType} onChange={(e) => setDocType(e.target.value as DocType)}>
                  {docOptions.map((dt) => (
                    <option key={dt} value={dt}>{dt}</option>
                  ))}
                </select>
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('kycMod.chooseFile')}</label>
                <input
                  type="file"
                  accept=".pdf,.jpg,.jpeg,.png,image/jpeg,image/png,application/pdf"
                  capture={!isCompany && docType === 'SELFIE' ? 'user' : undefined}
                  className="eb-input"
                  onChange={(e) => {
                    const f = e.target.files?.[0] || null;
                    setSelectedFile(f);
                    if (f) validateFile(f);
                  }}
                />
                <FieldError message={fileError} />
              </div>
              <div style={{ display: 'flex', gap: '.5rem', flexWrap: 'wrap' }}>
                <Button variant="secondary" type="submit" disabled={!selectedFile || uploading || Boolean(fileError)}>
                  {docType === 'SELFIE' ? t('kycMod.takeSelfie') : t('kycMod.uploadBtn')}
                </Button>
              </div>
            </form>
          )}

          {/* K-W1.9 Profile link */}
          <div className="eb-card" style={{ fontSize: '.85rem', display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '.5rem' }}>
            <span style={{ color: 'var(--muted)' }}>{t('kycMod.profileNotice')}</span>
            <Link to="/app/more/profile" style={{ fontWeight: 700, textDecoration: 'underline' }}>{t('kycMod.openProfileLink')}</Link>
          </div>

          {/* K-W1.10 Submit */}
          {(kycCase.status === 'DRAFT' || kycCase.status === 'PENDING_CUSTOMER') && (
            <Button
              variant="primary"
              type="button"
              disabled={!canSubmit || submitting}
              style={{ width: '100%' }}
              onClick={async () => {
                setSubmitting(true);
                setError(null);
                try {
                  await apiFetch(`/api/v1/kyc/customers/${selectedCustomerId}/case/submit`, { method: 'POST' });
                  setNotice(t('kycMod.submittedNotice'));
                  await loadCaseData(selectedCustomerId);
                } catch (err) {
                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Submit failed.');
                } finally {
                  setSubmitting(false);
                }
              }}
            >
              {t('kycMod.submitBtn')}
            </Button>
          )}
        </>
      )}
    </div>
  );
}
