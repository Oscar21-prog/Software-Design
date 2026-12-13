import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch } from '../../shared/api/httpClient';
import {
  Button,
  ConfirmationDialog,
  EmptyState,
  ErrorBanner,
  LoadingRows,
  PageHeader,
  StatusLabel,
} from '../../shared/components';
import { ensureAmlTranslations } from './i18n';
import {
  AlertQueueItemDto,
  AlertQueuePageDto,
  AlertStatus,
  AmlCaseDetailsDto,
  AmlCaseDto,
  FiuReportResponseDto,
  formatRelativeAge,
  formatVilniusDateTime,
} from './types';

function translateAmlError(err: unknown, t: (key: string) => string): string {
  if (err instanceof ApiError) {
    const key = `amlMod.errors.${err.code}`;
    const translated = t(key);
    if (translated !== key) return translated;
    return err.message || t('amlMod.errors.UNKNOWN');
  }
  return t('amlMod.errors.UNKNOWN');
}

/**
 * Spec §11.6.1 #5: Score badge — dark for >= 70, outlined for 40..69, dashed for < 40.
 */
function RiskScoreBadge({ score }: { score: number }) {
  const style: React.CSSProperties =
    score >= 70
      ? {
          display: 'inline-flex',
          alignItems: 'center',
          justifyContent: 'center',
          minWidth: 42,
          padding: '.2rem .55rem',
          borderRadius: 999,
          fontWeight: 700,
          fontSize: '.8rem',
          background: 'var(--ink)',
          color: '#fff',
          border: '1.5px solid var(--ink)',
        }
      : score >= 40
        ? {
            display: 'inline-flex',
            alignItems: 'center',
            justifyContent: 'center',
            minWidth: 42,
            padding: '.2rem .55rem',
            borderRadius: 999,
            fontWeight: 700,
            fontSize: '.8rem',
            background: 'var(--surface)',
            color: 'var(--ink)',
            border: '1.5px solid var(--ink)',
          }
        : {
            display: 'inline-flex',
            alignItems: 'center',
            justifyContent: 'center',
            minWidth: 42,
            padding: '.2rem .55rem',
            borderRadius: 999,
            fontWeight: 700,
            fontSize: '.8rem',
            background: 'var(--surface)',
            color: 'var(--muted)',
            border: '1.5px dashed var(--muted)',
          };

  return <span style={style}>{score}</span>;
}

function caseStatusTone(status: string): 'warn' | 'ok' | 'danger' | 'neutral' {
  if (status === 'IN_REVIEW') return 'warn';
  if (status === 'CLOSED_FALSE_POSITIVE') return 'ok';
  if (status === 'CLOSED_REPORTED') return 'danger';
  return 'neutral';
}

export function AmlQueueBackofficePage() {
  ensureAmlTranslations();
  const { t } = useTranslation();
  const nav = useNavigate();

  // W-AML-01 queue state
  const [tab, setTab] = useState<AlertStatus>('NEW');
  const [ruleCode, setRuleCode] = useState('');
  const [minScore, setMinScore] = useState('');
  const [maxScore, setMaxScore] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<'-riskScore' | 'riskScore' | '-createdAt' | 'createdAt'>('-riskScore');
  const [page, setPage] = useState(0);
  const pageSize = 50;

  const [queue, setQueue] = useState<AlertQueuePageDto | null>(null);
  const [loadingQueue, setLoadingQueue] = useState(true);
  const [queueError, setQueueError] = useState<string | null>(null);
  const [queueBanner, setQueueBanner] = useState<string | null>(null);
  const [takingAlertId, setTakingAlertId] = useState<string | null>(null);

  // W-AML-02 case detail state
  const [selectedCaseId, setSelectedCaseId] = useState<string | null>(null);
  const [caseDetails, setCaseDetails] = useState<AmlCaseDetailsDto | null>(null);
  const [loadingCase, setLoadingCase] = useState(false);
  const [caseError, setCaseError] = useState<string | null>(null);
  const [comment, setComment] = useState('');
  const [auditExpanded, setAuditExpanded] = useState(false);

  // Decision dialogs
  const [confirmReleaseOpen, setConfirmReleaseOpen] = useState(false);
  const [fnttDialogOpen, setFnttDialogOpen] = useState(false);
  const [fnttReason, setFnttReason] = useState('');
  const [selectedTxIds, setSelectedTxIds] = useState<string[]>([]);
  const [fnttError, setFnttError] = useState<string | null>(null);
  const [submittingFntt, setSubmittingFntt] = useState(false);

  const buildAlertsUrl = useCallback(() => {
    const params = new URLSearchParams();
    params.set('status', tab);
    params.set('sort', sort);
    params.set('page', String(page));
    params.set('size', String(pageSize));
    if (ruleCode) params.set('ruleCode', ruleCode);
    if (minScore.trim() !== '') params.set('minScore', minScore.trim());
    if (maxScore.trim() !== '') params.set('maxScore', maxScore.trim());
    if (fromDate) params.set('from', `${fromDate}T00:00:00Z`);
    if (toDate) params.set('to', `${toDate}T23:59:59Z`);
    if (search.trim() !== '') params.set('q', search.trim());
    return `/api/v1/aml/alerts?${params.toString()}`;
  }, [tab, sort, page, ruleCode, minScore, maxScore, fromDate, toDate, search]);

  const loadQueue = useCallback(
    async (silent = false) => {
      if (!silent) setLoadingQueue(true);
      try {
        const data = await apiFetch<AlertQueuePageDto>(buildAlertsUrl());
        setQueue(data);
        setQueueError(null);
      } catch (err) {
        setQueueError(translateAmlError(err, t));
      } finally {
        if (!silent) setLoadingQueue(false);
      }
    },
    [buildAlertsUrl, t],
  );

  // Initial load & reload on filter change
  useEffect(() => {
    if (selectedCaseId) return;
    void loadQueue(false);
  }, [loadQueue, selectedCaseId]);

  // AML-NFR-03: W-AML-01 reloads the alert list every 5 seconds while open.
  useEffect(() => {
    if (selectedCaseId) return;
    const id = window.setInterval(() => {
      void loadQueue(true);
    }, 5000);
    return () => window.clearInterval(id);
  }, [loadQueue, selectedCaseId]);

  const openCase = useCallback(
    async (caseId: string) => {
      setSelectedCaseId(caseId);
      setLoadingCase(true);
      setCaseError(null);
      setComment('');
      setAuditExpanded(false);
      try {
        const data = await apiFetch<AmlCaseDetailsDto>(`/api/v1/aml/cases/${caseId}`);
        setCaseDetails(data);
        // Pre-select the case's alert transactions for the Report to FNTT dialog.
        const defaultIds = data.transaction ? [data.transaction.id] : [];
        setSelectedTxIds(defaultIds);
      } catch (err) {
        setCaseError(translateAmlError(err, t));
        setCaseDetails(null);
      } finally {
        setLoadingCase(false);
      }
    },
    [t],
  );

  async function handleTakeAlert(alert: AlertQueueItemDto) {
    setTakingAlertId(alert.id);
    setQueueError(null);
    setQueueBanner(null);
    try {
      const created = await apiFetch<AmlCaseDto>('/api/v1/aml/cases', {
        method: 'POST',
        body: JSON.stringify({ alertId: alert.id }),
      });
      await openCase(created.id);
    } catch (err) {
      setQueueError(translateAmlError(err, t));
      // F2 A3: reload the queue if another officer took the alert first.
      await loadQueue(true);
    } finally {
      setTakingAlertId(null);
    }
  }

  async function handleConfirmRelease() {
    if (!caseDetails) return;
    setCaseError(null);
    try {
      await apiFetch<AmlCaseDto>(`/api/v1/aml/cases/${caseDetails.id}`, {
        method: 'PATCH',
        body: JSON.stringify({
          status: 'CLOSED_FALSE_POSITIVE',
          comment: comment.trim(),
        }),
      });
      setConfirmReleaseOpen(false);
      setSelectedCaseId(null);
      setCaseDetails(null);
      setQueueBanner(t('amlMod.releaseSuccessBanner'));
      await loadQueue(false);
    } catch (err) {
      setConfirmReleaseOpen(false);
      setCaseError(translateAmlError(err, t));
    }
  }

  async function handleSubmitFntt(e: React.FormEvent) {
    e.preventDefault();
    if (!caseDetails) return;
    if (!fnttReason.trim()) {
      setFnttError(t('amlMod.errors.VALIDATION_ERROR'));
      return;
    }
    setSubmittingFntt(true);
    setFnttError(null);
    try {
      const res = await apiFetch<FiuReportResponseDto>(
        `/api/v1/aml/cases/${caseDetails.id}/fiu-reports`,
        {
          method: 'POST',
          body: JSON.stringify({
            comment: comment.trim(),
            reason: fnttReason.trim(),
            relatedTransactionIds: selectedTxIds.length > 0 ? selectedTxIds : null,
          }),
        },
      );
      setFnttDialogOpen(false);
      setFnttReason('');
      setSelectedCaseId(null);
      setCaseDetails(null);
      setQueueBanner(t('amlMod.fnttSuccessBanner', { ref: res.fiuReportRef }));
      await loadQueue(false);
    } catch (err) {
      // W-AML-02 #8 / F2 A2: keep dialog open and show error when FNTT is unavailable.
      setFnttError(translateAmlError(err, t));
    } finally {
      setSubmittingFntt(false);
    }
  }

  function toggleSort(field: 'riskScore' | 'createdAt') {
    setPage(0);
    setSort((prev) => {
      if (prev === `-${field}`) return field;
      return `-${field}` as '-riskScore' | '-createdAt';
    });
  }

  function clearFilters() {
    setRuleCode('');
    setMinScore('');
    setMaxScore('');
    setFromDate('');
    setToDate('');
    setSearch('');
    setPage(0);
  }

  const historySummary = useMemo(() => {
    if (!caseDetails) return { maxVal: 0, total: 0 };
    let maxVal = 0;
    let total = 0;
    for (const day of caseDetails.history) {
      const v = Number.parseFloat(day.totalOutgoingAmountEur) || 0;
      total += v;
      if (v > maxVal) maxVal = v;
    }
    return { maxVal, total };
  }, [caseDetails]);

  // =========================================================================
  // W-AML-02: Case Details View
  // =========================================================================
  if (selectedCaseId) {
    const isClosed = caseDetails ? caseDetails.status !== 'IN_REVIEW' : false;
    const hasHeldAlert = caseDetails ? caseDetails.alerts.some((a) => a.held) : false;
    const canDecide = !isClosed && comment.trim().length > 0;
    const maxScoreInCase = caseDetails
      ? caseDetails.alerts.reduce((acc, a) => Math.max(acc, a.riskScore), 0)
      : 0;

    return (
      <div>
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: '.5rem', marginBottom: '1rem' }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: '.75rem' }}>
            <Button
              variant="secondary"
              type="button"
              onClick={() => {
                setSelectedCaseId(null);
                setCaseDetails(null);
              }}
            >
              &larr; {t('amlMod.backToQueue')}
            </Button>
            <h1 style={{ fontSize: '1.25rem', margin: 0 }}>{t('amlMod.caseDetailsTitle')}</h1>
          </div>
          {caseDetails && (
            <StatusLabel status={caseDetails.status} tone={caseStatusTone(caseDetails.status)} />
          )}
        </div>

        <ErrorBanner message={caseError} />

        {loadingCase || !caseDetails ? (
          <LoadingRows count={5} />
        ) : (
          <>
            {isClosed && (
              <div className="eb-banner-info" role="status">
                {t('amlMod.readOnlyNotice')}
              </div>
            )}

            {/* #1 Case Header */}
            <div className="eb-card">
              <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(180px, 1fr))', gap: '.75rem' }}>
                <div>
                  <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('amlMod.caseIdLabel')}</div>
                  <div style={{ fontWeight: 600, fontFamily: 'monospace', fontSize: '.85rem' }}>{caseDetails.id}</div>
                </div>
                <div>
                  <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('amlMod.assignedOfficerLabel')}</div>
                  <div style={{ fontWeight: 600, fontFamily: 'monospace', fontSize: '.85rem' }}>{caseDetails.assignedEmployeeId.slice(0, 8)}</div>
                </div>
                <div>
                  <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('amlMod.openedAtLabel')}</div>
                  <div style={{ fontWeight: 600 }}>{formatVilniusDateTime(caseDetails.openedAt)}</div>
                </div>
                {caseDetails.closedAt && (
                  <div>
                    <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('amlMod.closedAtLabel')}</div>
                    <div style={{ fontWeight: 600 }}>{formatVilniusDateTime(caseDetails.closedAt)}</div>
                  </div>
                )}
                {!isClosed && hasHeldAlert && (
                  <div>
                    <div style={{ fontSize: '.78rem', color: 'var(--danger)' }}>{t('amlMod.heldForLabel')}</div>
                    <div style={{ fontWeight: 700, color: 'var(--danger)' }}>
                      {formatRelativeAge(caseDetails.transaction?.createdAt ?? caseDetails.openedAt)}
                    </div>
                  </div>
                )}
              </div>
              {caseDetails.comment && (
                <div style={{ marginTop: '.75rem', paddingTop: '.75rem', borderTop: '1px solid var(--border)', fontSize: '.9rem' }}>
                  <strong>{t('common.comment')}:</strong> {caseDetails.comment}
                </div>
              )}
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', gap: '.9rem' }}>
              {/* #2 Triggered Rules with weights & total score */}
              <div className="eb-card">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '.65rem' }}>
                  <h2 style={{ fontSize: '1rem', margin: 0 }}>{t('amlMod.triggeredRulesTitle')}</h2>
                  <div style={{ display: 'flex', alignItems: 'center', gap: '.4rem' }}>
                    <span style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{t('amlMod.totalScoreLabel')}:</span>
                    <RiskScoreBadge score={maxScoreInCase} />
                  </div>
                </div>
                {caseDetails.alerts.map((al) => (
                  <div key={al.id} style={{ padding: '.6rem', border: '1px solid var(--border)', borderRadius: 8, marginBottom: '.5rem' }}>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '.5rem', marginBottom: '.4rem' }}>
                      <span style={{ fontFamily: 'monospace', fontSize: '.8rem' }}>{al.id.slice(0, 8)}…</span>
                      <div style={{ display: 'flex', gap: '.35rem', alignItems: 'center' }}>
                        {al.held && <StatusLabel status={t('amlMod.holdLabel')} tone="danger" />}
                        <RiskScoreBadge score={al.riskScore} />
                      </div>
                    </div>
                    {al.reason === 'SCREENING_FAILED' ? (
                      <div style={{ color: 'var(--danger)', fontWeight: 600, fontSize: '.88rem' }}>
                        {t('amlMod.screeningFailed')}
                      </div>
                    ) : al.rules.length === 0 ? (
                      <div style={{ color: 'var(--muted)', fontSize: '.85rem' }}>AML-03 / KYC Hold</div>
                    ) : (
                      <ul style={{ margin: 0, paddingLeft: '1.1rem', fontSize: '.88rem' }}>
                        {al.rules.map((r) => (
                          <li key={r.code}>
                            <strong>{r.code}</strong> — {r.name} ({t('amlMod.weightLabel')}: {r.weight})
                          </li>
                        ))}
                      </ul>
                    )}
                  </div>
                ))}
              </div>

              {/* #3 Transaction Details */}
              <div className="eb-card">
                <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('amlMod.transactionTitle')}</h2>
                {!caseDetails.transaction ? (
                  <p style={{ color: 'var(--muted)', margin: 0 }}>{t('amlMod.noTransaction')}</p>
                ) : (
                  <dl style={{ display: 'grid', gridTemplateColumns: '140px 1fr', rowGap: '.4rem', margin: 0, fontSize: '.88rem' }}>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.amountLabel')}</dt>
                    <dd style={{ margin: 0, fontWeight: 700 }}>{caseDetails.transaction.amount} {caseDetails.transaction.currency}</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.amountEurLabel')}</dt>
                    <dd style={{ margin: 0 }}>{caseDetails.transaction.amountEur} EUR</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.sourceLabel')}</dt>
                    <dd style={{ margin: 0 }}>{caseDetails.transaction.source}</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.counterpartyLabel')}</dt>
                    <dd style={{ margin: 0 }}>{caseDetails.transaction.counterpartyName || '—'}</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.ibanLabel')}</dt>
                    <dd style={{ margin: 0, fontFamily: 'monospace', fontSize: '.82rem' }}>{caseDetails.transaction.counterpartyIban || '—'}</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.countryLabel')}</dt>
                    <dd style={{ margin: 0 }}>{caseDetails.transaction.counterpartyCountry || '—'}</dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.statusLabel')}</dt>
                    <dd style={{ margin: 0 }}><StatusLabel status={caseDetails.transaction.status} tone={caseDetails.transaction.status === 'ON_HOLD' ? 'danger' : 'neutral'} /></dd>
                    <dt style={{ color: 'var(--muted)' }}>{t('amlMod.timeLabel')}</dt>
                    <dd style={{ margin: 0 }}>{formatVilniusDateTime(caseDetails.transaction.createdAt)}</dd>
                  </dl>
                )}
              </div>

              {/* #4 Customer Panel + Open profile link + Earlier cases */}
              <div className="eb-card">
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '.6rem' }}>
                  <h2 style={{ fontSize: '1rem', margin: 0 }}>{t('amlMod.customerTitle')}</h2>
                  <Button variant="secondary" type="button" onClick={() => nav('/backoffice/customers')} style={{ minHeight: 34, padding: '.25rem .65rem', fontSize: '.82rem' }}>
                    {t('amlMod.openProfileLink')}
                  </Button>
                </div>
                <dl style={{ display: 'grid', gridTemplateColumns: '140px 1fr', rowGap: '.35rem', margin: 0, fontSize: '.88rem' }}>
                  <dt style={{ color: 'var(--muted)' }}>{t('amlMod.colCustomer')}</dt>
                  <dd style={{ margin: 0, fontWeight: 600 }}>{caseDetails.customer.name || caseDetails.customer.id}</dd>
                  <dt style={{ color: 'var(--muted)' }}>{t('amlMod.customerTypeLabel')}</dt>
                  <dd style={{ margin: 0 }}>{caseDetails.customer.type}</dd>
                  <dt style={{ color: 'var(--muted)' }}>{t('amlMod.kycRiskLabel')}</dt>
                  <dd style={{ margin: 0 }}>
                    <StatusLabel
                      status={caseDetails.customer.kycRiskLevel ?? 'LOW'}
                      tone={caseDetails.customer.kycRiskLevel === 'HIGH' ? 'danger' : caseDetails.customer.kycRiskLevel === 'MEDIUM' ? 'warn' : 'ok'}
                    />
                  </dd>
                  <dt style={{ color: 'var(--muted)' }}>{t('amlMod.customerSinceLabel')}</dt>
                  <dd style={{ margin: 0 }}>{caseDetails.customer.customerSince || '—'}</dd>
                </dl>
                <div style={{ marginTop: '.75rem', paddingTop: '.65rem', borderTop: '1px solid var(--border)' }}>
                  <div style={{ fontSize: '.82rem', fontWeight: 600, marginBottom: '.35rem' }}>{t('amlMod.earlierCasesTitle')}</div>
                  {caseDetails.earlierCases.length === 0 ? (
                    <div style={{ fontSize: '.82rem', color: 'var(--muted)' }}>{t('amlMod.noEarlierCases')}</div>
                  ) : (
                    <ul style={{ margin: 0, paddingLeft: '1rem', fontSize: '.82rem' }}>
                      {caseDetails.earlierCases.map((ec) => (
                        <li key={ec.id} style={{ marginBottom: '.2rem' }}>
                          <button
                            type="button"
                            onClick={() => void openCase(ec.id)}
                            style={{ background: 'none', border: 'none', padding: 0, textDecoration: 'underline', cursor: 'pointer', fontFamily: 'monospace' }}
                          >
                            {ec.id.slice(0, 8)}…
                          </button>{' '}
                          — {ec.status} ({formatVilniusDateTime(ec.closedAt)})
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              </div>
            </div>

            {/* #5 90-day Outgoing EUR Bar Chart */}
            <div className="eb-card">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'baseline', flexWrap: 'wrap', gap: '.5rem', marginBottom: '.65rem' }}>
                <h2 style={{ fontSize: '1rem', margin: 0 }}>{t('amlMod.historyTitle')}</h2>
                <div style={{ fontSize: '.82rem', color: 'var(--muted)' }}>
                  {t('amlMod.historyTotalLabel')}: <strong>{historySummary.total.toFixed(2)} EUR</strong> · {t('amlMod.historyMaxDayLabel')}: <strong>{historySummary.maxVal.toFixed(2)} EUR</strong>
                </div>
              </div>
              <div
                style={{
                  display: 'flex',
                  alignItems: 'flex-end',
                  gap: 2,
                  height: 120,
                  padding: '.5rem .25rem 0',
                  borderBottom: '1px solid var(--border)',
                  overflowX: 'auto',
                }}
                aria-label={t('amlMod.historyTitle')}
              >
                {caseDetails.history.map((day) => {
                  const val = Number.parseFloat(day.totalOutgoingAmountEur) || 0;
                  const pct = historySummary.maxVal > 0 ? Math.max(val > 0 ? 6 : 2, Math.round((val / historySummary.maxVal) * 100)) : 2;
                  return (
                    <div
                      key={day.date}
                      title={`${day.date}: ${day.totalOutgoingAmountEur} EUR`}
                      style={{
                        flex: '1 0 4px',
                        height: `${pct}%`,
                        background: val > 0 ? 'var(--ink)' : '#e5e7eb',
                        borderRadius: '2px 2px 0 0',
                      }}
                    />
                  );
                })}
              </div>
              <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: '.75rem', color: 'var(--muted)', marginTop: '.25rem' }}>
                <span>{caseDetails.history[0]?.date}</span>
                <span>{caseDetails.history[caseDetails.history.length - 1]?.date}</span>
              </div>
            </div>

            {/* #6, #7, #8 Comment & Decision Actions (hidden when case is closed) */}
            {!isClosed && (
              <div className="eb-card">
                <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('amlMod.decisionTitle')}</h2>
                <div className="eb-field">
                  <label className="eb-label" htmlFor="aml-case-comment">{t('amlMod.commentLabel')}</label>
                  <textarea
                    id="aml-case-comment"
                    className="eb-textarea"
                    rows={3}
                    placeholder={t('amlMod.commentPlaceholder')}
                    value={comment}
                    onChange={(e) => setComment(e.target.value)}
                  />
                </div>
                <div style={{ display: 'flex', gap: '.75rem', flexWrap: 'wrap' }}>
                  <Button
                    variant="primary"
                    type="button"
                    disabled={!canDecide}
                    disabledHint={t('amlMod.errors.COMMENT_REQUIRED')}
                    onClick={() => setConfirmReleaseOpen(true)}
                  >
                    {hasHeldAlert ? t('amlMod.releaseBtn') : t('amlMod.closeFalsePositiveBtn')}
                  </Button>
                  <Button
                    variant="destructive"
                    type="button"
                    disabled={!canDecide}
                    disabledHint={t('amlMod.errors.COMMENT_REQUIRED')}
                    onClick={() => {
                      setFnttError(null);
                      setFnttDialogOpen(true);
                    }}
                  >
                    {t('amlMod.reportFnttBtn')}
                  </Button>
                </div>
              </div>
            )}

            {/* #9 Expandable Audit Trail */}
            <div className="eb-card">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <h2 style={{ fontSize: '1rem', margin: 0 }}>
                  {t('amlMod.auditSectionTitle')} ({caseDetails.audit.length})
                </h2>
                <Button variant="secondary" type="button" onClick={() => setAuditExpanded((v) => !v)} style={{ minHeight: 36, padding: '.25rem .75rem', fontSize: '.82rem' }}>
                  {auditExpanded ? t('amlMod.hideAudit') : t('amlMod.showAudit')}
                </Button>
              </div>
              {auditExpanded && (
                <div style={{ marginTop: '.75rem' }}>
                  {caseDetails.audit.length === 0 ? (
                    <p style={{ color: 'var(--muted)', margin: 0 }}>{t('amlMod.noAuditEntries')}</p>
                  ) : (
                    <div className="eb-table-wrap">
                      <table className="eb-table">
                        <thead>
                          <tr>
                            <th>{t('amlMod.auditTime')}</th>
                            <th>{t('amlMod.auditEmployee')}</th>
                            <th>{t('amlMod.auditAction')}</th>
                            <th>{t('amlMod.auditOldValue')}</th>
                            <th>{t('amlMod.auditNewValue')}</th>
                          </tr>
                        </thead>
                        <tbody>
                          {caseDetails.audit.map((entry, idx) => (
                            <tr key={`${entry.time}-${idx}`}>
                              <td style={{ whiteSpace: 'nowrap' }}>{formatVilniusDateTime(entry.time)}</td>
                              <td>{entry.employeeName}</td>
                              <td><StatusLabel status={entry.action} /></td>
                              <td style={{ fontFamily: 'monospace', fontSize: '.75rem', maxWidth: 240, wordBreak: 'break-all' }}>{entry.oldValue || '—'}</td>
                              <td style={{ fontFamily: 'monospace', fontSize: '.75rem', maxWidth: 240, wordBreak: 'break-all' }}>{entry.newValue || '—'}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}
                </div>
              )}
            </div>

            {/* Confirmation Dialog for Release / Close as false positive */}
            <ConfirmationDialog
              open={confirmReleaseOpen}
              sentence={hasHeldAlert ? t('amlMod.releaseConfirmHeld') : t('amlMod.releaseConfirmNoHold')}
              onCancel={() => setConfirmReleaseOpen(false)}
              onConfirm={handleConfirmRelease}
            />

            {/* Report to FNTT Modal Dialog (W-AML-02 #8) */}
            {fnttDialogOpen && (
              <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
                <div className="eb-modal" style={{ maxWidth: 560, maxHeight: '90vh', overflowY: 'auto' }}>
                  <h3 style={{ marginTop: 0 }}>{t('amlMod.fnttDialogTitle')}</h3>
                  <form onSubmit={handleSubmitFntt}>
                    <div className="eb-field">
                      <label className="eb-label" htmlFor="fntt-reason">{t('amlMod.fnttReasonLabel')}</label>
                      <textarea
                        id="fntt-reason"
                        className="eb-textarea"
                        rows={3}
                        placeholder={t('amlMod.fnttReasonPlaceholder')}
                        value={fnttReason}
                        onChange={(e) => setFnttReason(e.target.value)}
                      />
                    </div>

                    <div className="eb-field">
                      <span className="eb-label">{t('amlMod.fnttTransactionsLabel')}</span>
                      {caseDetails.transactions.length === 0 ? (
                        <div style={{ fontSize: '.85rem', color: 'var(--muted)' }}>{t('amlMod.fnttNoTransactions')}</div>
                      ) : (
                        <div style={{ maxHeight: 200, overflowY: 'auto', border: '1px solid var(--border)', borderRadius: 8, padding: '.5rem' }}>
                          {caseDetails.transactions.map((tx) => {
                            const checked = selectedTxIds.includes(tx.id);
                            return (
                              <label
                                key={tx.id}
                                style={{ display: 'flex', alignItems: 'center', gap: '.5rem', padding: '.3rem 0', fontSize: '.84rem', cursor: 'pointer' }}
                              >
                                <input
                                  type="checkbox"
                                  checked={checked}
                                  onChange={() => {
                                    setSelectedTxIds((prev) =>
                                      checked ? prev.filter((id) => id !== tx.id) : [...prev, tx.id],
                                    );
                                  }}
                                />
                                <span>
                                  <strong>{tx.amount} {tx.currency}</strong> ({tx.direction}) — {tx.counterpartyName || '—'} · {formatVilniusDateTime(tx.createdAt)} [{tx.status}]
                                </span>
                              </label>
                            );
                          })}
                        </div>
                      )}
                    </div>

                    <ErrorBanner message={fnttError} />

                    <div style={{ display: 'flex', justifyContent: 'flex-end', gap: '.6rem', marginTop: '.75rem' }}>
                      <Button variant="secondary" type="button" onClick={() => setFnttDialogOpen(false)} disabled={submittingFntt}>
                        {t('common.cancel')}
                      </Button>
                      <Button variant="destructive" type="submit" disabled={submittingFntt || !fnttReason.trim()}>
                        {t('amlMod.fnttSubmitBtn')}
                      </Button>
                    </div>
                  </form>
                </div>
              </div>
            )}
          </>
        )}
      </div>
    );
  }

  // =========================================================================
  // W-AML-01: AML Task Queue View
  // =========================================================================
  const totalPages = queue ? Math.max(1, Math.ceil(queue.totalItems / queue.size)) : 1;

  return (
    <div>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '.5rem' }}>
        <PageHeader title={t('amlMod.queueTitle')} />
        <div style={{ display: 'flex', alignItems: 'center', gap: '.6rem', marginBottom: '1rem' }}>
          <span style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('amlMod.autoRefreshHint')}</span>
          <Button variant="secondary" type="button" onClick={() => void loadQueue(false)} style={{ minHeight: 36, padding: '.25rem .7rem', fontSize: '.82rem' }}>
            {t('amlMod.refreshBtn')}
          </Button>
        </div>
      </div>

      {queueBanner && (
        <div className="eb-banner-info" role="status" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
          <span>{queueBanner}</span>
          <button type="button" onClick={() => setQueueBanner(null)} style={{ background: 'none', border: 'none', cursor: 'pointer', fontWeight: 700 }}>&times;</button>
        </div>
      )}
      <ErrorBanner message={queueError} />

      {/* #1 Tabs: New, In case, Closed */}
      <div style={{ display: 'flex', gap: '.45rem', marginBottom: '.9rem', flexWrap: 'wrap' }}>
        {(['NEW', 'IN_CASE', 'CLOSED'] as AlertStatus[]).map((statusTab) => {
          const label =
            statusTab === 'NEW'
              ? t('amlMod.tabNew')
              : statusTab === 'IN_CASE'
                ? t('amlMod.tabInCase')
                : t('amlMod.tabClosed');
          return (
            <Button
              key={statusTab}
              type="button"
              variant={tab === statusTab ? 'primary' : 'secondary'}
              onClick={() => {
                setTab(statusTab);
                setPage(0);
              }}
            >
              {label}
            </Button>
          );
        })}
      </div>

      {/* #2 & #3 Filters (AML-13) + Search */}
      <div className="eb-card">
        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: '.65rem', alignItems: 'end' }}>
          <div className="eb-field" style={{ marginBottom: 0, gridColumn: 'span 2' }}>
            <label className="eb-label" htmlFor="aml-search">{t('amlMod.searchLabel')}</label>
            <input
              id="aml-search"
              type="search"
              className="eb-input"
              placeholder={t('amlMod.searchPlaceholder')}
              value={search}
              onChange={(e) => {
                setSearch(e.target.value);
                setPage(0);
              }}
            />
          </div>
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-rule">{t('amlMod.ruleFilter')}</label>
            <select
              id="aml-rule"
              className="eb-select"
              value={ruleCode}
              onChange={(e) => {
                setRuleCode(e.target.value);
                setPage(0);
              }}
            >
              <option value="">{t('amlMod.allRules')}</option>
              <option value="R1">R1 — Large amount</option>
              <option value="R2">R2 — Structuring</option>
              <option value="R3">R3 — High-risk country</option>
            </select>
          </div>
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-min-score">{t('amlMod.minScore')}</label>
            <input
              id="aml-min-score"
              type="number"
              min={0}
              max={100}
              className="eb-input"
              value={minScore}
              onChange={(e) => {
                setMinScore(e.target.value);
                setPage(0);
              }}
            />
          </div>
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-max-score">{t('amlMod.maxScore')}</label>
            <input
              id="aml-max-score"
              type="number"
              min={0}
              max={100}
              className="eb-input"
              value={maxScore}
              onChange={(e) => {
                setMaxScore(e.target.value);
                setPage(0);
              }}
            />
          </div>
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-from">{t('amlMod.fromDate')}</label>
            <input
              id="aml-from"
              type="date"
              className="eb-input"
              value={fromDate}
              onChange={(e) => {
                setFromDate(e.target.value);
                setPage(0);
              }}
            />
          </div>
          <div className="eb-field" style={{ marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-to">{t('amlMod.toDate')}</label>
            <input
              id="aml-to"
              type="date"
              className="eb-input"
              value={toDate}
              onChange={(e) => {
                setToDate(e.target.value);
                setPage(0);
              }}
            />
          </div>
          <div>
            <Button variant="secondary" type="button" onClick={clearFilters} style={{ width: '100%' }}>
              {t('amlMod.clearFilters')}
            </Button>
          </div>
        </div>
      </div>

      {/* #4, #5, #6 Alerts Table */}
      {loadingQueue && !queue ? (
        <LoadingRows count={4} />
      ) : !queue || queue.items.length === 0 ? (
        <EmptyState sentence={t('amlMod.noAlerts')} />
      ) : (
        <>
          <div className="eb-table-wrap">
            <table className="eb-table">
              <thead>
                <tr>
                  <th>
                    <button
                      type="button"
                      onClick={() => toggleSort('riskScore')}
                      style={{ background: 'none', border: 'none', fontWeight: 700, cursor: 'pointer', padding: 0 }}
                    >
                      {t('amlMod.colScore')} {sort === '-riskScore' ? '↓' : sort === 'riskScore' ? '↑' : ''}
                    </button>
                  </th>
                  <th>{t('amlMod.colAlertId')}</th>
                  <th>{t('amlMod.colCustomer')}</th>
                  <th>{t('amlMod.colRule')}</th>
                  <th>{t('amlMod.colAmount')}</th>
                  <th>
                    <button
                      type="button"
                      onClick={() => toggleSort('createdAt')}
                      style={{ background: 'none', border: 'none', fontWeight: 700, cursor: 'pointer', padding: 0 }}
                    >
                      {t('amlMod.colAge')} {sort === '-createdAt' ? '↓' : sort === 'createdAt' ? '↑' : ''}
                    </button>
                  </th>
                  <th>{t('amlMod.colFlags')}</th>
                  <th>{t('amlMod.colAction')}</th>
                </tr>
              </thead>
              <tbody>
                {queue.items.map((alert) => {
                  const ruleDisplay =
                    alert.reason === 'SCREENING_FAILED'
                      ? t('amlMod.screeningFailed')
                      : alert.ruleCodes.length > 0
                        ? alert.ruleCodes.join(', ')
                        : 'HOLD';

                  return (
                    <tr
                      key={alert.id}
                      onClick={() => {
                        if (alert.caseId) void openCase(alert.caseId);
                      }}
                      style={{ cursor: alert.caseId ? 'pointer' : 'default' }}
                    >
                      <td><RiskScoreBadge score={alert.riskScore} /></td>
                      <td style={{ fontFamily: 'monospace', fontSize: '.8rem' }} title={alert.id}>{alert.id.slice(0, 8)}…</td>
                      <td style={{ fontWeight: 600 }}>{alert.customerName}</td>
                      <td>{ruleDisplay}</td>
                      <td style={{ whiteSpace: 'nowrap', fontWeight: 600 }}>{alert.amount} {alert.currency}</td>
                      <td title={formatVilniusDateTime(alert.createdAt)} style={{ whiteSpace: 'nowrap' }}>{formatRelativeAge(alert.createdAt)}</td>
                      <td>
                        {alert.held ? (
                          <StatusLabel status={t('amlMod.holdLabel')} tone="danger" />
                        ) : (
                          <StatusLabel status={alert.source} />
                        )}
                      </td>
                      <td onClick={(e) => e.stopPropagation()}>
                        {alert.status === 'NEW' ? (
                          <Button
                            variant="primary"
                            type="button"
                            disabled={takingAlertId === alert.id}
                            onClick={() => void handleTakeAlert(alert)}
                            style={{ minHeight: 36, padding: '.25rem .75rem', fontSize: '.82rem' }}
                          >
                            {t('amlMod.takeBtn')}
                          </Button>
                        ) : alert.caseId ? (
                          <Button
                            variant="secondary"
                            type="button"
                            onClick={() => void openCase(alert.caseId!)}
                            style={{ minHeight: 36, padding: '.25rem .75rem', fontSize: '.82rem' }}
                          >
                            {t('amlMod.openCaseBtn')}
                          </Button>
                        ) : (
                          '—'
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>

          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginTop: '.75rem', flexWrap: 'wrap', gap: '.5rem' }}>
            <span style={{ fontSize: '.85rem', color: 'var(--muted)' }}>
              {t('amlMod.pageInfo', { page: page + 1, totalPages, total: queue.totalItems })}
            </span>
            <div style={{ display: 'flex', gap: '.5rem' }}>
              <Button variant="secondary" type="button" disabled={page === 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>
                {t('amlMod.prevPage')}
              </Button>
              <Button variant="secondary" type="button" disabled={page + 1 >= totalPages} onClick={() => setPage((p) => p + 1)}>
                {t('amlMod.nextPage')}
              </Button>
            </div>
          </div>
        </>
      )}
    </div>
  );
}
