import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { ApiError } from '../../shared/api/httpClient';
import { Button, ErrorBanner, FieldError, OtpDialog, PageHeader, StatusLabel } from '../../shared/components';
import { Account, Beneficiary, cbsApi, isAmount, isValidIban, Payment, PaymentType } from './api';
import { RecipientList } from './BeneficiariesPage';
import './i18n';

const errorText = (e: unknown) => (e instanceof Error ? e.message : 'Request failed.');

/** W-CBS-05 New transfer and W-CBS-06 Confirm transfer (PAY-01, PAY-02, PAY-03, PAY-04, PAY-06). */
export function TransferPage() {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [params] = useSearchParams();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [form, setForm] = useState({
    sourceAccountId: params.get('from') ?? '', type: 'INTERNAL' as PaymentType, beneficiaryName: '', beneficiaryIban: '',
    beneficiaryBic: '', amount: '', currency: 'EUR', purpose: '', saveBeneficiary: false,
  });
  const [ibanError, setIbanError] = useState<string | null>(null);
  const [fieldError, setFieldError] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [picking, setPicking] = useState(false);
  const [draft, setDraft] = useState<Payment | null>(null);
  const [dual, setDual] = useState(false);
  const [challengeId, setChallengeId] = useState<string | null>(null);
  const [result, setResult] = useState<Payment | null>(null);
  const [busy, setBusy] = useState(false);

  // "From": accounts where the user has CREATE_PAYMENTS.
  useEffect(() => {
    cbsApi.accounts().then((list) => {
      const usable = list.filter((a) => a.status === 'OPEN' && a.permissions.includes('CREATE_PAYMENTS'));
      setAccounts(usable);
      setForm((f) => (f.sourceAccountId ? f : { ...f, sourceAccountId: usable[0]?.id ?? '', currency: usable[0]?.currency ?? 'EUR' }));
    }).catch((e) => setError(errorText(e)));
  }, []);

  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });

  function validate(): string | null {
    if (!form.beneficiaryName.trim() || form.beneficiaryName.length > 70) return t('cbsMod.nameRequired');
    if (!isValidIban(form.beneficiaryIban)) return t('cbsMod.invalidIban');
    if (form.type === 'SWIFT' && !/^[A-Za-z0-9]{8}([A-Za-z0-9]{3})?$/.test(form.beneficiaryBic)) return t('cbsMod.bicRequired');
    if (!isAmount(form.amount)) return t('cbsMod.invalidAmount');
    if (!form.purpose.trim() || form.purpose.length > 140) return t('cbsMod.purposeRequired');
    return null;
  }

  async function onContinue() {
    const v = validate();
    setFieldError(v); setError(null);
    if (v) return;
    setBusy(true);
    try {
      const body = { ...form, beneficiaryBic: form.type === 'SWIFT' ? form.beneficiaryBic : undefined, currency: form.type === 'SEPA' ? 'EUR' : form.currency };
      const created = await cbsApi.createPayment(body);
      const details = await cbsApi.account(form.sourceAccountId);
      setDual(details.settings.dualSignatureRequired);
      setDraft(created);
    } catch (e) { setError(errorText(e)); } finally { setBusy(false); }
  }

  /** Starts F2 (or F3 on dual-signature accounts). Above EUR 500 the server answers SCA_REQUIRED: open the code dialog. */
  async function authorize(scaToken?: string) {
    if (!draft) return;
    setBusy(true); setError(null);
    try {
      setResult(await cbsApi.submitPayment(draft.id, scaToken));
      setChallengeId(null);
    } catch (e) {
      if (e instanceof ApiError && e.code === 'SCA_REQUIRED') {
        setChallengeId((await cbsApi.createChallenge('PAYMENT', draft.id)).challengeId);
      } else { setChallengeId(null); setError(errorText(e)); }
    } finally { setBusy(false); }
  }

  if (picking) {
    return <RecipientList selectMode onBack={() => setPicking(false)} onSelect={(b: Beneficiary) => {
      setForm({ ...form, beneficiaryName: b.name, beneficiaryIban: b.iban, beneficiaryBic: b.swiftBic ?? '' });
      setPicking(false);
    }} />;
  }

  if (result) {
    const review = result.transactionStatus === 'ON_HOLD';
    const label = result.status === 'EXECUTED' ? t('cbsMod.resultCompleted')
      : result.status === 'PENDING_APPROVAL' ? t('cbsMod.resultPending')
        : review ? t('cbsMod.resultReview') : t('cbsMod.resultFailed');
    return (
      <div className="eb-card">
        <StatusLabel status={label} tone={result.status === 'EXECUTED' ? 'ok' : result.status === 'FAILED' ? 'danger' : 'warn'} />
        {review && <p>{t('cbsMod.reviewText')}</p>}
        <p>{result.amount} {result.currency} → {result.beneficiaryName}</p>
        <Button type="button" onClick={() => nav(`/app/home?account=${result.sourceAccountId}`)}>{t('cbsMod.done')}</Button>
      </div>
    );
  }

  if (draft) {
    const source = accounts.find((a) => a.id === draft.sourceAccountId);
    return (
      <div>
        <PageHeader title={t('cbsMod.confirmTitle')} />
        <ErrorBanner message={error} />
        <div className="eb-card">
          <div>{t('cbsMod.fromAccount')}: {source?.iban}</div>
          <div>{t('cbsMod.recipientName')}: {draft.beneficiaryName} · {draft.beneficiaryIban}</div>
          <div>{t('cbsMod.amount')}: <strong>{draft.amount} {draft.currency}</strong></div>
          <div>{t('cbsMod.fee')}: {draft.fee} {source?.currency}</div>
          {draft.fxRate && <div>{t('cbsMod.fxRate')}: {draft.fxRate}</div>}
          <div>{t('cbsMod.totalDebit')}: <strong>{draft.totalDebit} {source?.currency}</strong></div>
        </div>
        <div style={{ display: 'flex', gap: '.6rem', marginTop: '1rem' }}>
          <Button variant="secondary" type="button" onClick={() => setDraft(null)}>{t('common.cancel')}</Button>
          <Button type="button" disabled={busy} onClick={() => authorize()}>
            {dual ? t('cbsMod.submitApproval') : t('cbsMod.authorize')}
          </Button>
        </div>
        <OtpDialog
          open={challengeId !== null}
          onCancel={() => setChallengeId(null)}
          onResend={async () => setChallengeId((await cbsApi.createChallenge('PAYMENT', draft.id)).challengeId)}
          onVerify={async (code) => {
            const { scaToken } = await cbsApi.verifyChallenge(challengeId!, code);
            await authorize(scaToken);
          }}
        />
      </div>
    );
  }

  return (
    <div>
      <PageHeader title={t('cbsMod.newTransfer')} />
      <ErrorBanner message={error} />
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.fromAccount')}</label>
        <select className="eb-select" value={form.sourceAccountId} onChange={set('sourceAccountId')}>
          {accounts.map((a) => <option key={a.id} value={a.id}>{a.iban} · {a.availableBalance} {a.currency}</option>)}
        </select>
      </div>
      <div style={{ display: 'flex', gap: '.4rem', marginBottom: '1rem' }}>
        {(['INTERNAL', 'SEPA', 'SWIFT'] as PaymentType[]).map((p) => (
          <Button key={p} type="button" variant={form.type === p ? 'primary' : 'secondary'}
            onClick={() => setForm({ ...form, type: p, currency: p === 'SEPA' ? 'EUR' : form.currency })}>
            {p === 'INTERNAL' ? t('cbsMod.internal') : p}
          </Button>
        ))}
      </div>
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.recipientName')}</label>
        <div style={{ display: 'flex', gap: '.4rem' }}>
          <input className="eb-input" maxLength={70} value={form.beneficiaryName} onChange={set('beneficiaryName')} />
          <Button type="button" variant="secondary" aria-label={t('cbsMod.savedRecipients')} onClick={() => setPicking(true)}>☰</Button>
        </div>
      </div>
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.iban')}</label>
        <input className="eb-input" value={form.beneficiaryIban} onChange={set('beneficiaryIban')}
          onBlur={() => setIbanError(form.beneficiaryIban && !isValidIban(form.beneficiaryIban) ? t('cbsMod.invalidIban') : null)} />
        <FieldError message={ibanError} />
      </div>
      {form.type === 'SWIFT' && (
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.bic')}</label>
          <input className="eb-input" maxLength={11} value={form.beneficiaryBic} onChange={set('beneficiaryBic')} />
        </div>
      )}
      <div style={{ display: 'grid', gridTemplateColumns: '2fr 1fr', gap: '.5rem' }}>
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.amount')}</label>
          <input className="eb-input" inputMode="decimal" value={form.amount} onChange={set('amount')} />
        </div>
        <div className="eb-field">
          <label className="eb-label">{t('cbsMod.currency')}</label>
          <select className="eb-select" value={form.type === 'SEPA' ? 'EUR' : form.currency} disabled={form.type === 'SEPA'} onChange={set('currency')}>
            {['EUR', 'USD', 'GBP'].map((c) => <option key={c}>{c}</option>)}
          </select>
        </div>
      </div>
      <div className="eb-field">
        <label className="eb-label">{t('cbsMod.purpose')}</label>
        <input className="eb-input" maxLength={140} value={form.purpose} onChange={set('purpose')} />
      </div>
      <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', marginBottom: '1rem' }}>
        <input type="checkbox" checked={form.saveBeneficiary} onChange={(e) => setForm({ ...form, saveBeneficiary: e.target.checked })} />
        {t('cbsMod.saveRecipient')}
      </label>
      <FieldError message={fieldError} />
      <Button type="button" disabled={busy || !form.sourceAccountId} onClick={onContinue}>{t('cbsMod.continue')}</Button>
    </div>
  );
}
