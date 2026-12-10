import React, { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../shared/api/httpClient';
import { useAuth } from '../shared/auth/AuthContext';
import { Button, ErrorBanner, FieldError, LanguageSwitch, OtpDialog } from '../shared/components';

export function LoginPage() {
  const { t } = useTranslation();
  const { startLogin, verifyLogin } = useAuth();
  const nav = useNavigate();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [deviceName, setDeviceName] = useState('Web Browser');
  const [errs, setErrs] = useState<{ email?: string; password?: string }>({});
  const [apiError, setApiError] = useState<string | null>(null);
  const [challengeId, setChallengeId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    const next: { email?: string; password?: string } = {};
    if (!email.trim()) next.email = 'Required';
    if (!password) next.password = 'Required';
    setErrs(next);
    if (Object.keys(next).length > 0) return;
    setBusy(true); setApiError(null);
    try { setChallengeId(await startLogin(email.trim(), password, deviceName.trim() || 'Web Browser')); }
    catch (err) { setApiError(err instanceof ApiError ? err.message : 'Unable to sign in.'); }
    finally { setBusy(false); }
  }

  return (
    <div style={{ minHeight: '100vh', display: 'flex', alignItems: 'center', justifyContent: 'center', padding: '1rem' }}>
      <div className="eb-card" style={{ width: '100%', maxWidth: 420, padding: '1.5rem' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '1rem' }}><strong>{t('common.appName')}</strong><LanguageSwitch /></div>
        <h1 style={{ fontSize: '1.35rem', marginTop: 0 }}>{t('auth.title')}</h1>
        <p style={{ color: 'var(--muted)', fontSize: '.9rem' }}>{t('auth.subtitle')}</p>
        <form onSubmit={onSubmit} noValidate>
          <div className="eb-field"><label className="eb-label">{t('auth.email')}</label><input type="email" className="eb-input" value={email} onChange={(e) => setEmail(e.target.value)} /><FieldError message={errs.email} /></div>
          <div className="eb-field"><label className="eb-label">{t('auth.password')}</label><input type="password" className="eb-input" value={password} onChange={(e) => setPassword(e.target.value)} /><FieldError message={errs.password} /></div>
          <div className="eb-field"><label className="eb-label">{t('auth.deviceName')}</label><input type="text" className="eb-input" value={deviceName} onChange={(e) => setDeviceName(e.target.value)} /></div>
          <ErrorBanner message={apiError} />
          <Button variant="primary" type="submit" disabled={busy} style={{ width: '100%' }}>{t('auth.continue')}</Button>
        </form>
        <p style={{ marginTop: '1rem', marginBottom: 0, textAlign: 'center', fontSize: '.9rem', color: 'var(--muted)' }}>
          {t('auth.noAccount')}{' '}
          <Link to="/register" style={{ fontWeight: 700, textDecoration: 'underline', color: 'var(--ink)' }}>
            {t('auth.registerLink')}
          </Link>
        </p>
      </div>
      <OtpDialog open={challengeId !== null} onCancel={() => setChallengeId(null)} onVerify={async (code) => {
        if (!challengeId) return;
        const s = await verifyLogin(challengeId, code);
        setChallengeId(null);
        nav(s.isEmployee ? '/backoffice' : '/app/home', { replace: true });
      }} />
    </div>
  );
}
