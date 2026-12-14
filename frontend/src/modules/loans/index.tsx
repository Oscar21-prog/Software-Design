import { FormEvent, useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch } from '../../shared/api/httpClient';
import { Button, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureLoansTranslations } from './i18n';
import './loans.css';

interface Application {
  id: string;
  amount: string;
  termMonths: number;
  status: string;
  rejectionReason?: string | null;
  creditScore?: number | null;
  offeredAmount?: string | null;
}

interface Loan {
  id: string;
  amount: string;
  remainingPrincipal: string;
  termMonths: number;
  status: string;
}

interface Installment {
  id: string;
  installmentNumber: number;
  dueDate: string;
  principalAmount: string;
  interestAmount: string;
  totalAmount: string;
  paid: boolean;
}

interface BankAccount {
  id: string;
  iban: string;
  currency: string;
  status: string;
}

interface CalculatorResult {
  monthlyPayment: string;
  totalCost: string;
}

const errorText = (error: unknown, fallback: string) =>
  error instanceof ApiError
    ? `${error.code}: ${error.message}`
    : error instanceof Error
      ? error.message
      : fallback;

const statusTone = (status: string): 'neutral' | 'ok' | 'warn' | 'danger' => {
  if (status === 'APPROVED' || status === 'DISBURSED' || status === 'PAID') return 'ok';
  if (status === 'PENDING_REVIEW' || status === 'PENDING') return 'warn';
  if (status === 'REJECTED' || status === 'DECLINED' || status === 'MISSED') return 'danger';
  return 'neutral';
};

function applicationStatusText(status: string, t: (key: string) => string) {
  switch (status) {
    case 'PENDING_REVIEW': return t('loansUi.pendingReview');
    case 'APPROVED': return t('loansUi.approved');
    case 'REJECTED': return t('loansUi.rejected');
    case 'DISBURSED': return t('loansUi.disbursed');
    default: return status;
  }
}

export function LoansCustomerPage() {
  ensureLoansTranslations();
  const { t } = useTranslation();
  const [accounts, setAccounts] = useState<BankAccount[]>([]);
  const [loans, setLoans] = useState<Loan[]>([]);
  const [applications, setApplications] = useState<Application[]>([]);
  const [accountsLoading, setAccountsLoading] = useState(true);
  const [loansLoading, setLoansLoading] = useState(true);
  const [accountsError, setAccountsError] = useState<string | null>(null);
  const [loansError, setLoansError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [amount, setAmount] = useState('6000');
  const [term, setTerm] = useState('24');
  const [income, setIncome] = useState('3000');
  const [accountId, setAccountId] = useState('');
  const [calculator, setCalculator] = useState<CalculatorResult | null>(null);
  const [calculatorLoading, setCalculatorLoading] = useState(false);
  const [selectedLoan, setSelectedLoan] = useState<Loan | null>(null);
  const [schedule, setSchedule] = useState<Installment[]>([]);
  const [scheduleLoading, setScheduleLoading] = useState(false);
  const [offerId, setOfferId] = useState('');
  const [offerCode, setOfferCode] = useState('');
  const [offerChallengeId, setOfferChallengeId] = useState('');
  const [busyAction, setBusyAction] = useState<string | null>(null);

  const loadLoans = useCallback(async () => {
    setLoansLoading(true);
    setLoansError(null);
    try {
      setLoans(await apiFetch<Loan[]>('/api/v1/loans'));
    } catch (error) {
      setLoansError(errorText(error, t('loansUi.loansLoadFailed')));
    } finally {
      setLoansLoading(false);
    }
  }, [t]);

  const loadAccounts = useCallback(async () => {
    setAccountsLoading(true);
    setAccountsError(null);
    try {
      setAccounts(await apiFetch<BankAccount[]>('/api/v1/accounts'));
    } catch (error) {
      setAccountsError(errorText(error, t('loansUi.accountLoadFailed')));
    } finally {
      setAccountsLoading(false);
    }
  }, [t]);

  useEffect(() => {
    void loadLoans();
    void loadAccounts();
  }, [loadLoans, loadAccounts]);

  const eurAccounts = accounts.filter((account) => account.status === 'OPEN' && account.currency === 'EUR');

  async function calculate() {
    setActionError(null);
    setCalculatorLoading(true);
    try {
      const query = new URLSearchParams({ amount, termMonths: term });
      setCalculator(await apiFetch<CalculatorResult>(`/api/v1/loans/calculator?${query}`));
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setCalculatorLoading(false);
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setActionError(null);
    setNotice(null);
    if (!accountId) {
      setActionError(t('loansUi.chooseAccountFirst'));
      return;
    }
    setBusyAction('submit');
    try {
      const application = await apiFetch<Application>('/api/v1/loans/applications', {
        method: 'POST',
        body: JSON.stringify({
          amount: Number(amount).toFixed(2),
          termMonths: Number(term),
          income: Number(income).toFixed(2),
          purpose: 'PERSONAL',
          accountId,
        }),
      });
      setApplications((items) => [application, ...items]);
      if (application.status === 'APPROVED') setOfferId(application.id);
      setNotice(application.status === 'APPROVED' ? t('loansUi.offerReady') : t('loansUi.submitted'));
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function openSchedule(loan: Loan) {
    setSelectedLoan(loan);
    setSchedule([]);
    setActionError(null);
    setScheduleLoading(true);
    try {
      setSchedule(await apiFetch<Installment[]>(`/api/v1/loans/${loan.id}/schedule`));
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setScheduleLoading(false);
    }
  }

  async function declineOffer() {
    if (!offerId) return;
    setActionError(null);
    setNotice(null);
    setBusyAction('decline');
    try {
      await apiFetch(`/api/v1/loans/offers/${offerId}/decline`, { method: 'POST' });
      setNotice(t('loansMod.decline'));
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function createOfferChallenge() {
    if (!offerId) return;
    setActionError(null);
    setNotice(null);
    setBusyAction('challenge');
    try {
      const challenge = await apiFetch<{ challengeId: string }>('/api/v1/sca/challenges', {
        method: 'POST',
        body: JSON.stringify({ purpose: 'PAYMENT_APPROVAL', referenceId: offerId }),
      });
      setOfferChallengeId(challenge.challengeId);
      setNotice(t('loansUi.codeSent'));
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function signOffer() {
    if (!offerId || !offerChallengeId) {
      setActionError(t('loansUi.signHelp'));
      return;
    }
    setActionError(null);
    setNotice(null);
    setBusyAction('sign');
    try {
      const verified = await apiFetch<{ scaToken: string }>(
        `/api/v1/sca/challenges/${offerChallengeId}/verify`,
        { method: 'POST', body: JSON.stringify({ code: offerCode }) },
      );
      await apiFetch(`/api/v1/loans/offers/${offerId}/sign`, {
        method: 'POST',
        body: JSON.stringify({ code: verified.scaToken }),
      });
      setNotice(t('loansUi.disbursed'));
      setOfferCode('');
      setOfferChallengeId('');
      await loadLoans();
    } catch (error) {
      setActionError(errorText(error, t('loansUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  return (
    <div className="loans-page">
      <PageHeader title={t('loansMod.title')} />
      <section className="eb-card loans-intro">
        <strong>{t('loansMod.apply')}</strong>
        <p>{t('loansUi.intro')}</p>
      </section>

      <ErrorBanner message={accountsError || loansError || actionError} />
      {notice && <div className="eb-banner-info" role="status">{notice}</div>}

      <div className="loans-layout">
        <form className="eb-card loans-card" onSubmit={(event) => void submit(event)}>
          <h2>{t('loansUi.applicationSection')}</h2>
          <div className="loans-form-grid">
            <label className="eb-field">
              <span className="eb-label">{t('loansMod.amount')}</span>
              <input className="eb-input" type="number" min="500" max="100000" step="0.01"
                value={amount} onChange={(event) => setAmount(event.target.value)} required />
            </label>
            <label className="eb-field">
              <span className="eb-label">{t('loansMod.term')}</span>
              <input className="eb-input" type="number" min="6" max="120" step="1"
                value={term} onChange={(event) => setTerm(event.target.value)} required />
            </label>
            <label className="eb-field">
              <span className="eb-label">{t('loansMod.income')}</span>
              <input className="eb-input" type="number" min="0" step="0.01"
                value={income} onChange={(event) => setIncome(event.target.value)} required />
            </label>
            <label className="eb-field">
              <span className="eb-label">{t('loansMod.payoutAccount')}</span>
              <select className="eb-select" value={accountId}
                onChange={(event) => setAccountId(event.target.value)} required>
                <option value="">{t('loansUi.chooseAccount')}</option>
                {eurAccounts.map((account) => (
                  <option key={account.id} value={account.id}>{account.iban}</option>
                ))}
              </select>
            </label>
          </div>
          {!accountsLoading && eurAccounts.length === 0 && <p className="loans-muted">{t('loansUi.noAccounts')}</p>}
          <div className="loans-offer-actions">
            <Button variant="secondary" type="button" disabled={calculatorLoading} onClick={() => void calculate()}>
              {calculatorLoading ? t('common.loading') : t('loansMod.calculate')}
            </Button>
            <Button type="submit" disabled={busyAction !== null || accountsLoading || !accountId}>
              {busyAction === 'submit' ? t('common.loading') : t('loansMod.submit')}
            </Button>
          </div>
        </form>

        <section className="eb-card loans-card">
          <h2>{t('loansUi.calculationTitle')}</h2>
          {calculator ? (
            <div className="loans-estimate">
              <div className="loans-estimate-item">
                <span>{t('loansUi.monthlyEstimate')}</span>
                <strong>{calculator.monthlyPayment} EUR</strong>
              </div>
              <div className="loans-estimate-item">
                <span>{t('loansUi.totalEstimate')}</span>
                <strong>{calculator.totalCost} EUR</strong>
              </div>
            </div>
          ) : (
            <p className="loans-muted">{t('loansMod.calculate')}</p>
          )}
        </section>
      </div>

      <section className="loans-section">
        <div className="loans-section-heading">
          <h2>{t('loansUi.applicationsSection')}</h2>
        </div>
        <p className="loans-muted">{t('loansUi.recentApplicationsNote')}</p>
        {applications.length === 0 ? <EmptyState sentence={t('loansUi.noApplications')} /> : (
          <div className="loans-application-list">
            {applications.map((application) => (
              <article className="eb-card loans-application-item" key={application.id}>
                <div className="loans-application-heading">
                  <strong>{application.amount} EUR · {application.termMonths} {t('loansUi.months')}</strong>
                  <StatusLabel
                    status={applicationStatusText(application.status, t)}
                    tone={statusTone(application.status)}
                  />
                </div>
                {application.creditScore !== null && application.creditScore !== undefined && (
                  <p className="loans-muted">{t('loansUi.creditScore')}: {application.creditScore}</p>
                )}
                {application.rejectionReason && <p>{application.rejectionReason}</p>}
                {application.offeredAmount && <p>{t('loansMod.offeredAmount')}: {application.offeredAmount} EUR</p>}
                <Button variant="secondary" type="button" onClick={() => setOfferId(application.id)}>
                  {t('loansMod.offerId')}: {application.id.slice(0, 8)}
                </Button>
              </article>
            ))}
          </div>
        )}
      </section>

      <section className="loans-section">
        <div className="loans-section-heading">
          <h2>{t('loansMod.yourLoans')}</h2>
          {loansLoading && <span className="loans-muted">{t('common.loading')}</span>}
        </div>
        {loansLoading ? <LoadingRows count={2} /> : loans.length === 0 && !loansError ? (
          <EmptyState sentence={t('loansUi.noLoans')} />
        ) : (
          loans.map((loan) => (
            <button type="button" className="eb-card loans-loan-button" key={loan.id}
              onClick={() => void openSchedule(loan)}>
              <div className="loans-loan-heading">
                <strong>{loan.amount} EUR · {loan.termMonths} {t('loansUi.months')}</strong>
                <StatusLabel status={loan.status} tone={statusTone(loan.status)} />
              </div>
              <p className="loans-muted">{t('loansUi.principal')}: {loan.remainingPrincipal} EUR</p>
            </button>
          ))
        )}
        {selectedLoan && (
          <section className="eb-card loans-card">
            <div className="loans-section-heading">
              <h3>{t('loansMod.schedule')}</h3>
              <StatusLabel status={selectedLoan.status} tone={statusTone(selectedLoan.status)} />
            </div>
            {scheduleLoading ? <LoadingRows count={3} /> : schedule.length === 0 ? (
              <EmptyState sentence={t('loansUi.noLoans')} />
            ) : (
              <div className="loans-schedule">
                {schedule.map((installment) => (
                  <div className="loans-schedule-row" key={installment.id}>
                    <strong>{t('loansUi.scheduleDate')}: {installment.dueDate}</strong>
                    <strong>{installment.totalAmount} EUR</strong>
                    <span>{t('loansUi.principal')}: {installment.principalAmount} EUR</span>
                    <span>{t('loansUi.interest')}: {installment.interestAmount} EUR</span>
                    <StatusLabel
                      status={installment.paid ? t('loansUi.paid') : t('loansUi.pending')}
                      tone={installment.paid ? 'ok' : 'warn'}
                    />
                  </div>
                ))}
              </div>
            )}
          </section>
        )}
      </section>

      <section className="eb-card loans-card">
        <h2>{t('loansMod.approvedOffer')}</h2>
        <p className="loans-muted">{t('loansUi.offerHelp')}</p>
        <label className="eb-field">
          <span className="eb-label">{t('loansMod.offerId')}</span>
          <input className="eb-input" value={offerId} onChange={(event) => setOfferId(event.target.value)} />
        </label>
        <div className="loans-offer-actions">
          <Button variant="secondary" type="button" disabled={!offerId || busyAction !== null}
            onClick={() => void createOfferChallenge()}>
            {t('loansUi.requestCode')}
          </Button>
          <Button variant="secondary" type="button" disabled={!offerId || busyAction !== null}
            onClick={() => void declineOffer()}>
            {t('loansMod.decline')}
          </Button>
        </div>
        {offerChallengeId && (
          <>
            <label className="eb-field">
              <span className="eb-label">{t('loansMod.code')}</span>
              <input className="eb-input" inputMode="numeric" maxLength={6} value={offerCode}
                onChange={(event) => setOfferCode(event.target.value)} />
            </label>
            <Button type="button" disabled={busyAction !== null || offerCode.length !== 6}
              onClick={() => void signOffer()}>
              {t('loansMod.sign')}
            </Button>
          </>
        )}
      </section>
    </div>
  );
}

export function LoansBackofficePage() {
  ensureLoansTranslations();
  const { t } = useTranslation();
  const [applications, setApplications] = useState<Application[]>([]);
  const [rejectReason, setRejectReason] = useState('');
  const [offeredAmount, setOfferedAmount] = useState('6000');
  const [interestRate, setInterestRate] = useState('5');
  const [offeredTerm, setOfferedTerm] = useState('24');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busyApplicationId, setBusyApplicationId] = useState<string | null>(null);

  const loadApplications = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setApplications(await apiFetch<Application[]>('/api/v1/admin/loans/applications?status=PENDING_REVIEW'));
    } catch (cause) {
      setError(errorText(cause, t('loansUi.loadFailed')));
    } finally {
      setLoading(false);
    }
  }, [t]);

  useEffect(() => {
    void loadApplications();
  }, [loadApplications]);

  async function approve(id: string) {
    setError(null);
    setNotice(null);
    setBusyApplicationId(id);
    try {
      await apiFetch(`/api/v1/admin/loans/applications/${id}/approve`, {
        method: 'POST',
        body: JSON.stringify({
          offeredAmount: Number(offeredAmount),
          interestRate: Number(interestRate),
          termMonths: Number(offeredTerm),
        }),
      });
      setApplications((items) => items.filter((item) => item.id !== id));
      setNotice(t('loansUi.decisionSaved'));
    } catch (cause) {
      setError(errorText(cause, t('loansUi.actionFailed')));
    } finally {
      setBusyApplicationId(null);
    }
  }

  async function reject(id: string) {
    if (!rejectReason.trim()) {
      setError(t('loansUi.rejectionRequired'));
      return;
    }
    setError(null);
    setNotice(null);
    setBusyApplicationId(id);
    try {
      await apiFetch(`/api/v1/admin/loans/applications/${id}/reject`, {
        method: 'POST',
        body: JSON.stringify({ reason: rejectReason }),
      });
      setApplications((items) => items.filter((item) => item.id !== id));
      setNotice(t('loansUi.decisionSaved'));
      setRejectReason('');
    } catch (cause) {
      setError(errorText(cause, t('loansUi.actionFailed')));
    } finally {
      setBusyApplicationId(null);
    }
  }

  return (
    <div className="loans-page">
      <PageHeader title={t('loansMod.loanReview')} />
      <section className="eb-card loans-intro">
        <strong>{t('loansUi.reviewDecision')}</strong>
        <p>{t('loansUi.reviewIntro')}</p>
      </section>
      <ErrorBanner message={error} />
      {notice && <div className="eb-banner-info" role="status">{notice}</div>}

      <section className="eb-card loans-card">
        <h2>{t('loansUi.reviewDecision')}</h2>
        <div className="loans-review-grid">
          <label className="eb-field">
            <span className="eb-label">{t('loansMod.offeredAmount')}</span>
            <input className="eb-input" type="number" min="500" max="100000" step="0.01"
              value={offeredAmount} onChange={(event) => setOfferedAmount(event.target.value)} />
          </label>
          <label className="eb-field">
            <span className="eb-label">{t('loansMod.interestRate')}</span>
            <input className="eb-input" type="number" min="0" step="0.01"
              value={interestRate} onChange={(event) => setInterestRate(event.target.value)} />
          </label>
          <label className="eb-field">
            <span className="eb-label">{t('loansMod.offeredTerm')}</span>
            <input className="eb-input" type="number" min="6" max="120" step="1"
              value={offeredTerm} onChange={(event) => setOfferedTerm(event.target.value)} />
          </label>
        </div>
        <label className="eb-field">
          <span className="eb-label">{t('loansMod.rejectReason')}</span>
          <textarea className="eb-textarea" rows={2} value={rejectReason}
            onChange={(event) => setRejectReason(event.target.value)} />
        </label>
      </section>

      {loading ? <LoadingRows count={3} /> : applications.length === 0 ? (
        <EmptyState sentence={t('loansMod.noPending')} />
      ) : (
        applications.map((application) => (
          <article className="eb-card loans-review-item" key={application.id}>
            <div className="loans-application-heading">
              <strong>{application.amount} EUR · {application.termMonths} {t('loansUi.months')}</strong>
              {application.creditScore !== null && application.creditScore !== undefined && (
                <span className="loans-muted">{t('loansUi.creditScore')}: {application.creditScore}</span>
              )}
            </div>
            <div className="loans-offer-actions">
              <Button type="button" disabled={busyApplicationId !== null}
                onClick={() => void approve(application.id)}>
                {t('loansMod.approve')}
              </Button>
              <Button variant="destructive" type="button" disabled={busyApplicationId !== null}
                onClick={() => void reject(application.id)}>
                {t('loansMod.reject')}
              </Button>
            </div>
          </article>
        ))
      )}
    </div>
  );
}
