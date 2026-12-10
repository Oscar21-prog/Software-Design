import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { useAuth } from '../../shared/auth/AuthContext';
import { Button, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureCrmTranslations } from './i18n';
import {
  Customer360Response,
  CustomerChangeLogRecord,
  CustomerNoteRecord,
  CustomerProductsResponse,
  CustomerSearchItem,
  CustomerStatus,
  CustomerType,
  PagedResult,
  StatusReason,
  statusTone,
} from './types';

export function CrmCustomersBackofficePage() {
  ensureCrmTranslations();
  const { t } = useTranslation();
  const { session } = useAuth();

  // Search state (C-W1.1)
  const [q, setQ] = useState('');
  const [statusFilter, setStatusFilter] = useState<CustomerStatus | ''>('');
  const [typeFilter, setTypeFilter] = useState<CustomerType | ''>('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [results, setResults] = useState<PagedResult<CustomerSearchItem>>({ items: [], totalCount: 0, page: 1, size: 50 });

  // Customer 360 state (C-W1.2–C-W1.6)
  const [selected, setSelected] = useState<Customer360Response | null>(null);
  const [tab, setTab] = useState<'profile' | 'structure' | 'consents' | 'products' | 'notes' | 'history'>('profile');
  const [products, setProducts] = useState<CustomerProductsResponse | null>(null);
  const [notes, setNotes] = useState<CustomerNoteRecord[]>([]);
  const [noteText, setNoteText] = useState('');
  const [history, setHistory] = useState<CustomerChangeLogRecord[]>([]);

  // Status modal state (CRM-04)
  const [statusModalOpen, setStatusModalOpen] = useState(false);
  const [statusAction, setStatusAction] = useState('RESTRICT');
  const [reasonCode, setReasonCode] = useState<StatusReason>('SUSPECTED_FRAUD');
  const [statusComment, setStatusComment] = useState('');

  // Support edit state (CRM-02 back-office)
  const [editFirst, setEditFirst] = useState('');
  const [editLast, setEditLast] = useState('');
  const [editPersonalCode, setEditPersonalCode] = useState('');
  const [editSupportReason, setEditSupportReason] = useState('');

  async function runSearch() {
    setLoading(true);
    setError(null);
    try {
      const params = new URLSearchParams();
      if (q.trim()) params.set('q', q.trim());
      if (statusFilter) params.set('status', statusFilter);
      if (typeFilter) params.set('type', typeFilter);
      const data = await apiFetch<PagedResult<CustomerSearchItem>>(`/api/v1/admin/customers?${params.toString()}`);
      setResults(data);
    } catch (e) {
      setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Search failed.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void runSearch();
  }, []);

  async function openCustomer360(customerId: string) {
    setLoading(true);
    setError(null);
    try {
      const detail = await apiFetch<Customer360Response>(`/api/v1/admin/customers/${customerId}`);
      setSelected(detail);
      setEditFirst(detail.personProfile?.firstName || '');
      setEditLast(detail.personProfile?.lastName || '');
      setEditPersonalCode(detail.personProfile?.personalCode || '');
      setEditSupportReason('');
      const [prod, nts, hist] = await Promise.all([
        apiFetch<CustomerProductsResponse>(`/api/v1/admin/customers/${customerId}/products`),
        apiFetch<CustomerNoteRecord[]>(`/api/v1/admin/customers/${customerId}/notes`),
        apiFetch<PagedResult<CustomerChangeLogRecord>>(`/api/v1/admin/customers/${customerId}/history`),
      ]);
      setProducts(prod);
      setNotes(nts);
      setHistory(hist.items);
    } catch (e) {
      setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Failed to load Customer 360.');
    } finally {
      setLoading(false);
    }
  }

  function allowedActionsFor(status: CustomerStatus): string[] {
    switch (status) {
      case 'ACTIVE':
        return ['RESTRICT', 'BLOCK', 'CLOSE'];
      case 'RESTRICTED':
        return ['LIFT_RESTRICTION', 'BLOCK', 'CLOSE'];
      case 'BLOCKED':
        return ['UNBLOCK', 'CLOSE'];
      case 'PROSPECT':
        return ['CLOSE'];
      default:
        return [];
    }
  }

  const canManageStatus = session?.role === 'COMPLIANCE' || session?.role === 'ADMIN';

  return (
    <div>
      <PageHeader title={t('crmMod.bo.title')} />
      <ErrorBanner message={error} />

      {!selected ? (
        <>
          <form
            className="eb-card"
            style={{ display: 'flex', gap: '.6rem', flexWrap: 'wrap', alignItems: 'flex-end' }}
            onSubmit={(e) => {
              e.preventDefault();
              void runSearch();
            }}
          >
            <div className="eb-field" style={{ flex: '1 1 260px', marginBottom: 0 }}>
              <label className="eb-label">{t('common.actions')}</label>
              <input className="eb-input" placeholder={t('crmMod.bo.searchPlaceholder')} value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
            <div className="eb-field" style={{ marginBottom: 0 }}>
              <label className="eb-label">{t('common.status')}</label>
              <select className="eb-select" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value as CustomerStatus | '')}>
                <option value="">{t('crmMod.bo.allStatuses')}</option>
                {(['PROSPECT', 'ONBOARDING', 'ACTIVE', 'RESTRICTED', 'BLOCKED', 'CLOSED'] as CustomerStatus[]).map((s) => (
                  <option key={s} value={s}>{s}</option>
                ))}
              </select>
            </div>
            <div className="eb-field" style={{ marginBottom: 0 }}>
              <label className="eb-label">Type</label>
              <select className="eb-select" value={typeFilter} onChange={(e) => setTypeFilter(e.target.value as CustomerType | '')}>
                <option value="">{t('crmMod.bo.allTypes')}</option>
                <option value="INDIVIDUAL">INDIVIDUAL</option>
                <option value="LEGAL_ENTITY">LEGAL_ENTITY</option>
              </select>
            </div>
            <Button variant="primary" type="submit">{t('crmMod.bo.searchBtn')}</Button>
          </form>

          {loading ? (
            <LoadingRows count={5} />
          ) : results.items.length === 0 ? (
            <EmptyState />
          ) : (
            <div className="eb-table-wrap">
              <table className="eb-table">
                <thead>
                  <tr>
                    <th>Name</th>
                    <th>Type</th>
                    <th>Code</th>
                    <th>{t('crmMod.email')}</th>
                    <th>{t('common.status')}</th>
                    <th>KYC</th>
                  </tr>
                </thead>
                <tbody>
                  {results.items.map((item) => (
                    <tr key={item.id} style={{ cursor: 'pointer' }} onClick={() => void openCustomer360(item.id)}>
                      <td><strong>{item.displayName}</strong></td>
                      <td>{item.type}</td>
                      <td><code>{item.identifier || '—'}</code></td>
                      <td>{item.email || '—'}</td>
                      <td><StatusLabel status={item.status} tone={statusTone(item.status)} /></td>
                      <td><StatusLabel status={item.kycStatus} tone={statusTone(item.kycStatus)} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      ) : (
        <>
          <Button variant="secondary" type="button" onClick={() => setSelected(null)} style={{ marginBottom: '.75rem' }}>
            &lt; {t('crmMod.bo.backToSearch')}
          </Button>

          {/* Status header C-W1.2 & C-W1.3 */}
          <div className="eb-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '1rem' }}>
            <div>
              <h2 style={{ margin: 0, fontSize: '1.15rem' }}>{selected.displayName}</h2>
              <div style={{ fontSize: '.82rem', color: 'var(--muted)' }}>
                ID: <code>{selected.id}</code> · {selected.type} · {selected.email || '—'} · v{selected.version}
              </div>
            </div>
            <div style={{ display: 'flex', gap: '.5rem', alignItems: 'center', flexWrap: 'wrap' }}>
              <StatusLabel status={selected.status} tone={statusTone(selected.status)} />
              <StatusLabel status={`${t('crmMod.bo.kycSummary')}: ${selected.kycReplica.kycStatus} (${selected.kycReplica.riskLevel})`} tone={statusTone(selected.kycReplica.kycStatus)} />
              {selected.kycReplica.nextReviewDate && (
                <span style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{t('crmMod.bo.nextReview')}: {selected.kycReplica.nextReviewDate}</span>
              )}
              {canManageStatus && allowedActionsFor(selected.status).length > 0 && (
                <Button
                  variant="secondary"
                  type="button"
                  onClick={() => {
                    const acts = allowedActionsFor(selected.status);
                    setStatusAction(acts[0]);
                    setStatusComment('');
                    setStatusModalOpen(true);
                  }}
                >
                  {t('crmMod.bo.statusActionBtn')}
                </Button>
              )}
            </div>
          </div>

          {/* C-W1.4 Tabs */}
          <div style={{ display: 'flex', gap: '.4rem', flexWrap: 'wrap', marginBottom: '1rem' }}>
            {(['profile', 'structure', 'consents', 'products', 'notes', 'history'] as const).map((tb) => (
              <Button key={tb} type="button" variant={tab === tb ? 'primary' : 'secondary'} onClick={() => setTab(tb)}>
                {t(`crmMod.bo.tab${tb.charAt(0).toUpperCase() + tb.slice(1)}`)}
              </Button>
            ))}
          </div>

          {tab === 'profile' && (
            <div className="eb-card">
              {selected.personProfile ? (
                <form
                  onSubmit={async (e) => {
                    e.preventDefault();
                    setError(null);
                    try {
                      await apiFetch(`/api/v1/admin/customers/${selected.id}/profile`, {
                        method: 'PUT',
                        body: JSON.stringify({
                          firstName: editFirst,
                          lastName: editLast,
                          personalCode: editPersonalCode || null,
                          dateOfBirth: selected.personProfile?.dateOfBirth || null,
                          nationality: selected.personProfile?.nationality || null,
                          residenceCountry: selected.personProfile?.residenceCountry || null,
                          address: null,
                          reason: editSupportReason,
                          version: selected.version,
                        }),
                      });
                      await openCustomer360(selected.id);
                    } catch (err) {
                      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to update profile');
                    }
                  }}
                >
                  <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 1fr', gap: '.75rem' }}>
                    <div className="eb-field"><label className="eb-label">{t('crmMod.firstName')}</label><input className="eb-input" value={editFirst} onChange={(e) => setEditFirst(e.target.value)} /></div>
                    <div className="eb-field"><label className="eb-label">{t('crmMod.lastName')}</label><input className="eb-input" value={editLast} onChange={(e) => setEditLast(e.target.value)} /></div>
                    <div className="eb-field"><label className="eb-label">{t('crmMod.personalCode')}</label><input className="eb-input" value={editPersonalCode} onChange={(e) => setEditPersonalCode(e.target.value)} /></div>
                  </div>
                  <p style={{ fontSize: '.85rem', color: 'var(--muted)' }}>
                    DOB: {selected.personProfile.dateOfBirth || '—'} · Nationality: {selected.personProfile.nationality || '—'} · Phone: {selected.personProfile.phone} · Lang: {selected.personProfile.language}
                  </p>
                  {selected.addresses.map((a, idx) => (
                    <p key={idx} style={{ fontSize: '.85rem' }}><strong>{a.type}:</strong> {a.street}, {a.city}, {a.postalCode}, {a.country}</p>
                  ))}
                  <div className="eb-field">
                    <label className="eb-label">{t('crmMod.bo.supportReason')}</label>
                    <input className="eb-input" value={editSupportReason} onChange={(e) => setEditSupportReason(e.target.value)} required />
                  </div>
                  <Button variant="primary" type="submit" disabled={!editSupportReason.trim()}>{t('crmMod.saveProfile')}</Button>
                </form>
              ) : selected.companyProfile ? (
                <div>
                  <p><strong>{selected.companyProfile.legalName}</strong> ({selected.companyProfile.legalForm})</p>
                  <p>Code: <code>{selected.companyProfile.registrationNumber}</code> · Country: {selected.companyProfile.registrationCountry}</p>
                  {selected.addresses.map((a, idx) => (
                    <p key={idx}><strong>{a.type}:</strong> {a.street}, {a.city}, {a.postalCode}, {a.country}</p>
                  ))}
                </div>
              ) : null}
            </div>
          )}

          {tab === 'structure' && (
            <div className="eb-card">
              <h3 style={{ marginTop: 0 }}>{t('crmMod.representatives')}</h3>
              {selected.representatives.length === 0 ? <EmptyState /> : (
                <table className="eb-table" style={{ marginBottom: '1rem' }}>
                  <thead><tr><th>Person ID</th><th>{t('crmMod.role')}</th><th>{t('crmMod.validFrom')}</th><th>{t('crmMod.validTo')}</th></tr></thead>
                  <tbody>{selected.representatives.map((r) => <tr key={r.id}><td><code>{r.personCustomerId}</code></td><td>{r.role}</td><td>{r.validFrom}</td><td>{r.validTo || '—'}</td></tr>)}</tbody>
                </table>
              )}
              <h3>{t('crmMod.owners')}</h3>
              {selected.owners.length === 0 ? <EmptyState /> : (
                <table className="eb-table">
                  <thead><tr><th>{t('crmMod.ownerName')}</th><th>Code</th><th>Country</th><th>{t('crmMod.sharePercent')}</th></tr></thead>
                  <tbody>{selected.owners.map((o) => <tr key={o.id}><td>{o.name}</td><td>{o.personalCode || '—'}</td><td>{o.country}</td><td>{o.sharePercent.toFixed(2)}%</td></tr>)}</tbody>
                </table>
              )}
            </div>
          )}

          {tab === 'consents' && (
            <div className="eb-card">
              <h3 style={{ marginTop: 0 }}>{t('crmMod.bo.kycSummary')}</h3>
              <p>Status: <strong>{selected.kycReplica.kycStatus}</strong> · Risk: <strong>{selected.kycReplica.riskLevel}</strong> · Next review: {selected.kycReplica.nextReviewDate || '—'}</p>
              <h3>{t('crmMod.consentsTitle')}</h3>
              <table className="eb-table">
                <thead><tr><th>Purpose</th><th>Granted</th><th>Updated</th></tr></thead>
                <tbody>{selected.consents.map((c) => <tr key={c.purpose}><td>{c.purpose}</td><td>{c.granted ? 'YES' : 'NO'}</td><td>{c.grantedAt.slice(0, 19).replace('T', ' ')}</td></tr>)}</tbody>
              </table>
            </div>
          )}

          {tab === 'products' && products && (
            <div>
              <div className="eb-card">
                <h3 style={{ marginTop: 0 }}>{t('crmMod.bo.accounts')}</h3>
                {!products.accounts.available ? (
                  <StatusLabel status={t('crmMod.bo.moduleUnavailable')} tone="warn" />
                ) : products.accounts.items.length === 0 ? (
                  <EmptyState />
                ) : (
                  <table className="eb-table">
                    <thead><tr><th>IBAN</th><th>Type</th><th>Balance</th><th>{t('common.status')}</th></tr></thead>
                    <tbody>{products.accounts.items.map((a) => <tr key={a.id}><td><code>{a.iban}</code></td><td>{a.type}</td><td>{Number(a.balance).toFixed(2)} {a.currency}</td><td>{a.status}</td></tr>)}</tbody>
                  </table>
                )}
              </div>

              <div className="eb-card">
                <h3 style={{ marginTop: 0 }}>{t('crmMod.bo.cards')}</h3>
                {!products.cards.available ? (
                  <StatusLabel status={t('crmMod.bo.moduleUnavailable')} tone="warn" />
                ) : products.cards.items.length === 0 ? (
                  <EmptyState />
                ) : (
                  <table className="eb-table">
                    <thead><tr><th>Card</th><th>Type</th><th>Expires</th><th>{t('common.status')}</th></tr></thead>
                    <tbody>{products.cards.items.map((c) => <tr key={c.id}><td>**** {c.last4}</td><td>{c.type}</td><td>{c.expiresAt}</td><td>{c.status}</td></tr>)}</tbody>
                  </table>
                )}
              </div>

              <div className="eb-card">
                <h3 style={{ marginTop: 0 }}>{t('crmMod.bo.loans')}</h3>
                {!products.loans.available ? (
                  <StatusLabel status={t('crmMod.bo.moduleUnavailable')} tone="warn" />
                ) : products.loans.items.length === 0 ? (
                  <EmptyState />
                ) : (
                  <table className="eb-table">
                    <thead><tr><th>ID</th><th>Amount</th><th>Next Due</th><th>{t('common.status')}</th></tr></thead>
                    <tbody>{products.loans.items.map((l) => <tr key={l.id}><td><code>{l.id.slice(0, 8)}</code></td><td>{l.amount} EUR</td><td>{l.nextDueDate || '—'}</td><td>{l.status}</td></tr>)}</tbody>
                  </table>
                )}
              </div>
            </div>
          )}

          {tab === 'notes' && (
            <div className="eb-card">
              <form
                style={{ marginBottom: '1rem' }}
                onSubmit={async (e) => {
                  e.preventDefault();
                  setError(null);
                  try {
                    await apiFetch(`/api/v1/admin/customers/${selected.id}/notes`, {
                      method: 'POST',
                      body: JSON.stringify({ text: noteText }),
                    });
                    setNoteText('');
                    setNotes(await apiFetch<CustomerNoteRecord[]>(`/api/v1/admin/customers/${selected.id}/notes`));
                  } catch (err) {
                    setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to save note');
                  }
                }}
              >
                <div className="eb-field">
                  <textarea
                    className="eb-textarea"
                    rows={3}
                    maxLength={2000}
                    placeholder={t('crmMod.bo.addNotePlaceholder')}
                    value={noteText}
                    onChange={(e) => setNoteText(e.target.value)}
                  />
                  <span style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{noteText.length} / 2000</span>
                </div>
                <Button variant="primary" type="submit" disabled={!noteText.trim()}>{t('crmMod.bo.addNoteBtn')}</Button>
              </form>

              {notes.length === 0 ? (
                <EmptyState sentence={t('crmMod.bo.notesEmpty')} />
              ) : (
                notes.map((n) => (
                  <div key={n.id} style={{ padding: '.65rem 0', borderBottom: '1px solid var(--border)' }}>
                    <div style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{n.createdAt.slice(0, 19).replace('T', ' ')} · <strong>{n.author}</strong></div>
                    <p style={{ margin: '.25rem 0 0' }}>{n.text}</p>
                  </div>
                ))
              )}
            </div>
          )}

          {tab === 'history' && (
            <div className="eb-table-wrap">
              {history.length === 0 ? (
                <EmptyState sentence={t('crmMod.bo.historyEmpty')} />
              ) : (
                <table className="eb-table">
                  <thead><tr><th>Time</th><th>Type</th><th>Field</th><th>Old → New</th><th>Actor</th></tr></thead>
                  <tbody>
                    {history.map((h) => (
                      <tr key={h.id}>
                        <td>{h.createdAt.slice(0, 19).replace('T', ' ')}</td>
                        <td>{h.changeType}</td>
                        <td><strong>{h.field}</strong></td>
                        <td>{h.oldValue || '∅'} → {h.newValue || '∅'}{h.reason ? ` (${h.reason})` : ''}</td>
                        <td>{h.actorType}: {h.actor.slice(0, 8)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </div>
          )}

          {/* C-W1.6 Status Action Dialog */}
          {statusModalOpen && (
            <div className="eb-modal-backdrop" role="dialog" aria-modal="true">
              <div className="eb-modal">
                <h3 style={{ marginTop: 0 }}>{t('crmMod.bo.statusActionBtn')}</h3>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.bo.action')}</label>
                  <select className="eb-select" value={statusAction} onChange={(e) => setStatusAction(e.target.value)}>
                    {allowedActionsFor(selected.status).map((act) => (
                      <option key={act} value={act}>{act}</option>
                    ))}
                  </select>
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.bo.reasonCode')}</label>
                  <select className="eb-select" value={reasonCode} onChange={(e) => setReasonCode(e.target.value as StatusReason)}>
                    {(['AUTHORITY_REQUEST', 'SUSPECTED_FRAUD', 'KYC_EXPIRED', 'CUSTOMER_REQUEST', 'DECEASED', 'OTHER'] as StatusReason[]).map((rc) => (
                      <option key={rc} value={rc}>{rc}</option>
                    ))}
                  </select>
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('common.comment')}</label>
                  <textarea className="eb-textarea" rows={3} value={statusComment} onChange={(e) => setStatusComment(e.target.value)} />
                </div>
                <div style={{ display: 'flex', gap: '.5rem', justifyContent: 'flex-end' }}>
                  <Button variant="secondary" type="button" onClick={() => setStatusModalOpen(false)}>{t('common.cancel')}</Button>
                  <Button
                    variant={statusAction === 'BLOCK' || statusAction === 'CLOSE' ? 'destructive' : 'primary'}
                    type="button"
                    disabled={!statusComment.trim()}
                    onClick={async () => {
                      try {
                        await apiFetch(`/api/v1/admin/customers/${selected.id}/status-actions`, {
                          method: 'POST',
                          body: JSON.stringify({
                            action: statusAction,
                            reasonCode,
                            comment: statusComment.trim(),
                            version: selected.version,
                          }),
                        });
                        setStatusModalOpen(false);
                        await openCustomer360(selected.id);
                      } catch (err) {
                        setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Status action failed');
                      }
                    }}
                  >
                    {t('common.confirm')}
                  </Button>
                </div>
              </div>
            </div>
          )}
        </>
      )}
    </div>
  );
}
