import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { useAuth } from '../../shared/auth/AuthContext';
import { Button, ConfirmationDialog, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureKycTranslations } from './i18n';
import {
  CaseType,
  DocType,
  downloadKycFile,
  KycAuditEventRecord,
  KycCaseDetailsResponse,
  KycCaseRecord,
  kycTone,
  RejectReason,
  RiskLevel,
  SubjectType,
} from './types';

const ALL_DOC_TYPES: DocType[] = [
  'PASSPORT',
  'ID_CARD',
  'RESIDENCE_PERMIT',
  'SELFIE',
  'PROOF_OF_ADDRESS',
  'REGISTRY_EXTRACT',
  'UBO_DECLARATION',
];

export function KycBackofficePage() {
  ensureKycTranslations();
  const { t } = useTranslation();
  const { session } = useAuth();

  // Queue filters (K-W2)
  const [queueTab, setQueueTab] = useState<'MANUAL_REVIEW' | 'AWAITING_SECOND_APPROVAL' | 'PENDING_CUSTOMER' | 'ALL'>('MANUAL_REVIEW');
  const [riskFilter, setRiskFilter] = useState<RiskLevel | ''>('');
  const [typeFilter, setTypeFilter] = useState<CaseType | ''>('');
  const [subjectFilter, setSubjectFilter] = useState<SubjectType | ''>('');
  const [q, setQ] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [cases, setCases] = useState<KycCaseRecord[]>([]);
  const [totalCount, setTotalCount] = useState(0);

  // Case details (K-W3)
  const [detail, setDetail] = useState<KycCaseDetailsResponse | null>(null);
  const [audit, setAudit] = useState<KycAuditEventRecord[]>([]);
  const [clearCheckId, setClearCheckId] = useState<string | null>(null);
  const [approveComment, setApproveComment] = useState('');

  // Request Info modal
  const [reqInfoOpen, setReqInfoOpen] = useState(false);
  const [reqDocTypes, setReqDocTypes] = useState<DocType[]>(['PROOF_OF_ADDRESS']);
  const [reqDueDate, setReqDueDate] = useState(() => {
    const d = new Date();
    d.setDate(d.getDate() + 30);
    return d.toISOString().slice(0, 10);
  });
  const [reqComment, setReqComment] = useState('');

  // Reject modal
  const [rejectOpen, setRejectOpen] = useState(false);
  const [rejectReason, setRejectReason] = useState<RejectReason>('DOCUMENTS_INVALID');
  const [rejectComment, setRejectComment] = useState('');

  async function loadQueue() {
    setLoading(true);
    setError(null);
    try {
      const params = new URLSearchParams();
      if (queueTab !== 'ALL') params.set('status', queueTab);
      if (riskFilter) params.set('riskLevel', riskFilter);
      if (typeFilter) params.set('type', typeFilter);
      if (subjectFilter) params.set('subjectType', subjectFilter);
      if (q.trim()) params.set('q', q.trim());
      const res = await apiFetch<{ items: KycCaseRecord[]; totalCount: number }>(`/api/v1/kyc/cases?${params.toString()}`);
      setCases(res.items);
      setTotalCount(res.totalCount);
    } catch (e) {
      setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Failed to load KYC queue.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    if (!detail) void loadQueue();
  }, [queueTab, riskFilter, typeFilter, subjectFilter]);

  async function openCase(caseId: string) {
    setLoading(true);
    setError(null);
    try {
      const [d, aud] = await Promise.all([
        apiFetch<KycCaseDetailsResponse>(`/api/v1/kyc/cases/${caseId}`),
        apiFetch<KycAuditEventRecord[]>(`/api/v1/kyc/cases/${caseId}/audit`).catch(() => []),
      ]);
      setDetail(d);
      setAudit(aud);
    } catch (e) {
      setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Failed to load case details.');
    } finally {
      setLoading(false);
    }
  }

  const firstApproval = detail?.decisions.find((d) => d.decision === 'APPROVE' && d.approvalOrder === 1);
  const isSameOfficerSecondApproval =
    detail?.case.status === 'AWAITING_SECOND_APPROVAL'
    && firstApproval !== undefined
    && firstApproval.officerId.toLowerCase() === (session?.userId || '').toLowerCase();

  const hasOpenSanctionsHit = detail?.checks.some(
    (c) => c.type === 'SANCTIONS' && c.result === 'HIT' && !c.clearedById
  ) ?? false;

  const canDecide =
    (session?.role === 'COMPLIANCE' || session?.role === 'ADMIN')
    && detail !== null
    && (detail.case.status === 'MANUAL_REVIEW' || detail.case.status === 'AWAITING_SECOND_APPROVAL');

  return (
    <div>
      <PageHeader title={t('kycMod.bo.title')} />
      <ErrorBanner message={error} />

      {!detail ? (
        <>
          {/* K-W2.1 Tabs */}
          <div style={{ display: 'flex', gap: '.4rem', flexWrap: 'wrap', marginBottom: '1rem' }}>
            {([
              ['MANUAL_REVIEW', t('kycMod.bo.tabManual')],
              ['AWAITING_SECOND_APPROVAL', t('kycMod.bo.tabSecond')],
              ['PENDING_CUSTOMER', t('kycMod.bo.tabPending')],
              ['ALL', `${t('kycMod.bo.tabAll')} (${totalCount})`],
            ] as const).map(([key, label]) => (
              <Button
                key={key}
                type="button"
                variant={queueTab === key ? 'primary' : 'secondary'}
                onClick={() => setQueueTab(key)}
              >
                {label}
              </Button>
            ))}
          </div>

          {/* K-W2.2 Filters & Search */}
          <form
            className="eb-card"
            style={{ display: 'flex', gap: '.6rem', flexWrap: 'wrap', alignItems: 'flex-end' }}
            onSubmit={(e) => {
              e.preventDefault();
              void loadQueue();
            }}
          >
            <div className="eb-field" style={{ flex: '1 1 220px', marginBottom: 0 }}>
              <input className="eb-input" placeholder={t('kycMod.bo.searchPlaceholder')} value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
            <select className="eb-select" value={riskFilter} onChange={(e) => setRiskFilter(e.target.value as RiskLevel | '')}>
              <option value="">{t('kycMod.bo.allRisks')}</option>
              <option value="LOW">LOW</option>
              <option value="MEDIUM">MEDIUM</option>
              <option value="HIGH">HIGH</option>
            </select>
            <select className="eb-select" value={typeFilter} onChange={(e) => setTypeFilter(e.target.value as CaseType | '')}>
              <option value="">{t('kycMod.bo.allCaseTypes')}</option>
              <option value="ONBOARDING">ONBOARDING</option>
              <option value="PERIODIC_REVIEW">PERIODIC_REVIEW</option>
              <option value="CHANGE_REVIEW">CHANGE_REVIEW</option>
            </select>
            <select className="eb-select" value={subjectFilter} onChange={(e) => setSubjectFilter(e.target.value as SubjectType | '')}>
              <option value="">{t('kycMod.bo.allSubjects')}</option>
              <option value="INDIVIDUAL">INDIVIDUAL</option>
              <option value="LEGAL_ENTITY">LEGAL_ENTITY</option>
            </select>
            <Button variant="secondary" type="submit">Filter</Button>
          </form>

          {/* K-W2.3 Case Table */}
          {loading ? (
            <LoadingRows count={5} />
          ) : cases.length === 0 ? (
            <EmptyState />
          ) : (
            <div className="eb-table-wrap">
              <table className="eb-table">
                <thead>
                  <tr>
                    <th>Case</th>
                    <th>Subject</th>
                    <th>Type</th>
                    <th>Risk</th>
                    <th>{t('common.status')}</th>
                    <th>Created</th>
                  </tr>
                </thead>
                <tbody>
                  {cases.map((c) => {
                    const isHigh = c.riskLevel === 'HIGH';
                    return (
                      <tr
                        key={c.id}
                        style={{ cursor: 'pointer', fontWeight: isHigh ? 700 : 400 }}
                        onClick={() => void openCase(c.id)}
                      >
                        <td><code>{c.id.slice(0, 8)}</code></td>
                        <td>{c.subjectType} · <code>{c.customerId.slice(0, 8)}</code></td>
                        <td>{c.caseType}</td>
                        <td><StatusLabel status={`${c.riskLevel} (${c.riskScore})`} tone={kycTone(c.riskLevel)} /></td>
                        <td><StatusLabel status={c.status} tone={kycTone(c.status)} /></td>
                        <td>{c.createdAt.slice(0, 19).replace('T', ' ')}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </>
      ) : (
        /* K-W3 Case Details & Review */
        <>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '.75rem', flexWrap: 'wrap', gap: '.5rem' }}>
            <Button variant="secondary" type="button" onClick={() => { setDetail(null); void loadQueue(); }}>
              &lt; {t('kycMod.bo.backToQueue')}
            </Button>
            <Link to="/backoffice/customers" style={{ fontWeight: 700, textDecoration: 'underline' }}>
              {t('kycMod.bo.openCustomer360')}
            </Link>
          </div>

          {/* K-W3.1 Header */}
          <div className="eb-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '.75rem' }}>
            <div>
              <strong>Case #{detail.case.id.slice(0, 8)}</strong> · {detail.case.caseType} · {detail.case.subjectType} · v{detail.case.version}
              <div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>
                Customer: <code>{detail.case.customerId}</code> · IDV attempts: {detail.case.idvAttempts}
              </div>
            </div>
            <div style={{ display: 'flex', gap: '.4rem' }}>
              <StatusLabel status={detail.case.status} tone={kycTone(detail.case.status)} />
              <StatusLabel status={`Risk: ${detail.case.riskLevel} (${detail.case.riskScore} pts)`} tone={kycTone(detail.case.riskLevel)} />
            </div>
          </div>

          {/* K-W3.2 Subject Snapshot & Parties */}
          <div className="eb-card">
            <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('kycMod.bo.snapshotTitle')}</h3>
            {detail.snapshot ? (
              <div style={{ fontSize: '.88rem' }}>
                <p style={{ margin: '.25rem 0' }}>
                  <strong>{detail.snapshot.displayName}</strong> (Snapshot v{detail.snapshot.version})
                </p>
                <p style={{ margin: '.25rem 0', color: 'var(--muted)' }}>
                  Code: <code>{detail.snapshot.personalCode || detail.snapshot.registrationNumber || '—'}</code>
                  {' · '}Country: {detail.snapshot.residenceCountry || detail.snapshot.registrationCountry || '—'}
                  {detail.snapshot.nationality ? ` · Nationality: ${detail.snapshot.nationality}` : ''}
                  {detail.snapshot.addressText ? ` · Address: ${detail.snapshot.addressText}` : ''}
                </p>
              </div>
            ) : <EmptyState />}

            {detail.parties.length > 0 && (
              <table className="eb-table" style={{ marginTop: '.75rem' }}>
                <thead><tr><th>Role</th><th>Name</th><th>Code</th><th>Country</th><th>Share</th></tr></thead>
                <tbody>
                  {detail.parties.map((p) => (
                    <tr key={p.id}>
                      <td><strong>{p.role}</strong></td>
                      <td>{p.name}</td>
                      <td><code>{p.personalCode || '—'}</code></td>
                      <td>{p.country}</td>
                      <td>{p.sharePercent !== null ? `${p.sharePercent.toFixed(2)}%` : '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>

          {/* K-W3.3 Risk Score Breakdown */}
          <div className="eb-card">
            <h3 style={{ marginTop: 0, fontSize: '1rem' }}>
              {t('kycMod.bo.riskTitle')}: {detail.riskBreakdown.totalScore} pts ({detail.riskBreakdown.level})
            </h3>
            {detail.riskBreakdown.matches.length === 0 ? (
              <p style={{ fontSize: '.85rem', color: 'var(--muted)', margin: 0 }}>0 risk factors triggered (LOW risk).</p>
            ) : (
              <table className="eb-table">
                <thead><tr><th>Rule</th><th>Factor</th><th>Condition</th><th>Points</th></tr></thead>
                <tbody>
                  {detail.riskBreakdown.matches.map((m) => (
                    <tr key={m.code}>
                      <td><strong>{m.code}</strong></td>
                      <td>{m.factor}</td>
                      <td>{m.description}</td>
                      <td><strong>+{m.points}</strong></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>

          {/* K-W3.4 & K-W3.5 Verification Checks + Clear HIT */}
          <div className="eb-card">
            <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('kycMod.bo.checksTitle')}</h3>
            {detail.checks.length === 0 ? <EmptyState /> : (
              <div className="eb-table-wrap">
                <table className="eb-table">
                  <thead><tr><th>Check</th><th>Result</th><th>Details</th><th>{t('common.actions')}</th></tr></thead>
                  <tbody>
                    {detail.checks.map((chk) => {
                      const isOpenHit = chk.result === 'HIT' && !chk.clearedById;
                      return (
                        <tr key={chk.id} style={{ fontWeight: isOpenHit ? 700 : 400 }}>
                          <td>{chk.type}</td>
                          <td>
                            <StatusLabel
                              status={chk.clearedById ? 'HIT (CLEARED)' : chk.result}
                              tone={chk.clearedById ? 'ok' : kycTone(chk.result)}
                            />
                          </td>
                          <td style={{ fontSize: '.78rem' }}>
                            {chk.clearComment ? `Cleared: "${chk.clearComment}"` : <code>{chk.detailsJson || '—'}</code>}
                          </td>
                          <td>
                            {isOpenHit && canDecide && (
                              <Button variant="secondary" type="button" onClick={() => setClearCheckId(chk.id)}>
                                {t('kycMod.bo.clearHitBtn')}
                              </Button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {/* K-W3.6 Documents (Audited Preview/Download) */}
          <div className="eb-card">
            <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('kycMod.bo.docsTitle')}</h3>
            {detail.documents.length === 0 ? <EmptyState /> : (
              <table className="eb-table">
                <thead><tr><th>Type</th><th>File</th><th>{t('common.status')}</th><th>{t('common.actions')}</th></tr></thead>
                <tbody>
                  {detail.documents.map((d) => (
                    <tr key={d.id}>
                      <td><strong>{d.type}</strong></td>
                      <td>{d.fileName} ({Math.round(d.sizeBytes / 1024)} KB)</td>
                      <td><StatusLabel status={d.status} tone={kycTone(d.status)} /></td>
                      <td>
                        <Button
                          variant="secondary"
                          type="button"
                          onClick={async () => {
                            try {
                              await downloadKycFile(`/api/v1/kyc/cases/${detail.case.id}/documents/${d.id}/content`, d.fileName);
                              await openCase(detail.case.id); // refresh audit trail showing DOCUMENT_VIEWED
                            } catch (err) {
                              setError(err instanceof Error ? err.message : 'View failed');
                            }
                          }}
                        >
                          {t('kycMod.bo.viewDocBtn')}
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>

          {/* K-W3.7, K-W3.8, K-W3.9 Decisions & Four-Eyes */}
          <div className="eb-card">
            <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('kycMod.bo.decisionsTitle')}</h3>
            {detail.decisions.length > 0 && (
              <table className="eb-table" style={{ marginBottom: '1rem' }}>
                <thead><tr><th>Time</th><th>Officer</th><th>Decision</th><th>Comment</th></tr></thead>
                <tbody>
                  {detail.decisions.map((dec) => (
                    <tr key={dec.id}>
                      <td>{dec.decidedAt.slice(0, 19).replace('T', ' ')}</td>
                      <td><code>{dec.officerId.slice(0, 8)}</code></td>
                      <td><strong>{dec.decision}{dec.approvalOrder ? ` (#${dec.approvalOrder})` : ''}</strong></td>
                      <td>{dec.comment || dec.rejectReason || '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}

            {canDecide && (
              <div>
                {isSameOfficerSecondApproval && <div className="eb-banner-info">{t('kycMod.bo.sameOfficerHint')}</div>}
                {hasOpenSanctionsHit && <div className="eb-banner-error">{t('kycMod.bo.sanctionsOpenHint')}</div>}

                <div className="eb-field">
                  <label className="eb-label">{t('common.comment')} (optional for Approve)</label>
                  <input className="eb-input" value={approveComment} onChange={(e) => setApproveComment(e.target.value)} />
                </div>

                <div style={{ display: 'flex', gap: '.5rem', flexWrap: 'wrap' }}>
                  <Button
                    variant="primary"
                    type="button"
                    disabled={isSameOfficerSecondApproval || hasOpenSanctionsHit}
                    disabledHint={hasOpenSanctionsHit ? t('kycMod.bo.sanctionsOpenHint') : t('kycMod.bo.sameOfficerHint')}
                    onClick={async () => {
                      try {
                        await apiFetch(`/api/v1/kyc/cases/${detail.case.id}/decisions`, {
                          method: 'POST',
                          body: JSON.stringify({
                            decision: 'APPROVE',
                            comment: approveComment.trim() || null,
                            reasonCode: null,
                            documentTypes: null,
                            dueAt: null,
                            version: detail.case.version,
                          }),
                        });
                        setApproveComment('');
                        await openCase(detail.case.id);
                      } catch (err) {
                        setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Approval failed');
                      }
                    }}
                  >
                    {t('kycMod.bo.approveBtn')}
                  </Button>

                  <Button variant="secondary" type="button" onClick={() => { setReqComment(''); setReqInfoOpen(true); }}>
                    {t('kycMod.bo.requestInfoBtn')}
                  </Button>

                  <Button variant="destructive" type="button" onClick={() => { setRejectComment(''); setRejectOpen(true); }}>
                    {t('kycMod.bo.rejectBtn')}
                  </Button>
                </div>
              </div>
            )}
          </div>

          {/* KYC-09 Append-Only Audit Trail */}
          <div className="eb-card">
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '.75rem' }}>
              <h3 style={{ margin: 0, fontSize: '1rem' }}>{t('kycMod.bo.auditTitle')}</h3>
              <Button
                variant="secondary"
                type="button"
                onClick={async () => {
                  try {
                    await downloadKycFile(`/api/v1/kyc/cases/${detail.case.id}/audit?format=pdf`, `kyc-audit-${detail.case.id}.pdf`);
                  } catch (err) {
                    setError(err instanceof Error ? err.message : 'PDF export failed');
                  }
                }}
              >
                {t('kycMod.bo.exportPdfBtn')}
              </Button>
            </div>
            {audit.length === 0 ? <EmptyState /> : (
              <div className="eb-table-wrap">
                <table className="eb-table">
                  <thead><tr><th>Time</th><th>Actor</th><th>Action</th><th>Transition</th></tr></thead>
                  <tbody>
                    {audit.map((a) => (
                      <tr key={a.id}>
                        <td>{a.occurredAt.slice(0, 19).replace('T', ' ')}</td>
                        <td>{a.actorType}: <code>{a.actor.slice(0, 8)}</code></td>
                        <td><strong>{a.action}</strong></td>
                        <td>{a.oldValue || '∅'} → {a.newValue || '∅'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {/* Clear HIT Dialog */}
          <ConfirmationDialog
            open={clearCheckId !== null}
            requireComment
            sentence={t('kycMod.bo.clearHitPrompt')}
            onCancel={() => setClearCheckId(null)}
            onConfirm={async (comment) => {
              if (!clearCheckId) return;
              try {
                await apiFetch(`/api/v1/kyc/cases/${detail.case.id}/checks/${clearCheckId}/clear`, {
                  method: 'POST',
                  body: JSON.stringify({ comment, version: detail.case.version }),
                });
                setClearCheckId(null);
                await openCase(detail.case.id);
              } catch (err) {
                setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Clear HIT failed');
              }
            }}
          />

          {/* Request Information Dialog (KYC-06) */}
          {reqInfoOpen && (
            <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
              <div className="eb-modal">
                <h3 style={{ marginTop: 0 }}>{t('kycMod.bo.requestInfoBtn')}</h3>
                <div className="eb-field">
                  <label className="eb-label">{t('kycMod.bo.reqDocsLabel')}</label>
                  <div style={{ display: 'flex', flexWrap: 'wrap', gap: '.4rem' }}>
                    {ALL_DOC_TYPES.map((dt) => {
                      const checked = reqDocTypes.includes(dt);
                      return (
                        <label key={dt} style={{ fontSize: '.8rem', display: 'inline-flex', alignItems: 'center', gap: '.25rem' }}>
                          <input
                            type="checkbox"
                            checked={checked}
                            onChange={() =>
                              setReqDocTypes((prev) => (checked ? prev.filter((x) => x !== dt) : [...prev, dt]))
                            }
                          />
                          {dt}
                        </label>
                      );
                    })}
                  </div>
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('kycMod.dueDate')}</label>
                  <input type="date" className="eb-input" value={reqDueDate} onChange={(e) => setReqDueDate(e.target.value)} />
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('common.comment')}</label>
                  <textarea className="eb-textarea" rows={3} value={reqComment} onChange={(e) => setReqComment(e.target.value)} />
                </div>
                <div style={{ display: 'flex', gap: '.5rem', justifyContent: 'flex-end' }}>
                  <Button variant="secondary" type="button" onClick={() => setReqInfoOpen(false)}>{t('common.cancel')}</Button>
                  <Button
                    variant="primary"
                    type="button"
                    disabled={!reqComment.trim() || reqDocTypes.length === 0}
                    onClick={async () => {
                      try {
                        await apiFetch(`/api/v1/kyc/cases/${detail.case.id}/decisions`, {
                          method: 'POST',
                          body: JSON.stringify({
                            decision: 'REQUEST_INFO',
                            comment: reqComment.trim(),
                            reasonCode: null,
                            documentTypes: reqDocTypes,
                            dueAt: `${reqDueDate}T23:59:59Z`,
                            version: detail.case.version,
                          }),
                        });
                        setReqInfoOpen(false);
                        await openCase(detail.case.id);
                      } catch (err) {
                        setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Request info failed');
                      }
                    }}
                  >
                    {t('common.confirm')}
                  </Button>
                </div>
              </div>
            </div>
          )}

          {/* Reject Dialog */}
          {rejectOpen && (
            <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
              <div className="eb-modal">
                <h3 style={{ marginTop: 0 }}>{t('kycMod.bo.rejectBtn')}</h3>
                <div className="eb-field">
                  <label className="eb-label">{t('kycMod.bo.rejectReasonLabel')}</label>
                  <select className="eb-select" value={rejectReason} onChange={(e) => setRejectReason(e.target.value as RejectReason)}>
                    <option value="DOCUMENTS_INVALID">DOCUMENTS_INVALID</option>
                    <option value="SANCTIONS_MATCH">SANCTIONS_MATCH</option>
                    <option value="FRAUD_SUSPECTED">FRAUD_SUSPECTED</option>
                    <option value="OTHER">OTHER</option>
                  </select>
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('common.comment')}</label>
                  <textarea className="eb-textarea" rows={3} value={rejectComment} onChange={(e) => setRejectComment(e.target.value)} />
                </div>
                <div style={{ display: 'flex', gap: '.5rem', justifyContent: 'flex-end' }}>
                  <Button variant="secondary" type="button" onClick={() => setRejectOpen(false)}>{t('common.cancel')}</Button>
                  <Button
                    variant="destructive"
                    type="button"
                    disabled={!rejectComment.trim()}
                    onClick={async () => {
                      try {
                        await apiFetch(`/api/v1/kyc/cases/${detail.case.id}/decisions`, {
                          method: 'POST',
                          body: JSON.stringify({
                            decision: 'REJECT',
                            comment: rejectComment.trim(),
                            reasonCode: rejectReason,
                            documentTypes: null,
                            dueAt: null,
                            version: detail.case.version,
                          }),
                        });
                        setRejectOpen(false);
                        await openCase(detail.case.id);
                      } catch (err) {
                        setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Reject failed');
                      }
                    }}
                  >
                    {t('common.confirm')}
                  </Button>
                </div>
              </div>
            </div>
          )}
        </>
      )}
    </div>
  );
}
