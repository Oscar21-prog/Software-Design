import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { setAppLanguage } from '../../i18n';
import { apiFetch, ApiError } from '../../shared/api/httpClient';
import { Button, ErrorBanner, LoadingRows, PageHeader } from '../../shared/components';

interface PrefItem { category: 'TRANSACTIONS' | 'CARDS' | 'LOANS' | 'SECURITY' | 'MARKETING'; pushEnabled: boolean; emailEnabled: boolean; smsEnabled: boolean; editable: boolean; }

export function NotificationSettingsPage() {
  const { t } = useTranslation();
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [lang, setLang] = useState<'EN' | 'LT'>('EN');
  const [prefs, setPrefs] = useState<PrefItem[]>([]);
  const [registered, setRegistered] = useState(false);

  useEffect(() => {
    (async () => {
      setLoading(true);
      try {
        const [s, p] = await Promise.all([apiFetch<{ language: 'EN' | 'LT' }>('/api/v1/notification-settings'), apiFetch<PrefItem[]>('/api/v1/notification-preferences')]);
        setLang(s.language); setPrefs(p);
      } catch (e) { setError(e instanceof ApiError ? e.message : 'Failed to load settings.'); }
      finally { setLoading(false); }
    })();
  }, []);

  return (
    <div>
      <PageHeader title={t('notification.title')} backTo="/app/more" />
      <ErrorBanner message={error} />
      {loading ? <LoadingRows count={5} /> : (
        <>
          <section className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('notification.languageSection')}</h2>
            <div style={{ display: 'flex', gap: '.5rem' }}>
              {(['EN', 'LT'] as const).map((l) => (
                <Button key={l} type="button" variant={lang === l ? 'primary' : 'secondary'} onClick={async () => {
                  try { await apiFetch('/api/v1/notification-settings', { method: 'PUT', body: JSON.stringify({ language: l }) }); setLang(l); setAppLanguage(l); }
                  catch (e) { setError(e instanceof ApiError ? e.message : 'Failed'); }
                }}>{l}</Button>
              ))}
            </div>
          </section>
          <section className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('notification.channelsSection')}</h2>
            <div className="eb-table-wrap">
              <table className="eb-table">
                <thead><tr><th>{t('common.status')}</th><th>{t('notification.push')}</th><th>{t('notification.email')}</th><th>{t('notification.sms')}</th></tr></thead>
                <tbody>
                  {prefs.map((p) => (
                    <tr key={p.category}>
                      <td><strong>{t(`notification.categories.${p.category}`)}</strong>
                        {p.category === 'SECURITY' && <div style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{t('notification.securityHint')}</div>}
                        {p.category === 'MARKETING' && !p.editable && <div style={{ fontSize: '.75rem', color: 'var(--muted)' }}>{t('notification.marketingHint')}</div>}
                      </td>
                      {(['pushEnabled', 'emailEnabled', 'smsEnabled'] as const).map((f) => (
                        <td key={f}><input type="checkbox" checked={p[f]} disabled={!p.editable} style={{ width: 20, height: 20 }} onChange={async () => {
                          try {
                            const saved = await apiFetch<PrefItem>(`/api/v1/notification-preferences/${p.category}`, { method: 'PUT', body: JSON.stringify({ pushEnabled: f === 'pushEnabled' ? !p.pushEnabled : p.pushEnabled, emailEnabled: f === 'emailEnabled' ? !p.emailEnabled : p.emailEnabled, smsEnabled: f === 'smsEnabled' ? !p.smsEnabled : p.smsEnabled }) });
                            setPrefs((prev) => prev.map((x) => (x.category === p.category ? saved : x)));
                          } catch (e) { setError(e instanceof ApiError ? e.message : 'Failed'); }
                        }} /></td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
          <section className="eb-card">
            <h2 style={{ fontSize: '1rem', marginTop: 0 }}>{t('notification.pushDevices')}</h2>
            <div style={{ display: 'flex', gap: '.5rem' }}>
              <Button variant="secondary" type="button" onClick={async () => { await apiFetch('/api/v1/push-tokens/web-default', { method: 'PUT', body: JSON.stringify({ platform: 'WEB', token: `web-${crypto.randomUUID()}` }) }); setRegistered(true); }}>{t('notification.registerDevice')}</Button>
              {registered && <Button variant="destructive" type="button" onClick={async () => { await apiFetch('/api/v1/push-tokens/web-default', { method: 'DELETE' }); setRegistered(false); }}>{t('notification.remove')}</Button>}
            </div>
          </section>
        </>
      )}
    </div>
  );
}
