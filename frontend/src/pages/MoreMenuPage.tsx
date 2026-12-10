import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../shared/auth/AuthContext';
import { Button, PageHeader } from '../shared/components';

export function MoreMenuPage() {
  const { t } = useTranslation();
  const { logout } = useAuth();
  const nav = useNavigate();
  const links = [
    { to: '/app/more/profile', label: t('more.profile') },
    { to: '/app/more/notifications', label: t('more.notifications') },
    { to: '/app/more/approvals', label: t('more.approvals') },
    { to: '/app/more/mandates', label: t('more.mandates') },
    { to: '/app/more/beneficiaries', label: t('more.beneficiaries') },
    { to: '/app/more/kyc', label: t('more.kyc') },
  ];
  return (
    <div>
      <PageHeader title={t('more.title')} />
      <div style={{ display: 'flex', flexDirection: 'column', gap: '.5rem', marginBottom: '1.25rem' }}>
        {links.map((l) => <Link key={l.to} to={l.to} className="eb-card" style={{ minHeight: 44, marginBottom: 0, display: 'flex', alignItems: 'center', justifyContent: 'space-between', fontWeight: 600 }}><span>{l.label}</span><span>&gt;</span></Link>)}
      </div>
      <Button variant="destructive" type="button" onClick={async () => { await logout(); nav('/login'); }} style={{ width: '100%' }}>{t('common.signOut')}</Button>
    </div>
  );
}
