import { NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { EmployeeRole, useAuth } from '../shared/auth/AuthContext';
import { Button, LanguageSwitch, StatusLabel } from '../shared/components';

const MENU: Array<{ to: string; labelKey: string; roles: EmployeeRole[] }> = [
  { to: '/backoffice/kyc', labelKey: 'backoffice.kycReview', roles: ['COMPLIANCE', 'ADMIN'] },
  { to: '/backoffice/customers', labelKey: 'backoffice.customers', roles: ['COMPLIANCE', 'SUPPORT', 'ADMIN'] },
  { to: '/backoffice/accounts', labelKey: 'backoffice.accounts', roles: ['SUPPORT', 'ADMIN'] },
  { to: '/backoffice/aml', labelKey: 'backoffice.amlQueue', roles: ['COMPLIANCE', 'ADMIN'] },
  { to: '/backoffice/loans', labelKey: 'backoffice.loanReview', roles: ['LOAN_OFFICER', 'ADMIN'] },
  { to: '/backoffice/ledger', labelKey: 'backoffice.generalLedger', roles: ['ACCOUNTANT', 'ADMIN'] },
  { to: '/backoffice/audit', labelKey: 'backoffice.auditLog', roles: ['COMPLIANCE', 'SUPPORT', 'LOAN_OFFICER', 'ACCOUNTANT', 'ADMIN'] },
];

export function BackofficeLayout() {
  const { t } = useTranslation();
  const { session, logout } = useAuth();
  const nav = useNavigate();
  const role = (session?.role || 'SUPPORT') as EmployeeRole;
  return (
    <div className="eb-bo-shell">
      <aside className="eb-bo-sidebar">
        <div>
          <strong>{t('backoffice.consoleTitle')}</strong>
          <div style={{ margin: '.5rem 0 .75rem' }}><StatusLabel status={role} /></div>
          <LanguageSwitch />
          <nav className="eb-bo-nav-list">
            {MENU.filter((m) => m.roles.includes(role)).map((m) => (
              <NavLink key={m.to} to={m.to} className={({ isActive }) => `eb-bo-nav-item ${isActive ? 'active' : ''}`}>{t(m.labelKey)}</NavLink>
            ))}
          </nav>
        </div>
        <Button variant="secondary" type="button" onClick={async () => { await logout(); nav('/login'); }} style={{ marginTop: '1.5rem' }}>{t('common.signOut')}</Button>
      </aside>
      <main className="eb-bo-content"><Outlet /></main>
    </div>
  );
}
