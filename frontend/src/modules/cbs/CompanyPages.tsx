import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../shared/auth/AuthContext';
import { Button, ConfirmationDialog, EmptyState, ErrorBanner, OtpDialog, PageHeader } from '../../shared/components';
import { Account, cbsApi, fmtDate, Mandate, MandateRole, Payment, Permission, shortId } from './api';
import './i18n';

const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Request failed.');

/** W-CBS-08 Pending approvals (PAY-04, F3). */
export function ApprovalsPage() {
  const { t } = useTranslation();
  const { session } = useAuth();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [accountId, setAccountId] = useState('');
  const [payments, setPayments] = useState<Payment[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [approving, setApproving] = useState<{ payment: Payment; challengeId: string } | null>(null);
  const [rejecting, setRejecting] = useState<Payment | null>(null);

  useEffect(() => {
    cbsApi.accounts().then((l) => setAccounts(l.filter((a) => a.permissions.includes('APPROVE_PAYMENTS'))))
      .catch((e) => setError(errorText(e)));
  }, []);
  const load = useCallback(() => {
    cbsApi.payments('PENDING_APPROVAL', accountId || undefined).then((p) => setPayments(p.items)).catch((e) => setError(errorText(e)));
  }, [accountId]);
  useEffect(load, [load]);

  async function startApprove(payment: Payment) {
    setError(null);
    // The server checks the approver and that it is not the creator before the code is created (F3 step 3).
    try { setApproving({ payment, challengeId: (await cbsApi.createChallenge('PAYMENT_APPROVAL', payment.id)).challengeId }); }
    catch (e) { setError(errorText(e)); }
  }

  return (
    <div>
      <PageHeader title={t('cbsMod.approvals')} backTo="/app/more" />
      <ErrorBanner message={error} />
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.account')}</label>
        <select className="eb-select" value={accountId} onChange={(e) => setAccountId(e.target.value)}>
          <option value="">{t('cbsMod.allAccounts')}</option>
          {accounts.map((a) => <option key={a.id} value={a.id}>{a.iban}</option>)}
        </select>
      </div>
      {payments.length === 0 && <EmptyState sentence={t('cbsMod.noApprovals')} />}
      {payments.map((p) => {
        const own = p.createdById === session?.userId;
        return (
          <div key={p.id} className="eb-card" style={{ marginBottom: '.75rem' }}>
            <div style={{ fontSize: '1.1rem', fontWeight: 700 }}>{p.amount} {p.currency}</div>
            <div>{p.beneficiaryName} · {p.beneficiaryIban}</div>
            <div style={{ fontSize: '.85rem' }}>{t('cbsMod.purpose')}: {p.purpose}</div>
            <div style={{ fontSize: '.85rem', color: 'var(--muted)' }}>
              {t('cbsMod.creator')}: {shortId(p.createdById)} · {t('cbsMod.created')}: {fmtDate(p.createdAt)}
              {p.expiresAt && <> · {t('cbsMod.expires')}: {fmtDate(p.expiresAt)}</>}
            </div>
            <div style={{ display: 'flex', gap: '.5rem', marginTop: '.6rem' }}>
              <Button variant="destructive" type="button" onClick={() => setRejecting(p)}>{t('cbsMod.reject')}</Button>
              <Button type="button" disabled={own} disabledHint={t('cbsMod.ownPayment')} onClick={() => startApprove(p)}>{t('cbsMod.approve')}</Button>
            </div>
          </div>
        );
      })}
      <OtpDialog
        open={approving !== null}
        onCancel={() => setApproving(null)}
        onVerify={async (code) => {
          const { scaToken } = await cbsApi.verifyChallenge(approving!.challengeId, code);
          try { await cbsApi.approve(approving!.payment.id, scaToken); } catch (e) { setError(errorText(e)); }
          setApproving(null); load();
        }}
      />
      <ConfirmationDialog open={rejecting !== null} requireComment destructive sentence={t('cbsMod.rejectConfirm')}
        onCancel={() => setRejecting(null)}
        onConfirm={async (reason) => {
          try { await cbsApi.reject(rejecting!.id, reason); } catch (e) { setError(errorText(e)); }
          setRejecting(null); load();
        }} />
    </div>
  );
}

const PERMISSIONS: Permission[] = ['VIEW', 'CREATE_PAYMENTS', 'APPROVE_PAYMENTS'];
const ROLES: MandateRole[] = ['ACCOUNTANT', 'DIRECTOR', 'ADMIN'];
type Row = Omit<Mandate, 'id'> & { removed?: boolean };

/** W-CBS-09 Manage mandates (CBS-02, F1 steps 3-4). Only accounts where the user is a mandate ADMIN. */
export function MandatesPage() {
  const { t } = useTranslation();
  const { session } = useAuth();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [accountId, setAccountId] = useState('');
  const [rows, setRows] = useState<Row[]>([]);
  const [dual, setDual] = useState(false);
  const [newUser, setNewUser] = useState('');
  const [challengeId, setChallengeId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [info, setInfo] = useState<string | null>(null);

  useEffect(() => {
    // An admin has all three permissions on a company account; the list endpoint confirms the role.
    cbsApi.accounts().then(async (list) => {
      const candidates = list.filter((a) => a.customerId !== session?.customerId && a.permissions.length > 0);
      const admin: Account[] = [];
      for (const a of candidates) {
        const m = await cbsApi.mandates(a.id).catch(() => []);
        if (m.some((x) => x.userId === session?.userId && x.role === 'ADMIN')) admin.push(a);
      }
      setAccounts(admin);
      if (admin[0]) setAccountId(admin[0].id);
    }).catch((e) => setError(errorText(e)));
  }, [session]);

  useEffect(() => {
    if (!accountId) return;
    Promise.all([cbsApi.mandates(accountId), cbsApi.account(accountId)])
      .then(([m, d]) => { setRows(m.map(({ userId, role, permissions }) => ({ userId, role, permissions }))); setDual(d.settings.dualSignatureRequired); })
      .catch((e) => setError(errorText(e)));
  }, [accountId]);

  const update = (i: number, patch: Partial<Row>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const toggle = (i: number, p: Permission) => update(i, {
    permissions: rows[i].permissions.includes(p) ? rows[i].permissions.filter((x) => x !== p) : [...rows[i].permissions, p],
  });

  async function save(scaToken: string) {
    const kept = rows.filter((r) => !r.removed).map(({ userId, role, permissions }) => ({ userId, role, permissions }));
    await cbsApi.replaceMandates(accountId, dual, kept, scaToken);
    setInfo(t('cbsMod.saved'));
  }

  if (accounts.length === 0) {
    return <div><PageHeader title={t('cbsMod.mandates')} backTo="/app/more" /><ErrorBanner message={error} /><EmptyState sentence={t('cbsMod.noCompanyAccounts')} /></div>;
  }

  return (
    <div>
      <PageHeader title={t('cbsMod.mandates')} backTo="/app/more" />
      <ErrorBanner message={error} />
      {info && <div className="eb-banner-info">{info}</div>}
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.account')}</label>
        <select className="eb-select" value={accountId} onChange={(e) => setAccountId(e.target.value)}>
          {accounts.map((a) => <option key={a.id} value={a.id}>{a.iban}</option>)}
        </select>
      </div>
      <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', margin: '.5rem 0 1rem' }}>
        <input type="checkbox" checked={dual} onChange={(e) => setDual(e.target.checked)} /> {t('cbsMod.requireTwo')}
      </label>
      {rows.map((r, i) => (
        <div key={r.userId} className="eb-card" style={{ marginBottom: '.5rem', opacity: r.removed ? 0.5 : 1 }}>
          <div style={{ fontSize: '.85rem', wordBreak: 'break-all' }}>{t('cbsMod.user')}: {r.userId}</div>
          <div style={{ display: 'flex', gap: '.5rem', flexWrap: 'wrap', alignItems: 'center', marginTop: '.4rem' }}>
            <select className="eb-select" style={{ maxWidth: 160 }} value={r.role} onChange={(e) => update(i, { role: e.target.value as MandateRole })}>
              {ROLES.map((x) => <option key={x}>{x}</option>)}
            </select>
            {PERMISSIONS.map((p) => (
              <label key={p} style={{ fontSize: '.85rem' }}>
                <input type="checkbox" checked={r.permissions.includes(p)} onChange={() => toggle(i, p)} /> {p}
              </label>
            ))}
            <Button variant="secondary" type="button" onClick={() => update(i, { removed: !r.removed })}>{t('cbsMod.remove')}</Button>
          </div>
        </div>
      ))}
      <div style={{ display: 'flex', gap: '.5rem', margin: '1rem 0' }}>
        <input className="eb-input" placeholder={t('cbsMod.user')} value={newUser} onChange={(e) => setNewUser(e.target.value)} />
        <Button variant="secondary" type="button" disabled={!/^[0-9a-f-]{36}$/i.test(newUser.trim())} onClick={() => {
          setRows([...rows, { userId: newUser.trim(), role: 'ACCOUNTANT', permissions: ['VIEW'] }]); setNewUser('');
        }}>{t('cbsMod.addUser')}</Button>
      </div>
      <Button type="button" onClick={async () => {
        setError(null); setInfo(null);
        try { setChallengeId((await cbsApi.createChallenge('MANDATE_CHANGE', accountId)).challengeId); }
        catch (e) { setError(errorText(e)); }
      }}>{t('cbsMod.saveChanges')}</Button>
      <OtpDialog open={challengeId !== null} onCancel={() => setChallengeId(null)} onVerify={async (code) => {
        const { scaToken } = await cbsApi.verifyChallenge(challengeId!, code);
        try { await save(scaToken); } catch (e) { setError(errorText(e)); }
        setChallengeId(null);
      }} />
    </div>
  );
}
