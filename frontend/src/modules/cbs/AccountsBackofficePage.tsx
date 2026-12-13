import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../shared/auth/AuthContext';
import { Button, ErrorBanner, PageHeader, StatusLabel } from '../../shared/components';
import { AccountStatus, AdminAccount, cbsApi, fmtDate, shortId } from './api';
import './i18n';

const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Request failed.');

/** W-CBS-10 Account administration (CBS-05, F5): employees with role SUPPORT or ADMIN. */
export function AccountsBackofficePage() {
  const { t } = useTranslation();
  const { session } = useAuth();
  const [iban, setIban] = useState('');
  const [data, setData] = useState<AdminAccount | null>(null);
  const [action, setAction] = useState<AccountStatus | ''>('');
  const [limit, setLimit] = useState('');
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function find() {
    setError(null);
    try { const d = await cbsApi.adminFind(iban.trim()); setData(d); setLimit(d.settings.dailyLimit); setAction(''); }
    catch (e) { setData(null); setError(errorText(e)); }
  }

  const status = data?.account.status;
  // Invalid options are disabled (F5 5B).
  const options: { value: AccountStatus; label: string; enabled: boolean }[] = [
    { value: 'FROZEN', label: t('cbsMod.freeze'), enabled: status === 'OPEN' },
    { value: 'OPEN', label: t('cbsMod.unfreeze'), enabled: status === 'FROZEN' },
    { value: 'CLOSED', label: t('cbsMod.close'), enabled: status === 'OPEN' || status === 'FROZEN' },
  ];
  const limitChanged = data !== null && limit !== data.settings.dailyLimit;
  const limitBlocked = limitChanged && Number(limit) > 100_000 && session?.role !== 'ADMIN'; // 5C

  async function save() {
    if (!data) return;
    if (!reason.trim()) return setError(t('cbsMod.reasonRequired'));
    setBusy(true); setError(null);
    try {
      if (action) await cbsApi.adminStatus(data.account.id, action, reason.trim());
      if (limitChanged) await cbsApi.adminLimit(data.account.id, limit, reason.trim());
      const d = await cbsApi.adminGet(data.account.id);
      setData(d); setLimit(d.settings.dailyLimit); setAction(''); setReason('');
    } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  }

  return (
    <div>
      <PageHeader title={t('cbsMod.adminTitle')} />
      <div style={{ display: 'flex', gap: '.5rem', maxWidth: 520, marginBottom: '1rem' }}>
        <input className="eb-input" placeholder={t('cbsMod.findIban')} value={iban} onChange={(e) => setIban(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter') void find(); }} />
        <Button type="button" onClick={find}>{t('cbsMod.find')}</Button>
      </div>
      <ErrorBanner message={error} />
      {data && (
        <>
          <div className="eb-card" style={{ marginBottom: '1rem' }}>
            <div><strong>{data.account.iban}</strong> <StatusLabel status={data.account.status}
              tone={data.account.status === 'OPEN' ? 'ok' : data.account.status === 'FROZEN' ? 'warn' : 'danger'} /></div>
            <div>{t('cbsMod.customer')}: {data.account.customerId}</div>
            <div>{t('cbsMod.balance')}: {data.account.balance} {data.account.currency} · {t('cbsMod.available')}: {data.account.availableBalance}</div>
            <div>{t('cbsMod.activeHolds')}: {data.activeHoldCount} ({data.activeHoldTotal} {data.account.currency})</div>
          </div>
          <div className="eb-card" style={{ marginBottom: '1rem', maxWidth: 520 }}>
            <div className="eb-field">
              <label className="eb-label">{t('cbsMod.dailyLimit')} (EUR)</label>
              <input className="eb-input" inputMode="decimal" value={limit} onChange={(e) => setLimit(e.target.value)} />
              {limitBlocked && <span className="eb-field-error">{t('cbsMod.limitAdminOnly')}</span>}
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('cbsMod.action')}</label>
              <select className="eb-select" value={action} onChange={(e) => setAction(e.target.value as AccountStatus | '')}>
                <option value="">{t('cbsMod.noAction')}</option>
                {options.map((o) => <option key={o.value} value={o.value} disabled={!o.enabled}>{o.label}</option>)}
              </select>
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('cbsMod.reason')}</label>
              <textarea className="eb-textarea" rows={2} value={reason} onChange={(e) => setReason(e.target.value)} />
            </div>
            <Button type="button" disabled={busy || limitBlocked || (!action && !limitChanged)} onClick={save}>{t('cbsMod.save')}</Button>
          </div>
          <h2 style={{ fontSize: '1rem' }}>{t('cbsMod.auditLog')}</h2>
          <div className="eb-table-wrap">
            <table className="eb-table">
              <thead><tr><th>{t('cbsMod.time')}</th><th>{t('cbsMod.employee')}</th><th>{t('cbsMod.change')}</th></tr></thead>
              <tbody>
                {data.auditLog.map((e, i) => (
                  <tr key={i}>
                    <td>{fmtDate(e.occurredAt)}</td>
                    <td>{shortId(e.userId)}</td>
                    <td>{e.action}: {e.oldValue ?? '—'} → {e.newValue ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </div>
  );
}
