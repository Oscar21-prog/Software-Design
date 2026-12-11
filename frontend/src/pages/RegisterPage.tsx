import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { apiFetch, ApiError } from '../shared/api/httpClient';
import { Button, ErrorBanner, LanguageSwitch } from '../shared/components';

export function RegisterPage() {
  const { t, i18n } = useTranslation();
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [email, setEmail] = useState('');
  const [phone, setPhone] = useState('');
  const [password, setPassword] = useState('');
  const [language, setLanguage] = useState<'EN' | 'LT'>(i18n.language === 'LT' ? 'LT' : 'EN');

  const [regToken, setRegToken] = useState<string | null>(null);
  const [termsAccepted, setTermsAccepted] = useState(false);
  const [dataProcessing, setDataProcessing] = useState(false);
  const [marketing, setMarketing] = useState(false);
  const [eStatements, setEStatements] = useState(true);

  const [doneCustomerId, setDoneCustomerId] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  function getRegistrationErrorMessage(err: unknown): string {
    if (!(err instanceof ApiError)) return t('register.errors.requestFailed');

    if (err.fieldErrors) {
      const fieldLabels: Record<string, string> = {
        FirstName: t('register.firstName'),
        LastName: t('register.lastName'),
        Email: t('auth.email'),
        Phone: t('register.phone'),
        Password: t('auth.password'),
        Language: t('register.preferredLanguage'),
        TermsAccepted: t('register.acceptTerms'),
        DataProcessing: t('register.acceptDataProcessing'),
        Marketing: t('register.acceptMarketing'),
        EStatements: t('register.acceptEStatements'),
      };
      const messages = Object.entries(err.fieldErrors).flatMap(([field, fieldMessages]) =>
        fieldMessages.map((message) => {
          const label = Object.entries(fieldLabels)
            .find(([name]) => name.toLowerCase() === field.toLowerCase())?.[1]
            || (field ? field : t('register.errors.requestField'));
          if (/required/i.test(message)) return t('register.errors.required', { field: label });
          if (field.toLowerCase() === 'email' && /valid|email/i.test(message))
            return t('register.errors.invalidEmail');
          if (field.toLowerCase() === 'language' && /could not be converted|json value/i.test(message))
            return t('register.errors.invalidLanguage');
          return `${label}: ${message}`;
        }),
      );
      if (messages.length > 0) return messages.join(' ');
    }

    switch (err.code) {
      case 'WEAK_PASSWORD':
        return t('register.errors.weakPassword');
      case 'EMAIL_ALREADY_USED':
        return t('register.errors.emailAlreadyUsed');
      case 'REGISTRATION_TOKEN_INVALID':
        return t('register.errors.registrationExpired');
      case 'VALIDATION_ERROR':
        if (/first name and last name/i.test(err.message)) return t('register.errors.nameRequired');
        if (/valid email/i.test(err.message)) return t('register.errors.invalidEmail');
        if (/phone number/i.test(err.message)) return t('register.errors.phoneRequired');
        if (/terms and conditions/i.test(err.message)) return t('register.errors.termsRequired');
        if (/data processing/i.test(err.message)) return t('register.errors.dataProcessingRequired');
        return err.message;
      default:
        return err.status >= 500 || err.code.startsWith('HTTP_')
          ? t('register.errors.requestFailed')
          : err.message;
    }
  }

  async function handleStep1(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const res = await apiFetch<{ registrationToken: string }>('/api/v1/registrations', {
        method: 'POST',
        body: JSON.stringify({
          firstName: firstName.trim(),
          lastName: lastName.trim(),
          email: email.trim(),
          phone: phone.trim(),
          password,
          language,
        }),
      }, false);
      setRegToken(res.registrationToken);
    } catch (err) {
      setError(getRegistrationErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function handleStep2(e: React.FormEvent) {
    e.preventDefault();
    if (!regToken) return;
    setBusy(true);
    setError(null);
    try {
      const res = await apiFetch<{ customerId: string }>('/api/v1/registrations/complete', {
        method: 'POST',
        headers: { 'X-Registration-Token': regToken },
        body: JSON.stringify({
          termsAccepted,
          dataProcessing,
          marketing,
          eStatements,
        }),
      }, false);
      setDoneCustomerId(res.customerId);
    } catch (err) {
      setError(getRegistrationErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div style={{ minHeight: '100vh', display: 'flex', alignItems: 'center', justifyContent: 'center', padding: '1rem' }}>
      <div className="eb-card" style={{ width: '100%', maxWidth: 460, padding: '1.5rem' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '1rem' }}>
          <strong>{t('common.appName')}</strong>
          <LanguageSwitch />
        </div>
        <h1 style={{ fontSize: '1.35rem', marginTop: 0 }}>{t('register.title')}</h1>

        {doneCustomerId ? (
          <div>
            <div className="eb-banner-info">
              <strong>{t('register.successTitle')}</strong>
              <p style={{ margin: '.4rem 0' }}>{t('register.successBody')}</p>
              <code style={{ fontSize: '.8rem' }}>{doneCustomerId}</code>
            </div>
            <Link to="/login" className="eb-btn eb-btn-primary" style={{ width: '100%' }}>
              {t('register.goToLogin')}
            </Link>
          </div>
        ) : !regToken ? (
          <form onSubmit={handleStep1}>
            <p style={{ color: 'var(--muted)', fontSize: '.9rem' }}>{t('register.subtitle')}</p>
            <div className="eb-field">
              <label className="eb-label">{t('register.firstName')}</label>
              <input className="eb-input" value={firstName} onChange={(e) => setFirstName(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('register.lastName')}</label>
              <input className="eb-input" value={lastName} onChange={(e) => setLastName(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('auth.email')}</label>
              <input type="email" className="eb-input" value={email} onChange={(e) => setEmail(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('register.phone')}</label>
              <input className="eb-input" value={phone} onChange={(e) => setPhone(e.target.value)} required />
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('auth.password')}</label>
              <input type="password" className="eb-input" value={password} onChange={(e) => setPassword(e.target.value)} required />
              <span style={{ fontSize: '.78rem', color: 'var(--muted)' }}>{t('register.passwordHint')}</span>
            </div>
            <div className="eb-field">
              <label className="eb-label">{t('register.preferredLanguage')}</label>
              <select className="eb-select" value={language} onChange={(e) => setLanguage(e.target.value as 'EN' | 'LT')}>
                <option value="EN">EN</option>
                <option value="LT">LT</option>
              </select>
            </div>
            <ErrorBanner message={error} />
            <Button variant="primary" type="submit" disabled={busy} style={{ width: '100%' }}>
              {t('auth.continue')}
            </Button>
          </form>
        ) : (
          <form onSubmit={handleStep2}>
            <p style={{ color: 'var(--muted)', fontSize: '.9rem' }}>{t('register.subtitleStep2')}</p>
            <label style={{ display: 'flex', gap: '.5rem', alignItems: 'flex-start', marginBottom: '.75rem', fontSize: '.9rem' }}>
              <input type="checkbox" checked={termsAccepted} onChange={(e) => setTermsAccepted(e.target.checked)} style={{ marginTop: 3 }} />
              <span>{t('register.acceptTerms')}</span>
            </label>
            <label style={{ display: 'flex', gap: '.5rem', alignItems: 'flex-start', marginBottom: '.75rem', fontSize: '.9rem' }}>
              <input type="checkbox" checked={dataProcessing} onChange={(e) => setDataProcessing(e.target.checked)} style={{ marginTop: 3 }} />
              <span>{t('register.acceptDataProcessing')}</span>
            </label>
            <label style={{ display: 'flex', gap: '.5rem', alignItems: 'flex-start', marginBottom: '.75rem', fontSize: '.9rem' }}>
              <input type="checkbox" checked={marketing} onChange={(e) => setMarketing(e.target.checked)} style={{ marginTop: 3 }} />
              <span>{t('register.acceptMarketing')}</span>
            </label>
            <label style={{ display: 'flex', gap: '.5rem', alignItems: 'flex-start', marginBottom: '1rem', fontSize: '.9rem' }}>
              <input type="checkbox" checked={eStatements} onChange={(e) => setEStatements(e.target.checked)} style={{ marginTop: 3 }} />
              <span>{t('register.acceptEStatements')}</span>
            </label>
            <ErrorBanner message={error} />
            <div style={{ display: 'flex', gap: '.5rem' }}>
              <Button variant="secondary" type="button" onClick={() => setRegToken(null)} disabled={busy}>
                {t('common.back')}
              </Button>
              <Button variant="primary" type="submit" disabled={!termsAccepted || !dataProcessing || busy} style={{ flex: 1 }}>
                {t('register.submit')}
              </Button>
            </div>
          </form>
        )}

        <p style={{ marginTop: '1rem', marginBottom: 0, textAlign: 'center', fontSize: '.9rem', color: 'var(--muted)' }}>
          {t('register.haveAccount')}{' '}
          <Link to="/login" style={{ fontWeight: 700, textDecoration: 'underline', color: 'var(--ink)' }}>
            {t('register.signInLink')}
          </Link>
        </p>
      </div>
    </div>
  );
}
