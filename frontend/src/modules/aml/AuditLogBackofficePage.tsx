import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch } from '../../shared/api/httpClient';
import {
  Button,
  EmptyState,
  ErrorBanner,
  LoadingRows,
  PageHeader,
  StatusLabel,
} from '../../shared/components';
import { ensureAmlTranslations } from './i18n';
import {
  AlertQueuePageDto,
  AmlCaseDetailsDto,
  formatVilniusDateTime,
} from './types';

interface CaseOption {
  caseId: string;
  customerName: string;
  alertStatus: string;
  riskScore: number;
  createdAt: string;
}

export function AuditLogBackofficePage() {
  ensureAmlTranslations();
  const { t } = useTranslation();

  const [caseOptions, setCaseOptions] = useState<CaseOption[]>([]);
  const [loadingList, setLoadingList] = useState(true);
  const [listError, setListError] = useState<string | null>(null);

  const [manualCaseId, setManualCaseId] = useState('');
  const [selectedCase, setSelectedCase] = useState<AmlCaseDetailsDto | null>(null);
  const [loadingAudit, setLoadingAudit] = useState(false);
  const [auditError, setAuditError] = useState<string | null>(null);

  const translateErr = useCallback(
    (err: unknown) => {
      if (err instanceof ApiError) {
        const key = `amlMod.errors.${err.code}`;
        const translated = t(key);
        if (translated !== key) return translated;
        return err.message || t('amlMod.errors.UNKNOWN');
      }
      return t('amlMod.errors.UNKNOWN');
    },
    [t],
  );

  const loadRecentCases = useCallback(async () => {
    setLoadingList(true);
    setListError(null);
    try {
      const [inCase, closed] = await Promise.all([
        apiFetch<AlertQueuePageDto>('/api/v1/aml/alerts?status=IN_CASE&sort=-createdAt&page=0&size=50'),
        apiFetch<AlertQueuePageDto>('/api/v1/aml/alerts?status=CLOSED&sort=-createdAt&page=0&size=50'),
      ]);

      const byCaseId = new Map<string, CaseOption>();
      for (const item of [...inCase.items, ...closed.items]) {
        if (!item.caseId || byCaseId.has(item.caseId)) continue;
        byCaseId.set(item.caseId, {
          caseId: item.caseId,
          customerName: item.customerName,
          alertStatus: item.status,
          riskScore: item.riskScore,
          createdAt: item.createdAt,
        });
      }
      setCaseOptions(Array.from(byCaseId.values()));
    } catch (err) {
      setListError(translateErr(err));
    } finally {
      setLoadingList(false);
    }
  }, [translateErr]);

  useEffect(() => {
    void loadRecentCases();
  }, [loadRecentCases]);

  const loadCaseAudit = useCallback(
    async (caseId: string) => {
      const trimmed = caseId.trim();
      if (!trimmed) return;
      setLoadingAudit(true);
      setAuditError(null);
      try {
        const details = await apiFetch<AmlCaseDetailsDto>(`/api/v1/aml/cases/${trimmed}`);
        setSelectedCase(details);
      } catch (err) {
        setAuditError(translateErr(err));
        setSelectedCase(null);
      } finally {
        setLoadingAudit(false);
      }
    },
    [translateErr],
  );

  function handleLookupSubmit(e: React.FormEvent) {
    e.preventDefault();
    void loadCaseAudit(manualCaseId);
  }

  return (
    <div>
      <PageHeader title={t('amlMod.auditPageTitle')} />
      <p style={{ color: 'var(--muted)', marginTop: '-.5rem', marginBottom: '1rem', fontSize: '.9rem' }}>
        {t('amlMod.auditPageSubtitle')}
      </p>

      <div className="eb-card">
        <form onSubmit={handleLookupSubmit} style={{ display: 'flex', gap: '.6rem', flexWrap: 'wrap', alignItems: 'end' }}>
          <div className="eb-field" style={{ flex: '1 1 280px', marginBottom: 0 }}>
            <label className="eb-label" htmlFor="aml-audit-case-id">{t('amlMod.caseIdLabel')}</label>
            <input
              id="aml-audit-case-id"
              className="eb-input"
              placeholder={t('amlMod.auditLookupPlaceholder')}
              value={manualCaseId}
              onChange={(e) => setManualCaseId(e.target.value)}
            />
          </div>
          <Button variant="primary" type="submit" disabled={!manualCaseId.trim() || loadingAudit}>
            {t('amlMod.auditLookupBtn')}
          </Button>
          <Button variant="secondary" type="button" onClick={() => void loadRecentCases()} disabled={loadingList}>
            {t('amlMod.refreshBtn')}
          </Button>
        </form>
      </div>

      <ErrorBanner message={listError} />

      <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))', gap: '.9rem', alignItems: 'start' }}>
        <div className="eb-card">
          <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('amlMod.auditCasesListTitle')}</h2>
          {loadingList ? (
            <LoadingRows count={3} />
          ) : caseOptions.length === 0 ? (
            <EmptyState sentence={t('amlMod.noAlerts')} />
          ) : (
            <div style={{ display: 'flex', flexDirection: 'column', gap: '.45rem' }}>
              {caseOptions.map((c) => (
                <button
                  key={c.caseId}
                  type="button"
                  onClick={() => {
                    setManualCaseId(c.caseId);
                    void loadCaseAudit(c.caseId);
                  }}
                  style={{
                    textAlign: 'left',
                    padding: '.6rem .75rem',
                    borderRadius: 8,
                    border: selectedCase?.id === c.caseId ? '2px solid var(--ink)' : '1px solid var(--border)',
                    background: 'var(--surface)',
                    cursor: 'pointer',
                  }}
                >
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '.5rem' }}>
                    <strong style={{ fontSize: '.88rem' }}>{c.customerName}</strong>
                    <StatusLabel status={c.alertStatus} />
                  </div>
                  <div style={{ fontSize: '.78rem', color: 'var(--muted)', fontFamily: 'monospace', marginTop: '.2rem' }}>
                    {c.caseId} · {formatVilniusDateTime(c.createdAt)}
                  </div>
                </button>
              ))}
            </div>
          )}
        </div>

        <div className="eb-card">
          <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('amlMod.auditSectionTitle')}</h2>
          <ErrorBanner message={auditError} />
          {loadingAudit ? (
            <LoadingRows count={3} />
          ) : !selectedCase ? (
            <p style={{ color: 'var(--muted)', margin: 0 }}>{t('amlMod.auditSelectHint')}</p>
          ) : selectedCase.audit.length === 0 ? (
            <EmptyState sentence={t('amlMod.noAuditEntries')} />
          ) : (
            <>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '.65rem', flexWrap: 'wrap', gap: '.4rem' }}>
                <span style={{ fontFamily: 'monospace', fontSize: '.82rem' }}>{selectedCase.id}</span>
                <StatusLabel status={selectedCase.status} />
              </div>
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
                    {selectedCase.audit.map((entry, idx) => (
                      <tr key={`${entry.time}-${idx}`}>
                        <td style={{ whiteSpace: 'nowrap' }}>{formatVilniusDateTime(entry.time)}</td>
                        <td>{entry.employeeName}</td>
                        <td><StatusLabel status={entry.action} /></td>
                        <td style={{ fontFamily: 'monospace', fontSize: '.75rem', wordBreak: 'break-all' }}>{entry.oldValue || '—'}</td>
                        <td style={{ fontFamily: 'monospace', fontSize: '.75rem', wordBreak: 'break-all' }}>{entry.newValue || '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  );
}
