import { FormEvent, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

type Card = {
  id: string;
  type: 'DEBIT' | 'CREDIT';
  last4: string;
  status: string;
  expiresAt: string;
};

async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, init);
  if (!response.ok) throw new Error(await response.text());
  return response.json();
}

export function CardsCustomerPage() {
  const { t } = useTranslation();
  const [cards, setCards] = useState<Card[]>([]);
  const [accountId, setAccountId] = useState('');
  const [creditLimit, setCreditLimit] = useState('1000');
  const [message, setMessage] = useState('');
  const [selectedCard, setSelectedCard] = useState<Card | null>(null);
  const [details, setDetails] = useState<any>(null);
  const [perTransaction, setPerTransaction] = useState('500');
  const [daily, setDaily] = useState('1500');
  const [challengeCode, setChallengeCode] = useState('');
  const [challengeId, setChallengeId] = useState('');
  const [repaymentAmount, setRepaymentAmount] = useState('');
  const [repaymentAccount, setRepaymentAccount] = useState('');
  const [repaymentId, setRepaymentId] = useState('');
  const [replacesCardId, setReplacesCardId] = useState('');

  const load = () => api<Card[]>('/api/v1/cards').then(setCards).catch(() => setCards([]));
  useEffect(() => {
    void load();
  }, []);

  async function order(type: 'DEBIT' | 'CREDIT', event: FormEvent) {
    event.preventDefault();
    try {
      await api('/api/v1/cards/orders', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': `card-${crypto.randomUUID()}` },
        body: JSON.stringify(type === 'DEBIT'
          ? { type, accountId, replacesCardId: replacesCardId || undefined }
          : {
              type,
              requestedCreditLimit: replacesCardId ? undefined : Number(creditLimit),
              replacesCardId: replacesCardId || undefined,
            }),
      });
      setMessage(type === 'DEBIT' ? 'Debit card ordered.' : 'Credit card application submitted.');
      load();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : 'Card action failed.');
    }
  }

  async function action(cardId: string, actionName: 'block' | 'unblock' | 'report-lost') {
    if (actionName === 'report-lost' && !window.confirm('Confirm report of lost or stolen card?'))
      return;
    await api(`/api/v1/cards/${cardId}/${actionName}`, { method: 'POST' });
    load();
  }

  async function openCard(card: Card) {
    setSelectedCard(card);
    const value = await api<any>(`/api/v1/cards/${card.id}`);
    setDetails(value);
    setPerTransaction(value.perTransactionAmount);
    setDaily(value.dailyAmount);
  }

  async function saveLimits() {
    if (!selectedCard) return;
    await api(`/api/v1/cards/${selectedCard.id}/limits`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ perTransactionAmount: Number(perTransaction), dailyAmount: Number(daily) }),
    });
    await openCard(selectedCard);
  }

  async function createActivationChallenge() {
    if (!selectedCard) return;
    const challenge = await api<{ id: string }>('/api/v1/sca/challenges', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ purpose: 'CARD_ACTIVATION', referenceId: selectedCard.id }),
    });
    setChallengeId(challenge.id);
  }

  async function activate() {
    if (!selectedCard || !challengeId) return;
    const verified = await api<{ scaToken: string }>(`/api/v1/sca/challenges/${challengeId}/verify`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: challengeCode }),
    });
    await api(`/api/v1/cards/${selectedCard.id}/activate`, {
      method: 'POST',
      headers: { 'X-SCA-Token': verified.scaToken },
    });
    load();
  }

  async function repay() {
    if (!selectedCard) return;
    const repayment = await api<{ id: string }>(`/api/v1/cards/${selectedCard.id}/repayments`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'Idempotency-Key': `repay-${crypto.randomUUID()}` },
      body: JSON.stringify({ accountId: repaymentAccount, amount: Number(repaymentAmount) }),
    });
    setRepaymentId(repayment.id);
    setMessage('Repayment pending SCA confirmation.');
  }

  async function createRepaymentChallenge() {
    if (!selectedCard || !repaymentId) return;
    const challenge = await api<{ id: string }>('/api/v1/sca/challenges', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ purpose: 'CARD_REPAYMENT', referenceId: repaymentId }),
    });
    setChallengeId(challenge.id);
  }

  async function confirmRepayment() {
    if (!selectedCard || !repaymentId || !challengeId) return;
    const verified = await api<{ scaToken: string }>(`/api/v1/sca/challenges/${challengeId}/verify`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: challengeCode }),
    });
    await api(`/api/v1/cards/${selectedCard.id}/repayments/${repaymentId}/confirm`, {
      method: 'POST',
      headers: { 'X-SCA-Token': verified.scaToken },
    });
    setMessage('Repayment completed.');
  }

  return (
    <section className="stack">
      <h1>{t('cardsMod.title')}</h1>
      {message && <p role="status">{message}</p>}
      <div className="grid cards-grid">
        {cards.map(card => (
          <article className="card" key={card.id} onClick={() => openCard(card)}>
            <h2>{card.type} •••• {card.last4}</h2>
            <p>{t('cardsMod.status')}: {card.status}</p>
            <p>{t('cardsMod.expires')}: {card.expiresAt}</p>
            {card.status === 'ACTIVE' && <button onClick={() => action(card.id, 'block')}>{t('cardsMod.block')}</button>}
            {card.status === 'TEMP_BLOCKED' && <button onClick={() => action(card.id, 'unblock')}>{t('cardsMod.unblock')}</button>}
            {card.status !== 'PERM_BLOCKED' && card.status !== 'CANCELLED' &&
              <button onClick={() => action(card.id, 'report-lost')}>{t('cardsMod.reportLost')}</button>}
            {card.status === 'PERM_BLOCKED' &&
              <button onClick={() => setReplacesCardId(card.id)}>{t('cardsMod.replace')}</button>}
          </article>
        ))}
      </div>
      {selectedCard && details && (
        <section className="card stack">
          <h2>{t('cardsMod.details')} •••• {selectedCard.last4}</h2>
          {details.creditLimit && (
            <p>Credit: {details.creditLimit} EUR · Outstanding: {details.outstandingAmount} EUR · Available: {details.availableCredit} EUR</p>
          )}
          <label>{t('cardsMod.perPurchaseLimit')}<input type="number" min="0" max="5000" value={perTransaction} onChange={e => setPerTransaction(e.target.value)} /></label>
          <label>{t('cardsMod.dailyLimit')}<input type="number" min="0" max="10000" value={daily} onChange={e => setDaily(e.target.value)} /></label>
          <button onClick={saveLimits}>{t('cardsMod.saveLimits')}</button>
          {selectedCard.status === 'INACTIVE' && (
            <>
              <button onClick={createActivationChallenge}>{t('cardsMod.sendActivationCode')}</button>
              <label>{t('cardsMod.sixDigitCode')}<input value={challengeCode} onChange={e => setChallengeCode(e.target.value)} /></label>
              <button onClick={activate}>{t('cardsMod.activate')}</button>
            </>
          )}
          {selectedCard.type === 'CREDIT' && (
            <>
              <h3>{t('cardsMod.repayCredit')}</h3>
              <label>{t('cardsMod.amount')}<input type="number" value={repaymentAmount} onChange={e => setRepaymentAmount(e.target.value)} /></label>
              <label>Account ID<input value={repaymentAccount} onChange={e => setRepaymentAccount(e.target.value)} /></label>
              <button onClick={repay}>{t('cardsMod.continue')}</button>
              {repaymentId && (
                <>
                  <button onClick={createRepaymentChallenge}>{t('cardsMod.sendRepaymentCode')}</button>
                  <label>{t('cardsMod.sixDigitCode')}<input value={challengeCode} onChange={e => setChallengeCode(e.target.value)} /></label>
                  <button onClick={confirmRepayment}>{t('cardsMod.confirmRepayment')}</button>
                </>
              )}
            </>
          )}
        </section>
      )}
      <form onSubmit={event => order('DEBIT', event)} className="stack">
        <h2>{t('cardsMod.orderDebit')}</h2>
        {replacesCardId && <p>Replacement for card {replacesCardId}</p>}
        <label>Open EUR account ID<input value={accountId} onChange={e => setAccountId(e.target.value)} required /></label>
        <button type="submit">{t('cardsMod.orderDebit')}</button>
      </form>
      <form onSubmit={event => order('CREDIT', event)} className="stack">
        <h2>{t('cardsMod.applyCredit')}</h2>
        <label>Requested limit EUR<input type="number" min="100" max="10000" value={creditLimit} onChange={e => setCreditLimit(e.target.value)} required /></label>
        <button type="submit">{t('cardsMod.applyCredit')}</button>
      </form>
    </section>
  );
}
