import { NavLink, Outlet } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { LanguageSwitch } from '../shared/components';

export function CustomerLayout() {
  const { t } = useTranslation();
  const tabs = [
    { to: '/app/home', label: t('nav.home') },
    { to: '/app/payments', label: t('nav.payments') },
    { to: '/app/cards', label: t('nav.cards') },
    { to: '/app/loans', label: t('nav.loans') },
    { to: '/app/more', label: t('nav.more') },
  ];
  return (
    <div className="eb-customer-shell">
      <header className="eb-customer-topbar"><strong>{t('common.appName')}</strong><LanguageSwitch /></header>
      <main className="eb-customer-main"><Outlet /></main>
      <nav className="eb-bottom-nav">{tabs.map((tab) => <NavLink key={tab.to} to={tab.to} className={({ isActive }) => `eb-bottom-nav-item ${isActive ? 'active' : ''}`}>{tab.label}</NavLink>)}</nav>
    </div>
  );
}
