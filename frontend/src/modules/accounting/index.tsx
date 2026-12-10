import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { Button, ConfirmationDialog, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';

interface LedgerEntry { id: string; entryDate: string; accountCode: string; accountName: string; debit: number; credit: number; currency: string; referenceId: string; }
interface FlaggedTx { id: string; sourceModule: string; reason: string; status: string; }

export function AccountingConsolePage() {
  const { t } = useTranslation();
  const [tab, setTab] = useState<'ledger' | 'discrepancies'>('ledger');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [ledger, setLedger] = useState<{ items: LedgerEntry[]; totalDebit: number; totalCredit: number }>({ items: [], totalDebit: 0, totalCredit: 0 });
  const [reportType, setReportType] = useState<'TRIAL_BALANCE' | 'BALANCE_SHEET' | 'INCOME_STATEMENT'>('TRIAL_BALANCE');
  const [report, setReport] = useState<unknown>(null);
  const [flagged, setFlagged] = useState<FlaggedTx[]>([]);
  const [resolveId, setResolveId] = useState<string | null>(null);

  async function loadLedger() {
    setLoading(true); setError(null);
    try {
      const q = new URLSearchParams(); if (from) q.set('from', from); if (to) q.set('to', to);
      setLedger(await apiFetch(`/api/v1/admin/ledger/entries${q.toString() ? `?${q}` : ''}`));
    } catch (e) { setError(e instanceof ApiError ? e.message : 'Failed'); } finally { setLoading(false); }
  }
  async function loadDisc() {
    setLoading(true); setError(null);
    try {
      const runs = await apiFetch<Array<{ flaggedTransactions?: FlaggedTx[] }>>('/api/v1/admin/ledger/discrepancies');
      setFlagged(runs.flatMap((r) => r.flaggedTransactions || []));
    } catch (e) { setError(e instanceof ApiError ? e.message : 'Failed'); } finally { setLoading(false); }
  }
  useEffect(() => { void (tab === 'ledger' ? loadLedger() : loadDisc()); }, [tab]);

  return (
    <div>
      <PageHeader title={t('accounting.title')} />
      <div style={{ display: 'flex', gap: '.5rem', marginBottom: '1rem' }}>
        <Button type="button" variant={tab === 'ledger' ? 'primary' : 'secondary'} onClick={() => setTab('ledger')}>{t('accounting.tabLedger')}</Button>
        <Button type="button" variant={tab === 'discrepancies' ? 'primary' : 'secondary'} onClick={() => setTab('discrepancies')}>{t('accounting.tabDiscrepancies')}</Button>
      </div>
      <ErrorBanner message={error} />
      {loading ? <LoadingRows count={4} /> : tab === 'ledger' ? (
        <>
          <div className="eb-card" style={{ display: 'flex', gap: '.75rem', flexWrap: 'wrap', alignItems: 'flex-end' }}>
            <div className="eb-field" style={{ marginBottom: 0 }}><label className="eb-label">{t('accounting.from')}</label><input type="date" className="eb-input" value={from} onChange={(e) => setFrom(e.target.value)} /></div>
            <div className="eb-field" style={{ marginBottom: 0 }}><label className="eb-label">{t('accounting.to')}</label><input type="date" className="eb-input" value={to} onChange={(e) => setTo(e.target.value)} /></div>
            <Button variant="secondary" type="button" onClick={loadLedger}>{t('accounting.filter')}</Button>
            <Button variant="primary" type="button" onClick={async () => { await apiFetch('/api/v1/admin/ledger/eod-runs', { method: 'POST', body: '{}' }); await loadLedger(); }}>{t('accounting.runEod')}</Button>
          </div>
          <div className="eb-card" style={{ display: 'flex', gap: '2rem' }}>
            <div><div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{t('accounting.totalDebit')}</div><strong>{ledger.totalDebit.toFixed(2)}</strong></div>
            <div><div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{t('accounting.totalCredit')}</div><strong>{ledger.totalCredit.toFixed(2)}</strong></div>
          </div>
          {ledger.items.length === 0 ? <EmptyState /> : (
            <div className="eb-table-wrap" style={{ marginBottom: '1rem' }}>
              <table className="eb-table">
                <thead><tr><th>{t('accounting.entryDate')}</th><th>{t('accounting.account')}</th><th>{t('accounting.debit')}</th><th>{t('accounting.credit')}</th><th>{t('accounting.currency')}</th><th>{t('accounting.reference')}</th></tr></thead>
                <tbody>{ledger.items.map((x) => <tr key={x.id}><td>{x.entryDate}</td><td>{x.accountCode} {x.accountName}</td><td>{x.debit.toFixed(2)}</td><td>{x.credit.toFixed(2)}</td><td>{x.currency}</td><td><code>{x.referenceId}</code></td></tr>)}</tbody>
              </table>
            </div>
          )}
          <div className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('accounting.reportsTitle')}</h2>
            <div style={{ display: 'flex', gap: '.75rem', flexWrap: 'wrap' }}>
              <select className="eb-select" value={reportType} onChange={(e) => setReportType(e.target.value as typeof reportType)}>
                <option value="TRIAL_BALANCE">TRIAL_BALANCE</option><option value="BALANCE_SHEET">BALANCE_SHEET</option><option value="INCOME_STATEMENT">INCOME_STATEMENT</option>
              </select>
              <Button variant="secondary" type="button" onClick={async () => setReport(await apiFetch(`/api/v1/admin/reports/${reportType}`))}>{t('accounting.loadReport')}</Button>
            </div>
            {report !== null && <pre style={{ marginTop: '.75rem', background: '#f9fafb', padding: '.75rem', borderRadius: 8, overflowX: 'auto' }}>{JSON.stringify(report, null, 2)}</pre>}
          </div>
        </>
      ) : flagged.length === 0 ? <EmptyState sentence={t('accounting.discrepanciesEmpty')} /> : (
        <div className="eb-table-wrap">
          <table className="eb-table">
            <thead><tr><th>ID</th><th>{t('accounting.reference')}</th><th>{t('common.status')}</th><th>{t('common.actions')}</th></tr></thead>
            <tbody>{flagged.map((f) => (
              <tr key={f.id}><td><code>{f.id.slice(0, 8)}</code></td><td>{f.sourceModule} — {f.reason}</td><td><StatusLabel status={f.status} tone={f.status === 'RESOLVED' ? 'ok' : 'warn'} /></td>
                <td style={{ display: 'flex', gap: '.5rem' }}>
                  <Button variant="secondary" type="button" onClick={async () => { await apiFetch(`/api/v1/admin/ledger/postings/${f.id}/retry`, { method: 'POST' }); await loadDisc(); }}>{t('accounting.retryPosting')}</Button>
                  <Button variant="primary" type="button" onClick={() => setResolveId(f.id)}>{t('accounting.markResolved')}</Button>
                </td>
              </tr>
            ))}</tbody>
          </table>
        </div>
      )}
      <ConfirmationDialog open={resolveId !== null} sentence={t('accounting.resolveConfirm')} requireComment onCancel={() => setResolveId(null)} onConfirm={async (comment) => {
        if (!resolveId) return;
        await apiFetch(`/api/v1/admin/ledger/discrepancies/${resolveId}/resolve`, { method: 'POST', body: JSON.stringify({ comment }) });
        setResolveId(null); await loadDisc();
      }} />
    </div>
  );
}
