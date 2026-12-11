import { FormEvent, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

type Application = {
  id: string;
  amount: string;
  termMonths: number;
  status: string;
  rejectionReason?: string;
  creditScore?: number;
};

async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, init);
  if (!response.ok) throw new Error(await response.text());
  return response.json();
}

export function LoansCustomerPage() {
  const { t } = useTranslation();
  const [applications, setApplications] = useState<Application[]>([]);
  const [amount, setAmount] = useState('6000');
  const [term, setTerm] = useState('24');
  const [income, setIncome] = useState('3000');
  const [accountId, setAccountId] = useState('');
  const [message, setMessage] = useState('');
  const [loans, setLoans] = useState<any[]>([]);
  const [selectedLoan, setSelectedLoan] = useState<any>(null);
  const [schedule, setSchedule] = useState<any[]>([]);
  const [offerId, setOfferId] = useState('');
  const [offerCode, setOfferCode] = useState('');
  const [calculator, setCalculator] = useState<{ monthlyPayment: string; totalCost: string } | null>(null);
  const [offerChallengeId, setOfferChallengeId] = useState('');

  useEffect(() => {
    api<any[]>('/api/v1/loans').then(setLoans).catch(() => setLoans([]));
  }, []);

  async function calculate() {
    const result = await api<{ monthlyPayment: string; totalCost: string }>(
      `/api/v1/loans/calculator?amount=${amount}&termMonths=${term}`);
    setCalculator(result);
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    try {
      const application = await api<Application>('/api/v1/loans/applications', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          amount: `${Number(amount).toFixed(2)}`,
          termMonths: Number(term),
          income: `${Number(income).toFixed(2)}`,
          purpose: 'PERSONAL',
          accountId,
        }),
      });
      setApplications(items => [application, ...items]);
      setMessage('Loan application submitted.');
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Application failed.');
    }
  }

  async function openSchedule(loan: any) {
    setSelectedLoan(loan);
    setSchedule(await api<any[]>(`/api/v1/loans/${loan.id}/schedule`));
  }

  async function declineOffer() {
    if (!offerId) return;
    await api(`/api/v1/loans/offers/${offerId}/decline`, { method: 'POST' });
    setMessage('Offer declined.');
  }

  async function createOfferChallenge() {
    if (!offerId) return;
    const challenge = await api<{ id: string }>('/api/v1/sca/challenges', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ purpose: 'PAYMENT_APPROVAL', referenceId: offerId }),
    });
    setOfferChallengeId(challenge.id);
  }

  async function signOffer() {
    if (!offerId) return;
    let scaToken = offerCode;
    if (offerChallengeId) {
      const verified = await api<{ scaToken: string }>(
        `/api/v1/sca/challenges/${offerChallengeId}/verify`,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ code: offerCode }),
        });
      scaToken = verified.scaToken;
    }
    await api(`/api/v1/loans/offers/${offerId}/sign`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: scaToken }),
    });
    setMessage('Offer signed and payout submitted.');
  }

  return (
    <section className="stack">
      <h1>{t('loansMod.title')}</h1>
      {message && <p role="status">{message}</p>}
      <form onSubmit={submit} className="stack">
        <h2>{t('loansMod.apply')}</h2>
        <label>{t('loansMod.amount')}<input type="number" min="500" max="100000" value={amount} onChange={e => setAmount(e.target.value)} /></label>
        <label>{t('loansMod.term')}<input type="number" min="6" max="120" value={term} onChange={e => setTerm(e.target.value)} /></label>
        <label>{t('loansMod.income')}<input type="number" min="0" value={income} onChange={e => setIncome(e.target.value)} /></label>
        <label>{t('loansMod.payoutAccount')}<input value={accountId} onChange={e => setAccountId(e.target.value)} required /></label>
        <button type="button" onClick={calculate}>{t('loansMod.calculate')}</button>
        {calculator && <p>Monthly: {calculator.monthlyPayment} EUR · Total: {calculator.totalCost} EUR</p>}
        <button type="submit">{t('loansMod.submit')}</button>
      </form>
      {applications.length === 0 && <p>{t('loansMod.noApplications')}</p>}
      {applications.map(application => (
        <article className="card" key={application.id}>
          <p>{application.amount} EUR · {application.termMonths} months · {application.status}</p>
          {application.rejectionReason && <p>{application.rejectionReason}</p>}
        </article>
      ))}
      <h2>{t('loansMod.yourLoans')}</h2>
      {loans.map(loan => (
        <article className="card" key={loan.id} onClick={() => openSchedule(loan)}>
          <p>{loan.amount} EUR · {loan.termMonths} months · {loan.status}</p>
        </article>
      ))}
      {selectedLoan && (
        <section className="card stack">
          <h2>{t('loansMod.schedule')}</h2>
          {schedule.map(item => (
            <p key={item.id}>{item.installmentNumber}. {item.dueDate}: {item.totalAmount} EUR</p>
          ))}
        </section>
      )}
      <section className="card stack">
        <h2>{t('loansMod.approvedOffer')}</h2>
        <label>{t('loansMod.offerId')}<input value={offerId} onChange={e => setOfferId(e.target.value)} /></label>
        <button onClick={createOfferChallenge}>Send one-time code</button>
        <label>{t('loansMod.code')}<input value={offerCode} onChange={e => setOfferCode(e.target.value)} /></label>
        <button onClick={signOffer}>{t('loansMod.sign')}</button>
        <button onClick={declineOffer}>{t('loansMod.decline')}</button>
      </section>
    </section>
  );
}

export function LoansBackofficePage() {
  const { t } = useTranslation();
  const [applications, setApplications] = useState<Application[]>([]);
  const [rejectReason, setRejectReason] = useState('');
  const [offeredAmount, setOfferedAmount] = useState('6000');
  const [interestRate, setInterestRate] = useState('5');
  const [offeredTerm, setOfferedTerm] = useState('24');
  useEffect(() => {
    api<Application[]>('/api/v1/admin/loans/applications?status=PENDING_REVIEW')
      .then(setApplications)
      .catch(() => setApplications([]));
  }, []);

  async function approve(id: string) {
    await api(`/api/v1/admin/loans/applications/${id}/approve`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        offeredAmount: Number(offeredAmount),
        interestRate: Number(interestRate),
        termMonths: Number(offeredTerm),
      }),
    });
    setApplications(items => items.filter(item => item.id !== id));
  }

  async function reject(id: string) {
    if (!rejectReason.trim()) return;
    await api(`/api/v1/admin/loans/applications/${id}/reject`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ reason: rejectReason }),
    });
    setApplications(items => items.filter(item => item.id !== id));
  }

  return (
    <section className="stack">
      <h1>{t('loansMod.loanReview')}</h1>
      {applications.length === 0 && <p>{t('loansMod.noPending')}</p>}
      <section className="stack">
        <label>{t('loansMod.offeredAmount')}<input type="number" value={offeredAmount} onChange={e => setOfferedAmount(e.target.value)} /></label>
        <label>{t('loansMod.interestRate')}<input type="number" value={interestRate} onChange={e => setInterestRate(e.target.value)} /></label>
        <label>{t('loansMod.offeredTerm')}<input type="number" value={offeredTerm} onChange={e => setOfferedTerm(e.target.value)} /></label>
      </section>
      {applications.map(application => (
        <article className="card" key={application.id}>
          <p>{application.amount} EUR · {application.termMonths} months · score {application.creditScore ?? '-'}</p>
          <button onClick={() => approve(application.id)}>{t('loansMod.approve')}</button>
          <label>{t('loansMod.rejectReason')}<input value={rejectReason} onChange={e => setRejectReason(e.target.value)} /></label>
          <button onClick={() => reject(application.id)}>{t('loansMod.reject')}</button>
        </article>
      ))}
    </section>
  );
}
