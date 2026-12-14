import { FormEvent, useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch } from '../../shared/api/httpClient';
import { Button, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureCardsTranslations } from './i18n';
import './cards.css';

type CardType = 'DEBIT' | 'CREDIT';

interface Card {
  id: string;
  type: CardType;
  last4: string;
  status: string;
  expiresAt: string;
  creditLimit?: string | null;
  outstandingAmount?: string | null;
  availableCredit?: string | null;
}

interface CardDetails {
  card: Card;
  perTransactionAmount: string;
  dailyAmount: string;
  creditLimit?: string | null;
  outstandingAmount?: string | null;
  availableCredit?: string | null;
}

interface BankAccount {
  id: string;
  iban: string;
  currency: string;
  status: string;
}

interface CardOrder {
  id: string;
  cardId: string | null;
  status: string;
  createdAt: string;
}

const errorText = (error: unknown, fallback: string) =>
  error instanceof ApiError
    ? `${error.code}: ${error.message}`
    : error instanceof Error
      ? error.message
      : fallback;

const statusTone = (status: string): 'neutral' | 'ok' | 'warn' | 'danger' => {
  if (status === 'ACTIVE') return 'ok';
  if (status === 'INACTIVE' || status === 'TEMP_BLOCKED') return 'warn';
  if (status === 'PERM_BLOCKED' || status === 'CANCELLED' || status === 'EXPIRED') return 'danger';
  return 'neutral';
};

export function CardsCustomerPage() {
  ensureCardsTranslations();
  const { t } = useTranslation();
  const [cards, setCards] = useState<Card[]>([]);
  const [accounts, setAccounts] = useState<BankAccount[]>([]);
  const [cardsLoading, setCardsLoading] = useState(true);
  const [accountsLoading, setAccountsLoading] = useState(true);
  const [cardsError, setCardsError] = useState<string | null>(null);
  const [accountsError, setAccountsError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [selectedCardId, setSelectedCardId] = useState<string | null>(null);
  const [details, setDetails] = useState<CardDetails | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);
  const [perTransaction, setPerTransaction] = useState('500.00');
  const [daily, setDaily] = useState('1500.00');
  const [debitAccountId, setDebitAccountId] = useState('');
  const [creditLimit, setCreditLimit] = useState('1000');
  const [replacementCard, setReplacementCard] = useState<Card | null>(null);
  const [activationCode, setActivationCode] = useState('');
  const [activationChallengeId, setActivationChallengeId] = useState('');
  const [repaymentAmount, setRepaymentAmount] = useState('');
  const [repaymentAccountId, setRepaymentAccountId] = useState('');
  const [repaymentId, setRepaymentId] = useState('');
  const [repaymentCode, setRepaymentCode] = useState('');
  const [repaymentChallengeId, setRepaymentChallengeId] = useState('');
  const [busyAction, setBusyAction] = useState<string | null>(null);

  const loadCards = useCallback(async () => {
    setCardsLoading(true);
    setCardsError(null);
    try {
      setCards(await apiFetch<Card[]>('/api/v1/cards'));
    } catch (error) {
      setCardsError(errorText(error, t('cardsUi.loadFailed')));
    } finally {
      setCardsLoading(false);
    }
  }, [t]);

  const loadAccounts = useCallback(async () => {
    setAccountsLoading(true);
    setAccountsError(null);
    try {
      setAccounts(await apiFetch<BankAccount[]>('/api/v1/accounts'));
    } catch (error) {
      setAccountsError(errorText(error, t('cardsUi.accountLoadFailed')));
    } finally {
      setAccountsLoading(false);
    }
  }, [t]);

  useEffect(() => {
    void loadCards();
    void loadAccounts();
  }, [loadCards, loadAccounts]);

  const selectedCard = cards.find((card) => card.id === selectedCardId) ?? null;
  const eurAccounts = accounts.filter((account) => account.status === 'OPEN' && account.currency === 'EUR');
  const activeCount = cards.filter((card) => card.status === 'ACTIVE').length;
  const availableCredit = cards
    .filter((card) => card.type === 'CREDIT')
    .reduce((total, card) => total + Number(card.availableCredit ?? 0), 0);

  async function openCard(card: Card) {
    setSelectedCardId(card.id);
    setDetails(null);
    setActionError(null);
    setDetailsLoading(true);
    try {
      const value = await apiFetch<CardDetails>(`/api/v1/cards/${card.id}`);
      setDetails(value);
      setPerTransaction(value.perTransactionAmount);
      setDaily(value.dailyAmount);
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setDetailsLoading(false);
    }
  }

  async function order(type: CardType, event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setActionError(null);
    setNotice(null);
    setBusyAction(`order-${type}`);
    const replacement = replacementCard?.type === type ? replacementCard : null;
    try {
      const result = await apiFetch<CardOrder>('/api/v1/cards/orders', {
        method: 'POST',
        headers: { 'Idempotency-Key': `card-${crypto.randomUUID()}` },
        body: JSON.stringify(type === 'DEBIT'
          ? {
              type,
              accountId: debitAccountId,
              replacesCardId: replacement?.id,
            }
          : {
              type,
              requestedCreditLimit: replacement ? undefined : Number(creditLimit),
              replacesCardId: replacement?.id,
            }),
      });
      setNotice(result.status === 'REJECTED' ? t('cardsUi.orderRejected') : t('cardsUi.orderDone'));
      setReplacementCard(null);
      await loadCards();
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function runCardAction(card: Card, action: 'block' | 'unblock' | 'report-lost') {
    if (action === 'report-lost' && !window.confirm(t('cardsMod.reportLost') + '?')) return;
    setActionError(null);
    setNotice(null);
    setBusyAction(`${action}-${card.id}`);
    try {
      await apiFetch(`/api/v1/cards/${card.id}/${action}`, { method: 'POST' });
      await loadCards();
      if (selectedCardId === card.id) await openCard(card);
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function saveLimits() {
    if (!selectedCard) return;
    setActionError(null);
    setNotice(null);
    setBusyAction('limits');
    try {
      await apiFetch(`/api/v1/cards/${selectedCard.id}/limits`, {
        method: 'PUT',
        body: JSON.stringify({
          perTransactionAmount: Number(perTransaction),
          dailyAmount: Number(daily),
        }),
      });
      setNotice(t('cardsUi.limitsSaved'));
      await openCard(selectedCard);
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function createChallenge(purpose: 'CARD_ACTIVATION' | 'CARD_REPAYMENT', referenceId: string) {
    const result = await apiFetch<{ challengeId: string }>('/api/v1/sca/challenges', {
      method: 'POST',
      body: JSON.stringify({ purpose, referenceId }),
    });
    return result.challengeId;
  }

  async function createActivationChallenge() {
    if (!selectedCard) return;
    setActionError(null);
    setNotice(null);
    setBusyAction('activation-challenge');
    try {
      setActivationChallengeId(await createChallenge('CARD_ACTIVATION', selectedCard.id));
      setNotice(t('cardsMod.sendActivationCode'));
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function activate() {
    if (!selectedCard || !activationChallengeId) return;
    setActionError(null);
    setBusyAction('activate');
    try {
      const verified = await apiFetch<{ scaToken: string }>(
        `/api/v1/sca/challenges/${activationChallengeId}/verify`,
        { method: 'POST', body: JSON.stringify({ code: activationCode }) },
      );
      await apiFetch(`/api/v1/cards/${selectedCard.id}/activate`, {
        method: 'POST',
        headers: { 'X-SCA-Token': verified.scaToken },
      });
      setActivationCode('');
      setActivationChallengeId('');
      setNotice(t('cardsUi.activationDone'));
      await loadCards();
      await openCard(selectedCard);
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function startRepayment() {
    if (!selectedCard) return;
    setActionError(null);
    setNotice(null);
    setBusyAction('repayment');
    try {
      const result = await apiFetch<{ id: string }>(`/api/v1/cards/${selectedCard.id}/repayments`, {
        method: 'POST',
        headers: { 'Idempotency-Key': `repay-${crypto.randomUUID()}` },
        body: JSON.stringify({ accountId: repaymentAccountId, amount: Number(repaymentAmount) }),
      });
      setRepaymentId(result.id);
      setNotice(t('cardsUi.repaymentPending'));
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function createRepaymentChallenge() {
    if (!repaymentId) return;
    setActionError(null);
    setBusyAction('repayment-challenge');
    try {
      setRepaymentChallengeId(await createChallenge('CARD_REPAYMENT', repaymentId));
      setNotice(t('cardsMod.sendRepaymentCode'));
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  async function confirmRepayment() {
    if (!selectedCard || !repaymentId || !repaymentChallengeId) return;
    setActionError(null);
    setBusyAction('confirm-repayment');
    try {
      const verified = await apiFetch<{ scaToken: string }>(
        `/api/v1/sca/challenges/${repaymentChallengeId}/verify`,
        { method: 'POST', body: JSON.stringify({ code: repaymentCode }) },
      );
      await apiFetch(`/api/v1/cards/${selectedCard.id}/repayments/${repaymentId}/confirm`, {
        method: 'POST',
        headers: { 'X-SCA-Token': verified.scaToken },
      });
      setRepaymentId('');
      setRepaymentCode('');
      setRepaymentChallengeId('');
      setNotice(t('cardsUi.repaymentDone'));
      await loadCards();
      await openCard(selectedCard);
    } catch (error) {
      setActionError(errorText(error, t('cardsUi.actionFailed')));
    } finally {
      setBusyAction(null);
    }
  }

  return (
    <div className="cards-page">
      <PageHeader title={t('cardsMod.title')} />
      <section className="eb-card cards-intro">
        <strong>{t('cardsUi.yourCards')}</strong>
        <p>{t('cardsUi.intro')}</p>
      </section>

      <div className="cards-summary" aria-label={t('cardsUi.yourCards')}>
        <div className="cards-summary-item">
          <span>{t('cardsUi.totalCards')}</span>
          <strong>{cards.length}</strong>
        </div>
        <div className="cards-summary-item">
          <span>{t('cardsUi.activeCards')}</span>
          <strong>{activeCount}</strong>
        </div>
        <div className="cards-summary-item">
          <span>{t('cardsUi.availableCredit')}</span>
          <strong>{availableCredit.toFixed(2)} EUR</strong>
        </div>
      </div>

      <ErrorBanner message={cardsError || accountsError || actionError} />
      {notice && <div className="eb-banner-info" role="status">{notice}</div>}

      <section className="cards-section">
        <div className="cards-section-heading">
          <h2>{t('cardsUi.yourCards')}</h2>
          {cardsLoading && <span className="cards-muted">{t('common.loading')}</span>}
        </div>
        {cardsLoading ? <LoadingRows count={2} /> : cards.length === 0 && !cardsError ? (
          <EmptyState sentence={t('cardsUi.noCards')} />
        ) : (
          <div className="cards-grid">
            {cards.map((card) => (
              <article className="eb-card cards-list-item" key={card.id}>
                <button
                  type="button"
                  className="cards-card-select"
                  onClick={() => void openCard(card)}
                  aria-label={`${t('cardsUi.selectCard')}: ${card.type} ${card.last4}`}
                >
                  <div className="cards-card-topline">
                    <strong>{card.type === 'DEBIT' ? t('cardsMod.debitCard') : t('cardsMod.creditCard')}</strong>
                    <StatusLabel status={card.status} tone={statusTone(card.status)} />
                  </div>
                  <div className="cards-number">•••• {card.last4}</div>
                  <div className="cards-card-bottomline">
                    <span>{t('cardsMod.expires')}: {card.expiresAt}</span>
                    <span>{t('cardsMod.details')} →</span>
                  </div>
                </button>
                <div className="cards-card-actions">
                  {card.status === 'ACTIVE' && (
                    <Button variant="secondary" type="button" disabled={busyAction !== null}
                      onClick={() => void runCardAction(card, 'block')}>
                      {t('cardsMod.block')}
                    </Button>
                  )}
                  {card.status === 'TEMP_BLOCKED' && (
                    <Button variant="secondary" type="button" disabled={busyAction !== null}
                      onClick={() => void runCardAction(card, 'unblock')}>
                      {t('cardsMod.unblock')}
                    </Button>
                  )}
                  {card.status !== 'PERM_BLOCKED' && card.status !== 'CANCELLED' && card.status !== 'EXPIRED' && (
                    <Button variant="destructive" type="button" disabled={busyAction !== null}
                      onClick={() => void runCardAction(card, 'report-lost')}>
                      {t('cardsMod.reportLost')}
                    </Button>
                  )}
                  {(card.status === 'PERM_BLOCKED' || card.status === 'EXPIRED') && (
                    <Button variant="secondary" type="button" disabled={busyAction !== null}
                      onClick={() => setReplacementCard(card)}>
                      {t('cardsMod.replace')}
                    </Button>
                  )}
                </div>
              </article>
            ))}
          </div>
        )}
      </section>

      {selectedCard && (
        <section className="eb-card cards-detail-panel">
          <div className="cards-section-heading">
            <h2>{t('cardsMod.details')}</h2>
            <StatusLabel status={selectedCard.status} tone={statusTone(selectedCard.status)} />
          </div>
          {detailsLoading ? <LoadingRows count={2} /> : details && (
            <>
              <div className="cards-detail-grid">
                {details.creditLimit && (
                  <>
                    <div className="cards-detail-value">
                      <span>{t('cardsMod.requestedLimit')}</span>
                      <strong>{details.creditLimit} EUR</strong>
                    </div>
                    <div className="cards-detail-value">
                      <span>{t('cardsMod.repayCredit')}</span>
                      <strong>{details.outstandingAmount} EUR</strong>
                    </div>
                    <div className="cards-detail-value">
                      <span>{t('cardsUi.availableCredit')}</span>
                      <strong>{details.availableCredit} EUR</strong>
                    </div>
                  </>
                )}
              </div>

              <div className="cards-form-grid">
                <label className="eb-field">
                  <span className="eb-label">{t('cardsMod.perPurchaseLimit')}</span>
                  <input className="eb-input" type="number" min="0" max="5000" step="0.01"
                    value={perTransaction} onChange={(event) => setPerTransaction(event.target.value)} />
                </label>
                <label className="eb-field">
                  <span className="eb-label">{t('cardsMod.dailyLimit')}</span>
                  <input className="eb-input" type="number" min="0" max="10000" step="0.01"
                    value={daily} onChange={(event) => setDaily(event.target.value)} />
                </label>
              </div>
              <Button type="button" disabled={busyAction !== null} onClick={() => void saveLimits()}>
                {busyAction === 'limits' ? t('cardsUi.saving') : t('cardsMod.saveLimits')}
              </Button>

              {selectedCard.status === 'INACTIVE' && (
                <div className="cards-section">
                  <p>{t('cardsUi.activationHelp')}</p>
                  <div className="cards-row-actions">
                    <Button variant="secondary" type="button" disabled={busyAction !== null}
                      onClick={() => void createActivationChallenge()}>
                      {t('cardsMod.sendActivationCode')}
                    </Button>
                    {activationChallengeId && (
                      <>
                        <label className="eb-field">
                          <span className="eb-label">{t('cardsMod.sixDigitCode')}</span>
                          <input className="eb-input" inputMode="numeric" maxLength={6}
                            value={activationCode} onChange={(event) => setActivationCode(event.target.value)} />
                        </label>
                        <Button type="button" disabled={busyAction !== null || activationCode.length !== 6}
                          onClick={() => void activate()}>
                          {t('cardsMod.activate')}
                        </Button>
                      </>
                    )}
                  </div>
                </div>
              )}

              {selectedCard.type === 'CREDIT' && (
                <div className="cards-section">
                  <h3>{t('cardsMod.repayCredit')}</h3>
                  <p>{t('cardsUi.repaymentHelp')}</p>
                  <div className="cards-form-grid">
                    <label className="eb-field">
                      <span className="eb-label">{t('cardsMod.amount')}</span>
                      <input className="eb-input" type="number" min="0.01" step="0.01"
                        value={repaymentAmount} onChange={(event) => setRepaymentAmount(event.target.value)} />
                    </label>
                    <label className="eb-field">
                      <span className="eb-label">{t('cardsUi.account')}</span>
                      <select className="eb-select" value={repaymentAccountId}
                        onChange={(event) => setRepaymentAccountId(event.target.value)}>
                        <option value="">{t('cardsUi.chooseAccount')}</option>
                        {eurAccounts.map((account) => (
                          <option key={account.id} value={account.id}>{account.iban}</option>
                        ))}
                      </select>
                    </label>
                  </div>
                  {!accountsLoading && eurAccounts.length === 0 && <p>{t('cardsUi.noAccounts')}</p>}
                  {!repaymentId ? (
                    <Button type="button" disabled={busyAction !== null || !repaymentAccountId || !repaymentAmount}
                      onClick={() => void startRepayment()}>
                      {t('cardsMod.continue')}
                    </Button>
                  ) : (
                    <div className="cards-section">
                      <Button variant="secondary" type="button" disabled={busyAction !== null}
                        onClick={() => void createRepaymentChallenge()}>
                        {t('cardsMod.sendRepaymentCode')}
                      </Button>
                      {repaymentChallengeId && (
                        <>
                          <label className="eb-field">
                            <span className="eb-label">{t('cardsMod.sixDigitCode')}</span>
                            <input className="eb-input" inputMode="numeric" maxLength={6}
                              value={repaymentCode} onChange={(event) => setRepaymentCode(event.target.value)} />
                          </label>
                          <Button type="button" disabled={busyAction !== null || repaymentCode.length !== 6}
                            onClick={() => void confirmRepayment()}>
                            {t('cardsMod.confirmRepayment')}
                          </Button>
                        </>
                      )}
                    </div>
                  )}
                </div>
              )}
            </>
          )}
        </section>
      )}

      <section className="cards-section">
        <div className="cards-section-heading">
          <h2>{t('cardsUi.orderSection')}</h2>
          {replacementCard && (
            <Button variant="secondary" type="button" onClick={() => setReplacementCard(null)}>
              {t('cardsUi.cancelReplacement')}
            </Button>
          )}
        </div>
        {replacementCard && (
          <div className="eb-banner-info" role="status">
            {t('cardsUi.replacePrompt')} •••• {replacementCard.last4}
          </div>
        )}
        {accountsError && <ErrorBanner message={accountsError} />}
        <div className="cards-form-grid">
          <form className="eb-card cards-form-card" onSubmit={(event) => void order('DEBIT', event)}>
            <h2>{t('cardsMod.orderDebit')}</h2>
            <label className="eb-field">
              <span className="eb-label">{t('cardsMod.accountId')}</span>
              <select className="eb-select" value={debitAccountId}
                onChange={(event) => setDebitAccountId(event.target.value)} required>
                <option value="">{t('cardsUi.chooseAccount')}</option>
                {eurAccounts.map((account) => (
                  <option key={account.id} value={account.id}>{account.iban}</option>
                ))}
              </select>
            </label>
            {!accountsLoading && eurAccounts.length === 0 && <p>{t('cardsUi.noAccounts')}</p>}
            <Button type="submit"
              disabled={busyAction !== null || accountsLoading || !debitAccountId || (replacementCard !== null && replacementCard.type !== 'DEBIT')}>
              {replacementCard?.type === 'DEBIT' ? t('cardsUi.replaceDebit') : t('cardsMod.orderDebit')}
            </Button>
          </form>

          <form className="eb-card cards-form-card" onSubmit={(event) => void order('CREDIT', event)}>
            <h2>{t('cardsMod.applyCredit')}</h2>
            <label className="eb-field">
              <span className="eb-label">{t('cardsMod.requestedLimit')}</span>
              <input className="eb-input" type="number" min="100" max="10000" step="0.01"
                value={creditLimit} onChange={(event) => setCreditLimit(event.target.value)}
                disabled={replacementCard?.type === 'CREDIT'} required />
            </label>
            <Button type="submit"
              disabled={busyAction !== null || (replacementCard !== null && replacementCard.type !== 'CREDIT')}>
              {replacementCard?.type === 'CREDIT' ? t('cardsUi.replaceCredit') : t('cardsMod.applyCredit')}
            </Button>
          </form>
        </div>
      </section>
    </div>
  );
}
