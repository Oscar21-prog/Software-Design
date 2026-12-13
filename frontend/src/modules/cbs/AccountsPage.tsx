import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { ApiError } from '../../shared/api/httpClient';
import { Button, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { Account, AccountDetails, cbsApi, fmtDate, HistoryFilter, TransactionRow } from './api';
import './i18n';

const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Request failed.');

/** W-CBS-02 Accounts, W-CBS-03 Open account and W-CBS-04 Account details (CBS-01, CBS-03). */
export function AccountsPage() {
  const [params, setParams] = useSearchParams();
  const selected = params.get('account');
  return selected
    ? <AccountDetailsView id={selected} onBack={() => setParams({})} />
    : <AccountList onOpen={(id) => setParams({ account: id })} />;
}

function AccountList({ onOpen }: { onOpen: (id: string) => void }) {
  const { t } = useTranslation();
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [restricted, setRestricted] = useState(false);
  const [sheet, setSheet] = useState(false);

  const load = useCallback(() => {
    cbsApi.accounts().then(setAccounts).catch((e) => { setAccounts([]); setError(errorText(e)); });
  }, []);
  useEffect(load, [load]);

  return (
    <div>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <PageHeader title={t('cbsMod.accounts')} />
        <Button type="button" onClick={() => setSheet(true)} disabled={restricted} disabledHint={t('cbsMod.openRestricted')}>
          {t('cbsMod.open')}
        </Button>
      </div>
      <ErrorBanner message={error} />
      {accounts === null && <LoadingRows />}
      {accounts?.length === 0 && !error && <EmptyState sentence={t('cbsMod.noAccounts')} />}
      {accounts?.map((a) => (
        <button key={a.id} type="button" className="eb-card" onClick={() => onOpen(a.id)}
          style={{ display: 'block', width: '100%', textAlign: 'left', cursor: 'pointer', marginBottom: '.75rem' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between' }}>
            <strong>{a.type === 'CURRENT' ? t('cbsMod.current') : t('cbsMod.savings')} · {a.currency}</strong>
            {a.status === 'FROZEN' && <StatusLabel status={t('cbsMod.frozen')} tone="warn" />}
            {a.status === 'CLOSED' && <StatusLabel status={t('cbsMod.closed')} tone="danger" />}
          </div>
          <div style={{ color: 'var(--muted)', fontSize: '.85rem', margin: '.25rem 0' }}>{a.iban}</div>
          <div>{t('cbsMod.balance')}: <strong>{a.balance} {a.currency}</strong></div>
          <div>{t('cbsMod.available')}: {a.availableBalance} {a.currency}</div>
        </button>
      ))}
      {sheet && (
        <OpenAccountSheet
          onCancel={() => setSheet(false)}
          onCreated={() => { setSheet(false); load(); }}
          onRestricted={() => { setRestricted(true); }}
        />
      )}
    </div>
  );
}

function OpenAccountSheet({ onCancel, onCreated, onRestricted }: { onCancel: () => void; onCreated: () => void; onRestricted: () => void }) {
  const { t } = useTranslation();
  const [type, setType] = useState('CURRENT');
  const [currency, setCurrency] = useState('EUR');
  const [company, setCompany] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function create() {
    setBusy(true); setError(null);
    try {
      await cbsApi.openAccount(type, currency, company.trim() || undefined);
      onCreated();
    } catch (e) {
      if (e instanceof ApiError && e.code === 'CUSTOMER_RESTRICTED') onRestricted(); // F1 alternative 1D
      setError(errorText(e));
    } finally { setBusy(false); }
  }

  return (
    <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
      <div className="eb-modal">
        <h3 style={{ marginTop: 0 }}>{t('cbsMod.openTitle')}</h3>
        <ErrorBanner message={error} />
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.accountType')}</label>
          <select className="eb-select" value={type} onChange={(e) => setType(e.target.value)}>
            <option value="CURRENT">{t('cbsMod.current')}</option>
            <option value="SAVINGS">{t('cbsMod.savings')}</option>
          </select>
        </div>
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.currency')}</label>
          <select className="eb-select" value={currency} onChange={(e) => setCurrency(e.target.value)}>
            {['EUR', 'USD', 'GBP'].map((c) => <option key={c}>{c}</option>)}
          </select>
        </div>
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.company')}</label>
          <input className="eb-input" value={company} onChange={(e) => setCompany(e.target.value)} />
        </div>
        <div style={{ display: 'flex', gap: '.6rem', justifyContent: 'flex-end' }}>
          <Button variant="secondary" type="button" onClick={onCancel}>{t('common.cancel')}</Button>
          <Button type="button" onClick={create} disabled={busy}>{t('cbsMod.create')}</Button>
        </div>
      </div>
    </div>
  );
}

const TYPES = ['INTERNAL', 'SEPA', 'SWIFT', 'CARD', 'CARD_REPAYMENT', 'LOAN'];

function AccountDetailsView({ id, onBack }: { id: string; onBack: () => void }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [details, setDetails] = useState<AccountDetails | null>(null);
  const [rows, setRows] = useState<TransactionRow[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [filter, setFilter] = useState<HistoryFilter>({});
  const [open, setOpen] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  // Balance and available balance are refreshed on every open (W-CBS-04).
  useEffect(() => { cbsApi.account(id).then(setDetails).catch((e) => setError(errorText(e))); }, [id]);

  // Filters apply on input; a change starts again at page 1.
  useEffect(() => {
    const apiFilter = {
      ...filter,
      from: filter.from ? new Date(`${filter.from}T00:00:00`).toISOString() : undefined,
      to: filter.to ? new Date(`${filter.to}T23:59:59`).toISOString() : undefined,
    };
    const timer = window.setTimeout(() => {
      cbsApi.history(id, apiFilter, page)
        .then((p) => { setRows((r) => (page === 1 ? p.items : [...r, ...p.items])); setTotal(p.total); })
        .catch((e) => setError(errorText(e)));
    }, 250);
    return () => window.clearTimeout(timer);
  }, [id, filter, page]);

  const set = (k: keyof HistoryFilter) => (e: { target: { value: string } }) => { setPage(1); setFilter({ ...filter, [k]: e.target.value }); };
  const account = details?.account;
  const canTransfer = account?.permissions.includes('CREATE_PAYMENTS');

  async function exportAs(format: 'csv' | 'pdf') {
    try {
      await cbsApi.statement(id, {
        ...filter,
        from: filter.from ? new Date(`${filter.from}T00:00:00`).toISOString() : undefined,
        to: filter.to ? new Date(`${filter.to}T23:59:59`).toISOString() : undefined,
      }, format);
    } catch (e) { setError(errorText(e)); }
  }

  return (
    <div>
      <div style={{ display: 'flex', alignItems: 'center', gap: '.75rem' }}>
        <Button variant="secondary" type="button" onClick={onBack} aria-label={t('common.back')} style={{ minWidth: 44 }}>&lt;</Button>
        <h1 style={{ fontSize: '1.25rem', margin: 0 }}>{t('cbsMod.details')}</h1>
      </div>
      <ErrorBanner message={error} />
      {account && (
        <div className="eb-card" style={{ margin: '1rem 0' }}>
          <div style={{ color: 'var(--muted)', fontSize: '.85rem' }}>{account.iban}</div>
          <div style={{ fontSize: '1.4rem', fontWeight: 700 }}>{account.balance} {account.currency}</div>
          <div>{t('cbsMod.available')}: {account.availableBalance} {account.currency}</div>
          <div style={{ fontSize: '.85rem', color: 'var(--muted)' }}>{t('cbsMod.dailyLimit')}: {details!.settings.dailyLimit} EUR</div>
          <div style={{ display: 'flex', gap: '.5rem', marginTop: '.75rem', flexWrap: 'wrap' }}>
            {canTransfer && (
              <Button type="button" disabled={account.status !== 'OPEN'} onClick={() => nav(`/app/payments?from=${account.id}`)}>
                {t('cbsMod.transfer')}
              </Button>
            )}
            <Button variant="secondary" type="button" onClick={() => exportAs('csv')}>{t('cbsMod.export')} CSV</Button>
            <Button variant="secondary" type="button" onClick={() => exportAs('pdf')}>{t('cbsMod.export')} PDF</Button>
          </div>
        </div>
      )}

      <div className="eb-card" style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: '.5rem', marginBottom: '1rem' }}>
        <input className="eb-input" type="date" aria-label={t('cbsMod.from')} value={filter.from ?? ''} onChange={set('from')} />
        <input className="eb-input" type="date" aria-label={t('cbsMod.to')} value={filter.to ?? ''} onChange={set('to')} />
        <select className="eb-select" aria-label={t('cbsMod.type')} value={filter.type ?? ''} onChange={set('type')}>
          <option value="">{t('cbsMod.allTypes')}</option>
          {TYPES.map((x) => <option key={x}>{x}</option>)}
        </select>
        <input className="eb-input" inputMode="decimal" placeholder={t('cbsMod.minAmount')} value={filter.minAmount ?? ''} onChange={set('minAmount')} />
        <input className="eb-input" inputMode="decimal" placeholder={t('cbsMod.maxAmount')} value={filter.maxAmount ?? ''} onChange={set('maxAmount')} />
        <input className="eb-input" placeholder={t('cbsMod.search')} value={filter.q ?? ''} onChange={set('q')} />
      </div>

      {rows.length === 0 && <EmptyState sentence={t('cbsMod.noTransactions')} />}
      {rows.map((r) => (
        <button key={r.id + r.amount} type="button" className="eb-card" onClick={() => setOpen(open === r.id ? null : r.id)}
          style={{ display: 'block', width: '100%', textAlign: 'left', marginBottom: '.5rem', cursor: 'pointer' }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', gap: '.5rem' }}>
            <span>{fmtDate(r.createdAt)} · {r.type}</span>
            <strong style={{ color: r.amount.startsWith('-') ? 'inherit' : 'var(--ok, green)' }}>{r.amount} {r.currency}</strong>
          </div>
          <StatusLabel status={r.status} tone={r.status === 'COMPLETED' ? 'ok' : r.status === 'FAILED' || r.status === 'REJECTED' ? 'danger' : 'warn'} />
          {open === r.id && (
            <div style={{ fontSize: '.85rem', marginTop: '.5rem' }}>
              <div>{t('cbsMod.counterparty')}: {r.counterpartyName ?? ''} {r.counterpartyIban ?? ''}</div>
              {r.fee && <div>{t('cbsMod.fee')}: {r.fee}</div>}
              {r.purpose && <div>{t('cbsMod.purpose')}: {r.purpose}</div>}
              <div>{t('cbsMod.reference')}: {r.paymentId ?? r.referenceId ?? r.id}</div>
            </div>
          )}
        </button>
      ))}
      {rows.length < total && (
        <Button variant="secondary" type="button" onClick={() => setPage(page + 1)}>{t('cbsMod.loadMore')}</Button>
      )}
    </div>
  );
}
