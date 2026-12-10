import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { setAppLanguage } from '../../i18n';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { Button, ConfirmationDialog, EmptyState, ErrorBanner, LoadingRows, PageHeader, StatusLabel } from '../../shared/components';
import { ensureCrmTranslations } from './i18n';
import {
  CompanyDetailsResponse,
  ConsentPurpose,
  CustomerProfileResponse,
  DataRequestRecord,
  downloadAuthenticatedBlob,
  MyCompanySummary,
  RepRole,
  statusTone,
} from './types';

export function CrmProfilePage() {
  ensureCrmTranslations();
  const { t } = useTranslation();
  const [tab, setTab] = useState<'profile' | 'companies' | 'gdpr' | 'register'>('profile');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Profile state (C-W2)
  const [profile, setProfile] = useState<CustomerProfileResponse | null>(null);
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [personalCode, setPersonalCode] = useState('');
  const [dateOfBirth, setDateOfBirth] = useState('');
  const [nationality, setNationality] = useState('LT');
  const [residenceCountry, setResidenceCountry] = useState('LT');
  const [street, setStreet] = useState('');
  const [city, setCity] = useState('');
  const [postalCode, setPostalCode] = useState('');
  const [addrCountry, setAddrCountry] = useState('LT');

  // Contacts & language (C-W2.4)
  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [currentPassword, setCurrentPassword] = useState('');

  // Companies & Structure (C-W4, C-W5)
  const [companies, setCompanies] = useState<MyCompanySummary[]>([]);
  const [selectedCompany, setSelectedCompany] = useState<CompanyDetailsResponse | null>(null);
  const [compName, setCompName] = useState('');
  const [compRegNum, setCompRegNum] = useState('');
  const [compCountry, setCompCountry] = useState('LT');
  const [compLegalForm, setCompLegalForm] = useState('UAB');
  const [compStreet, setCompStreet] = useState('');
  const [compCity, setCompCity] = useState('');
  const [compPostal, setCompPostal] = useState('');
  const [compOwnRole, setCompOwnRole] = useState<RepRole>('DIRECTOR');

  // Add rep / owner inputs
  const [repPersonalCode, setRepPersonalCode] = useState('');
  const [repRole, setRepRole] = useState<RepRole>('ACCOUNTANT');
  const [repValidFrom, setRepValidFrom] = useState(() => new Date().toISOString().slice(0, 10));
  const [ownerName, setOwnerName] = useState('');
  const [ownerCode, setOwnerCode] = useState('');
  const [ownerCountry, setOwnerCountry] = useState('LT');
  const [ownerShare, setOwnerShare] = useState('50.00');
  const [ownerValidFrom, setOwnerValidFrom] = useState(() => new Date().toISOString().slice(0, 10));

  // GDPR state (CRM-05)
  const [dataRequests, setDataRequests] = useState<DataRequestRecord[]>([]);
  const [confirmErasure, setConfirmErasure] = useState(false);

  // Two-step Registration Demo (C-W3, CRM-01)
  const [regFirst, setRegFirst] = useState('');
  const [regLast, setRegLast] = useState('');
  const [regEmail, setRegEmail] = useState('');
  const [regPhone, setRegPhone] = useState('+3706');
  const [regPassword, setRegPassword] = useState('');
  const [regLang, setRegLang] = useState<'LT' | 'EN'>('LT');
  const [regToken, setRegToken] = useState<string | null>(null);
  const [regTerms, setRegTerms] = useState(false);
  const [regDataProc, setRegDataProc] = useState(false);
  const [regMarketing, setRegMarketing] = useState(false);
  const [regEStat, setRegEStat] = useState(true);
  const [regDoneCustomerId, setRegDoneCustomerId] = useState<string | null>(null);

  function hydrateProfile(p: CustomerProfileResponse) {
    setProfile(p);
    setFirstName(p.firstName);
    setLastName(p.lastName);
    setPersonalCode(p.personalCode || '');
    setDateOfBirth(p.dateOfBirth || '');
    setNationality(p.nationality || 'LT');
    setResidenceCountry(p.residenceCountry || 'LT');
    setStreet(p.address?.street || '');
    setCity(p.address?.city || '');
    setPostalCode(p.address?.postalCode || '');
    setAddrCountry(p.address?.country || p.residenceCountry || 'LT');
    setEmail(p.email);
    setPhone(p.phone);
  }

  async function loadAll() {
    setLoading(true);
    setError(null);
    try {
      const p = await apiFetch<CustomerProfileResponse>('/api/v1/profile');
      hydrateProfile(p);
      const [comps, reqs] = await Promise.all([
        apiFetch<MyCompanySummary[]>('/api/v1/companies').catch(() => []),
        apiFetch<DataRequestRecord[]>('/api/v1/profile/data-requests').catch(() => []),
      ]);
      setCompanies(comps);
      setDataRequests(reqs);
    } catch (e) {
      setError(e instanceof ApiError ? `${e.code}: ${e.message}` : 'Failed to load profile.');
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    void loadAll();
  }, []);

  async function handleSaveProfile(e: React.FormEvent) {
    e.preventDefault();
    if (!profile) return;
    setError(null);
    setNotice(null);
    try {
      const canEditLocked = profile.status === 'PROSPECT' || profile.status === 'ONBOARDING';
      const updated = await apiFetch<CustomerProfileResponse>('/api/v1/profile', {
        method: 'PUT',
        body: JSON.stringify({
          firstName,
          lastName,
          personalCode: canEditLocked && personalCode.trim() ? personalCode.trim() : null,
          dateOfBirth: canEditLocked && dateOfBirth ? dateOfBirth : null,
          nationality: nationality.trim() || null,
          residenceCountry: residenceCountry.trim() || null,
          address: street.trim()
            ? { street: street.trim(), city: city.trim(), postalCode: postalCode.trim(), country: addrCountry.trim() || 'LT' }
            : null,
          version: profile.version,
        }),
      });
      hydrateProfile(updated);
      setNotice(t('crmMod.savedOk'));
    } catch (err) {
      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to save profile.');
    }
  }

  async function handleUpdateContacts(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setNotice(null);
    try {
      await apiFetch('/api/v1/profile/contacts', {
        method: 'PUT',
        body: JSON.stringify({ email, phone, currentPassword }),
      });
      setCurrentPassword('');
      await loadAll();
      setNotice(t('crmMod.savedOk'));
    } catch (err) {
      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to update contacts.');
    }
  }

  async function openCompany(companyId: string) {
    setError(null);
    try {
      setSelectedCompany(await apiFetch<CompanyDetailsResponse>(`/api/v1/companies/${companyId}`));
    } catch (err) {
      setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to load company.');
    }
  }

  const lockedFields = profile ? profile.status !== 'PROSPECT' && profile.status !== 'ONBOARDING' : false;

  return (
    <div>
      <PageHeader title={t('more.profile')} backTo="/app/more" />

      <div style={{ display: 'flex', gap: '.4rem', flexWrap: 'wrap', marginBottom: '1rem' }}>
        {(['profile', 'companies', 'gdpr', 'register'] as const).map((k) => (
          <Button key={k} type="button" variant={tab === k ? 'primary' : 'secondary'} onClick={() => { setTab(k); setError(null); setNotice(null); }}>
            {t(`crmMod.tabs.${k}`)}
          </Button>
        ))}
      </div>

      <ErrorBanner message={error} />
      {notice && <div className="eb-banner-info">{notice}</div>}

      {loading && tab !== 'register' ? (
        <LoadingRows count={5} />
      ) : tab === 'profile' ? (
        <>
          {profile && (
            <div className="eb-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '.5rem' }}>
              <div>
                <strong>{profile.firstName} {profile.lastName}</strong>
                <div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>v{profile.version}</div>
              </div>
              <div style={{ display: 'flex', gap: '.4rem' }}>
                <StatusLabel status={profile.status} tone={statusTone(profile.status)} />
                <StatusLabel status={`KYC: ${profile.kycStatus}`} tone={statusTone(profile.kycStatus)} />
              </div>
            </div>
          )}

          <div className="eb-banner-info">{t('crmMod.sensitiveNotice')}</div>

          <form onSubmit={handleSaveProfile} className="eb-card">
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.firstName')}</label>
              <input className="eb-input" value={firstName} onChange={(e) => setFirstName(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.lastName')}</label>
              <input className="eb-input" value={lastName} onChange={(e) => setLastName(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.personalCode')}</label>
              <input className="eb-input" value={personalCode} onChange={(e) => setPersonalCode(e.target.value)} disabled={lockedFields} />
              {lockedFields && <span style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{t('crmMod.lockedAfterActivation')}</span>}
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.dateOfBirth')}</label>
              <input type="date" className="eb-input" value={dateOfBirth} onChange={(e) => setDateOfBirth(e.target.value)} disabled={lockedFields} />
            </div>
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '.6rem' }}>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.nationality')}</label>
                <input className="eb-input" maxLength={2} value={nationality} onChange={(e) => setNationality(e.target.value.toUpperCase())} />
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.residenceCountry')}</label>
                <input className="eb-input" maxLength={2} value={residenceCountry} onChange={(e) => setResidenceCountry(e.target.value.toUpperCase())} />
              </div>
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.street')}</label>
              <input className="eb-input" value={street} onChange={(e) => setStreet(e.target.value)} />
            </div>
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr 80px', gap: '.5rem' }}>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.city')}</label>
                <input className="eb-input" value={city} onChange={(e) => setCity(e.target.value)} />
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.postalCode')}</label>
                <input className="eb-input" value={postalCode} onChange={(e) => setPostalCode(e.target.value)} />
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.country')}</label>
                <input className="eb-input" maxLength={2} value={addrCountry} onChange={(e) => setAddrCountry(e.target.value.toUpperCase())} />
              </div>
            </div>
            <Button variant="primary" type="submit" style={{ width: '100%' }}>{t('crmMod.saveProfile')}</Button>
          </form>

          <form onSubmit={handleUpdateContacts} className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('crmMod.contactsTitle')}</h2>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.email')}</label>
              <input type="email" className="eb-input" value={email} onChange={(e) => setEmail(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.phone')}</label>
              <input className="eb-input" value={phone} onChange={(e) => setPhone(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('crmMod.currentPassword')}</label>
              <input type="password" className="eb-input" value={currentPassword} onChange={(e) => setCurrentPassword(e.target.value)} required />
            </div>
            <Button variant="secondary" type="submit" disabled={!currentPassword} style={{ width: '100%' }}>
              {t('crmMod.updateContacts')}
            </Button>

            <div style={{ marginTop: '1rem', paddingTop: '.75rem', borderTop: '1px solid var(--border)', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
              <span className="eb-label">{t('crmMod.language')}</span>
              <div style={{ display: 'flex', gap: '.4rem' }}>
                {(['EN', 'LT'] as const).map((lng) => (
                  <Button
                    key={lng}
                    type="button"
                    variant={(profile?.language ?? 'EN') === lng ? 'primary' : 'secondary'}
                    onClick={async () => {
                      setAppLanguage(lng);
                      if (profile) {
                        await apiFetch('/api/v1/profile/language', { method: 'PUT', body: JSON.stringify({ language: lng }) });
                        setProfile({ ...profile, language: lng });
                      }
                    }}
                  >
                    {lng}
                  </Button>
                ))}
              </div>
            </div>
          </form>
        </>
      ) : tab === 'companies' ? (
        selectedCompany ? (
          <div>
            <Button variant="secondary" type="button" onClick={() => setSelectedCompany(null)} style={{ marginBottom: '.75rem' }}>
              &lt; {t('crmMod.backToCompanies')}
            </Button>
            <div className="eb-card">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <div>
                  <strong>{selectedCompany.legalName}</strong> ({selectedCompany.legalForm})
                  <div style={{ fontSize: '.82rem', color: 'var(--muted)' }}>
                    {selectedCompany.registrationNumber} · {selectedCompany.registrationCountry}
                  </div>
                </div>
                <StatusLabel status={selectedCompany.status} tone={statusTone(selectedCompany.status)} />
              </div>
            </div>

            {/* Representatives (C-W5.6) */}
            <div className="eb-card">
              <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('crmMod.representatives')}</h3>
              <div className="eb-table-wrap" style={{ marginBottom: '.75rem' }}>
                <table className="eb-table">
                  <thead><tr><th>{t('crmMod.role')}</th><th>{t('crmMod.validFrom')}</th><th>{t('crmMod.validTo')}</th><th>{t('common.actions')}</th></tr></thead>
                  <tbody>
                    {selectedCompany.representatives.map((r) => (
                      <tr key={r.id}>
                        <td><strong>{r.role}</strong><div style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{r.personCustomerId.slice(0, 8)}</div></td>
                        <td>{r.validFrom}</td>
                        <td>{r.validTo || '—'}</td>
                        <td>
                          {!r.validTo && (
                            <Button
                              variant="destructive"
                              type="button"
                              onClick={async () => {
                                try {
                                  const today = new Date().toISOString().slice(0, 10);
                                  await apiFetch(`/api/v1/companies/${selectedCompany.customerId}/representatives/${r.id}`, {
                                    method: 'PATCH',
                                    body: JSON.stringify({ validTo: today }),
                                  });
                                  await openCompany(selectedCompany.customerId);
                                } catch (err) {
                                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                                }
                              }}
                            >
                              {t('crmMod.endRole')}
                            </Button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '.5rem' }}>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.personalCode')}</label>
                  <input className="eb-input" value={repPersonalCode} onChange={(e) => setRepPersonalCode(e.target.value)} />
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.role')}</label>
                  <select className="eb-select" value={repRole} onChange={(e) => setRepRole(e.target.value as RepRole)}>
                    <option value="DIRECTOR">DIRECTOR</option>
                    <option value="ACCOUNTANT">ACCOUNTANT</option>
                    <option value="PROCURATOR">PROCURATOR</option>
                  </select>
                </div>
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.validFrom')}</label>
                <input type="date" className="eb-input" value={repValidFrom} onChange={(e) => setRepValidFrom(e.target.value)} />
              </div>
              <Button
                variant="secondary"
                type="button"
                disabled={!repPersonalCode.trim()}
                onClick={async () => {
                  try {
                    await apiFetch(`/api/v1/companies/${selectedCompany.customerId}/representatives`, {
                      method: 'POST',
                      body: JSON.stringify({ personalCode: repPersonalCode.trim(), role: repRole, validFrom: repValidFrom }),
                    });
                    setRepPersonalCode('');
                    await openCompany(selectedCompany.customerId);
                  } catch (err) {
                    setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                  }
                }}
              >
                {t('crmMod.addRepresentative')}
              </Button>
            </div>

            {/* Beneficial Owners (C-W5.8) */}
            <div className="eb-card">
              <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('crmMod.owners')}</h3>
              {selectedCompany.owners.length > 0 && (
                <div className="eb-table-wrap" style={{ marginBottom: '.75rem' }}>
                  <table className="eb-table">
                    <thead><tr><th>{t('crmMod.ownerName')}</th><th>{t('crmMod.sharePercent')}</th><th>{t('crmMod.validTo')}</th><th>{t('common.actions')}</th></tr></thead>
                    <tbody>
                      {selectedCompany.owners.map((o) => (
                        <tr key={o.id}>
                          <td><strong>{o.name}</strong> ({o.country})</td>
                          <td>{o.sharePercent.toFixed(2)}%</td>
                          <td>{o.validTo || '—'}</td>
                          <td>
                            {!o.validTo && (
                              <Button
                                variant="destructive"
                                type="button"
                                onClick={async () => {
                                  try {
                                    const today = new Date().toISOString().slice(0, 10);
                                    await apiFetch(`/api/v1/companies/${selectedCompany.customerId}/owners/${o.id}`, {
                                      method: 'PATCH',
                                      body: JSON.stringify({ validTo: today }),
                                    });
                                    await openCompany(selectedCompany.customerId);
                                  } catch (err) {
                                    setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                                  }
                                }}
                              >
                                {t('crmMod.endOwnership')}
                              </Button>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}

              <div className="eb-field">
                <label className="eb-label">{t('crmMod.ownerName')}</label>
                <input className="eb-input" value={ownerName} onChange={(e) => setOwnerName(e.target.value)} />
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 80px 110px', gap: '.5rem' }}>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.personalCode')}</label>
                  <input className="eb-input" value={ownerCode} onChange={(e) => setOwnerCode(e.target.value)} />
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.country')}</label>
                  <input className="eb-input" maxLength={2} value={ownerCountry} onChange={(e) => setOwnerCountry(e.target.value.toUpperCase())} />
                </div>
                <div className="eb-field">
                  <label className="eb-label">{t('crmMod.sharePercent')}</label>
                  <input type="number" step="0.01" min="25.01" max="100" className="eb-input" value={ownerShare} onChange={(e) => setOwnerShare(e.target.value)} />
                </div>
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.validFrom')}</label>
                <input type="date" className="eb-input" value={ownerValidFrom} onChange={(e) => setOwnerValidFrom(e.target.value)} />
              </div>
              <Button
                variant="secondary"
                type="button"
                disabled={!ownerName.trim()}
                onClick={async () => {
                  try {
                    await apiFetch(`/api/v1/companies/${selectedCompany.customerId}/owners`, {
                      method: 'POST',
                      body: JSON.stringify({
                        name: ownerName.trim(),
                        personalCode: ownerCode.trim() || null,
                        country: ownerCountry.trim() || 'LT',
                        sharePercent: Number(ownerShare),
                        validFrom: ownerValidFrom,
                      }),
                    });
                    setOwnerName('');
                    setOwnerCode('');
                    await openCompany(selectedCompany.customerId);
                  } catch (err) {
                    setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                  }
                }}
              >
                {t('crmMod.addOwner')}
              </Button>
            </div>
          </div>
        ) : (
          <>
            {companies.length === 0 ? (
              <EmptyState sentence={t('crmMod.companiesEmpty')} />
            ) : (
              companies.map((c) => (
                <div key={c.companyCustomerId} className="eb-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', cursor: 'pointer' }} onClick={() => void openCompany(c.companyCustomerId)}>
                  <div>
                    <strong>{c.legalName}</strong>
                    <div style={{ fontSize: '.8rem', color: 'var(--muted)' }}>{c.registrationNumber} ({c.registrationCountry}) · {c.role}</div>
                  </div>
                  <StatusLabel status={c.status} tone={statusTone(c.status)} />
                </div>
              ))
            )}

            <form
              className="eb-card"
              onSubmit={async (e) => {
                e.preventDefault();
                setError(null);
                try {
                  const created = await apiFetch<CompanyDetailsResponse>('/api/v1/companies', {
                    method: 'POST',
                    body: JSON.stringify({
                      legalName: compName,
                      registrationNumber: compRegNum,
                      registrationCountry: compCountry,
                      legalForm: compLegalForm,
                      registeredAddress: { street: compStreet, city: compCity, postalCode: compPostal, country: compCountry },
                      ownRole: compOwnRole,
                    }),
                  });
                  await loadAll();
                  setSelectedCompany(created);
                } catch (err) {
                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed to create company.');
                }
              }}
            >
              <h3 style={{ marginTop: 0, fontSize: '1rem' }}>{t('crmMod.addCompanyTitle')}</h3>
              <div className="eb-field"><label className="eb-label">{t('crmMod.legalName')}</label><input className="eb-input" value={compName} onChange={(e) => setCompName(e.target.value)} required /></div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 80px 100px', gap: '.5rem' }}>
                <div className="eb-field"><label className="eb-label">{t('crmMod.registrationNumber')}</label><input className="eb-input" value={compRegNum} onChange={(e) => setCompRegNum(e.target.value)} required /></div>
                <div className="eb-field"><label className="eb-label">{t('crmMod.country')}</label><input className="eb-input" maxLength={2} value={compCountry} onChange={(e) => setCompCountry(e.target.value.toUpperCase())} required /></div>
                <div className="eb-field"><label className="eb-label">{t('crmMod.legalForm')}</label><input className="eb-input" value={compLegalForm} onChange={(e) => setCompLegalForm(e.target.value)} required /></div>
              </div>
              <div className="eb-field"><label className="eb-label">{t('crmMod.street')}</label><input className="eb-input" value={compStreet} onChange={(e) => setCompStreet(e.target.value)} required /></div>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '.5rem' }}>
                <div className="eb-field"><label className="eb-label">{t('crmMod.city')}</label><input className="eb-input" value={compCity} onChange={(e) => setCompCity(e.target.value)} required /></div>
                <div className="eb-field"><label className="eb-label">{t('crmMod.postalCode')}</label><input className="eb-input" value={compPostal} onChange={(e) => setCompPostal(e.target.value)} required /></div>
              </div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.ownRole')}</label>
                <select className="eb-select" value={compOwnRole} onChange={(e) => setCompOwnRole(e.target.value as RepRole)}>
                  <option value="DIRECTOR">DIRECTOR</option>
                  <option value="ACCOUNTANT">ACCOUNTANT</option>
                  <option value="PROCURATOR">PROCURATOR</option>
                </select>
              </div>
              <Button variant="primary" type="submit" style={{ width: '100%' }}>{t('crmMod.createCompany')}</Button>
            </form>
          </>
        )
      ) : tab === 'gdpr' ? (
        <>
          <div className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('crmMod.consentsTitle')}</h2>
            {(['DATA_PROCESSING', 'MARKETING', 'E_STATEMENTS'] as ConsentPurpose[]).map((purpose) => {
              const item = (profile?.consents ?? []).find((c) => c.purpose === purpose);
              const granted = item ? item.granted : purpose === 'DATA_PROCESSING';
              const locked = purpose === 'DATA_PROCESSING';
              return (
                <div key={purpose} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', padding: '.6rem 0', borderBottom: '1px solid var(--border)' }}>
                  <div>
                    <strong>{purpose}</strong>
                    {locked && <div style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{t('crmMod.dataProcessingLocked')}</div>}
                  </div>
                  <input
                    type="checkbox"
                    checked={granted}
                    disabled={locked}
                    style={{ width: 22, height: 22 }}
                    onChange={async () => {
                      try {
                        await apiFetch(`/api/v1/profile/consents/${purpose}`, {
                          method: 'PUT',
                          body: JSON.stringify({ granted: !granted }),
                        });
                        await loadAll();
                      } catch (err) {
                        setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                      }
                    }}
                  />
                </div>
              );
            })}
          </div>

          <div className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('crmMod.exportTitle')}</h2>
            <div style={{ display: 'flex', gap: '.5rem', flexWrap: 'wrap', marginBottom: '1rem' }}>
              <Button
                variant="primary"
                type="button"
                onClick={async () => {
                  try {
                    await apiFetch('/api/v1/profile/data-requests', { method: 'POST', body: JSON.stringify({ type: 'EXPORT' }) });
                    await loadAll();
                  } catch (err) {
                    setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
                  }
                }}
              >
                {t('crmMod.requestExport')}
              </Button>
              <Button variant="destructive" type="button" onClick={() => setConfirmErasure(true)}>
                {t('crmMod.requestErasure')}
              </Button>
            </div>

            {dataRequests.length === 0 ? (
              <EmptyState sentence={t('crmMod.requestsEmpty')} />
            ) : (
              <div className="eb-table-wrap">
                <table className="eb-table">
                  <thead><tr><th>Type</th><th>{t('common.status')}</th><th>Details</th><th>{t('common.actions')}</th></tr></thead>
                  <tbody>
                    {dataRequests.map((r) => (
                      <tr key={r.id}>
                        <td><strong>{r.type}</strong></td>
                        <td><StatusLabel status={r.status} tone={statusTone(r.status)} /></td>
                        <td style={{ fontSize: '.8rem' }}>
                          {r.reason ? `${r.reason}${r.eligibleAt ? ` (from ${r.eligibleAt.slice(0, 10)})` : ''}` : r.createdAt.slice(0, 19).replace('T', ' ')}
                        </td>
                        <td>
                          {r.type === 'EXPORT' && r.status === 'COMPLETED' && (
                            <Button
                              variant="secondary"
                              type="button"
                              onClick={async () => {
                                try {
                                  await downloadAuthenticatedBlob(`/api/v1/profile/data-requests/${r.id}/file`, `ebank-gdpr-${r.id}.zip`);
                                } catch (err) {
                                  setError(err instanceof Error ? err.message : 'Download failed');
                                }
                              }}
                            >
                              {t('crmMod.downloadZip')}
                            </Button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          <ConfirmationDialog
            open={confirmErasure}
            destructive
            sentence={t('crmMod.erasureConfirm')}
            onCancel={() => setConfirmErasure(false)}
            onConfirm={async () => {
              setConfirmErasure(false);
              try {
                await apiFetch('/api/v1/profile/data-requests', { method: 'POST', body: JSON.stringify({ type: 'ERASURE' }) });
                await loadAll();
              } catch (err) {
                setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Failed');
              }
            }}
          />
        </>
      ) : (
        /* C-W3 Two-Step Registration Demo */
        <div className="eb-card">
          {regDoneCustomerId ? (
            <div className="eb-banner-info">
              <strong>{t('crmMod.regSuccess')}</strong> <code>{regDoneCustomerId}</code>
            </div>
          ) : !regToken ? (
            <form
              onSubmit={async (e) => {
                e.preventDefault();
                setError(null);
                try {
                  const res = await apiFetch<{ registrationToken: string }>('/api/v1/registrations', {
                    method: 'POST',
                    body: JSON.stringify({
                      firstName: regFirst,
                      lastName: regLast,
                      email: regEmail,
                      phone: regPhone,
                      password: regPassword,
                      language: regLang,
                    }),
                  }, false);
                  setRegToken(res.registrationToken);
                } catch (err) {
                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Registration step 1 failed');
                }
              }}
            >
              <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('crmMod.regStep1')}</h2>
              <div className="eb-field"><label className="eb-label">{t('crmMod.firstName')}</label><input className="eb-input" value={regFirst} onChange={(e) => setRegFirst(e.target.value)} required /></div>
              <div className="eb-field"><label className="eb-label">{t('crmMod.lastName')}</label><input className="eb-input" value={regLast} onChange={(e) => setRegLast(e.target.value)} required /></div>
              <div className="eb-field"><label className="eb-label">{t('crmMod.email')}</label><input type="email" className="eb-input" value={regEmail} onChange={(e) => setRegEmail(e.target.value)} required /></div>
              <div className="eb-field"><label className="eb-label">{t('crmMod.phone')}</label><input className="eb-input" value={regPhone} onChange={(e) => setRegPhone(e.target.value)} required /></div>
              <div className="eb-field"><label className="eb-label">{t('crmMod.password')}</label><input type="password" className="eb-input" value={regPassword} onChange={(e) => setRegPassword(e.target.value)} required /></div>
              <div className="eb-field">
                <label className="eb-label">{t('crmMod.language')}</label>
                <select className="eb-select" value={regLang} onChange={(e) => setRegLang(e.target.value as 'LT' | 'EN')}>
                  <option value="LT">LT</option>
                  <option value="EN">EN</option>
                </select>
              </div>
              <Button variant="primary" type="submit" style={{ width: '100%' }}>{t('auth.continue')}</Button>
            </form>
          ) : (
            <form
              onSubmit={async (e) => {
                e.preventDefault();
                setError(null);
                try {
                  const res = await apiFetch<{ customerId: string }>('/api/v1/registrations/complete', {
                    method: 'POST',
                    headers: { 'X-Registration-Token': regToken },
                    body: JSON.stringify({
                      termsAccepted: regTerms,
                      dataProcessing: regDataProc,
                      marketing: regMarketing,
                      eStatements: regEStat,
                    }),
                  }, false);
                  setRegDoneCustomerId(res.customerId);
                } catch (err) {
                  setError(err instanceof ApiError ? `${err.code}: ${err.message}` : 'Registration step 2 failed');
                }
              }}
            >
              <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('crmMod.regStep2')}</h2>
              <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', marginBottom: '.75rem' }}>
                <input type="checkbox" checked={regTerms} onChange={(e) => setRegTerms(e.target.checked)} /> {t('crmMod.acceptTerms')}
              </label>
              <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', marginBottom: '.75rem' }}>
                <input type="checkbox" checked={regDataProc} onChange={(e) => setRegDataProc(e.target.checked)} /> {t('crmMod.acceptDataProcessing')}
              </label>
              <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', marginBottom: '.75rem' }}>
                <input type="checkbox" checked={regMarketing} onChange={(e) => setRegMarketing(e.target.checked)} /> {t('crmMod.acceptMarketing')}
              </label>
              <label style={{ display: 'flex', gap: '.5rem', alignItems: 'center', marginBottom: '1rem' }}>
                <input type="checkbox" checked={regEStat} onChange={(e) => setRegEStat(e.target.checked)} /> {t('crmMod.acceptEStatements')}
              </label>
              <div style={{ display: 'flex', gap: '.5rem' }}>
                <Button variant="secondary" type="button" onClick={() => setRegToken(null)}>{t('common.back')}</Button>
                <Button variant="primary" type="submit" disabled={!regTerms || !regDataProc} style={{ flex: 1 }}>
                  {t('crmMod.createAccount')}
                </Button>
              </div>
            </form>
          )}
        </div>
      )}
    </div>
  );
}
