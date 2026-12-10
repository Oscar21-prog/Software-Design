import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { BackofficeLayout } from './layouts/BackofficeLayout';
import { CustomerLayout } from './layouts/CustomerLayout';
import { AccountingConsolePage } from './modules/accounting';
import { AmlQueueBackofficePage, AuditLogBackofficePage } from './modules/aml';
import { CardsCustomerPage } from './modules/cards';
import { CbsAccountsBackofficePage, CbsApprovalsPage, CbsBeneficiariesPage, CbsHomePage, CbsMandatesPage, CbsPaymentsPage } from './modules/cbs';
import { CrmCustomersBackofficePage, CrmProfilePage } from './modules/crm';
import { KycBackofficePage, KycCustomerPage } from './modules/kyc';
import { LoansBackofficePage, LoansCustomerPage } from './modules/loans';
import { NotificationSettingsPage } from './modules/notification';
import { LoginPage } from './pages/LoginPage';
import { RegisterPage } from './pages/RegisterPage';
import { MoreMenuPage } from './pages/MoreMenuPage';
import { AuthProvider, EmployeeRole, RequireArea, useAuth } from './shared/auth/AuthContext';

function BackofficeLanding() {
  const { session } = useAuth();
  const role = (session?.role || 'SUPPORT') as EmployeeRole;
  const map: Record<EmployeeRole, string> = { COMPLIANCE: '/backoffice/kyc', SUPPORT: '/backoffice/customers', LOAN_OFFICER: '/backoffice/loans', ACCOUNTANT: '/backoffice/ledger', ADMIN: '/backoffice/kyc' };
  return <Navigate to={map[role] || '/backoffice/customers'} replace />;
}

export function App() {
  return (
    <AuthProvider>
      <BrowserRouter>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route path="/register" element={<RegisterPage />} />
          <Route path="/app" element={<RequireArea area="app"><CustomerLayout /></RequireArea>}>
            <Route index element={<Navigate to="/app/home" replace />} />
            <Route path="home" element={<CbsHomePage />} />
            <Route path="payments" element={<CbsPaymentsPage />} />
            <Route path="cards" element={<CardsCustomerPage />} />
            <Route path="loans" element={<LoansCustomerPage />} />
            <Route path="more" element={<MoreMenuPage />} />
            <Route path="more/profile" element={<CrmProfilePage />} />
            <Route path="more/notifications" element={<NotificationSettingsPage />} />
            <Route path="more/approvals" element={<CbsApprovalsPage />} />
            <Route path="more/mandates" element={<CbsMandatesPage />} />
            <Route path="more/beneficiaries" element={<CbsBeneficiariesPage />} />
            <Route path="more/kyc" element={<KycCustomerPage />} />
          </Route>
          <Route path="/backoffice" element={<RequireArea area="backoffice"><BackofficeLayout /></RequireArea>}>
            <Route index element={<BackofficeLanding />} />
            <Route path="kyc" element={<KycBackofficePage />} />
            <Route path="customers" element={<CrmCustomersBackofficePage />} />
            <Route path="accounts" element={<CbsAccountsBackofficePage />} />
            <Route path="aml" element={<AmlQueueBackofficePage />} />
            <Route path="loans" element={<LoansBackofficePage />} />
            <Route path="ledger" element={<AccountingConsolePage />} />
            <Route path="audit" element={<AuditLogBackofficePage />} />
          </Route>
          <Route path="*" element={<Navigate to="/login" replace />} />
        </Routes>
      </BrowserRouter>
    </AuthProvider>
  );
}
export default App;
