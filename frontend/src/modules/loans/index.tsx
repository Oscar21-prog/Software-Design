import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function LoansCustomerPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('nav.loans')} folderPath="frontend/src/modules/loans/" />; }
export function LoansBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.loanReview')} folderPath="frontend/src/modules/loans/" />; }
