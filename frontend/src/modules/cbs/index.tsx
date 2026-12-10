import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function CbsHomePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('nav.home')} folderPath="frontend/src/modules/cbs/" />; }
export function CbsPaymentsPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('nav.payments')} folderPath="frontend/src/modules/cbs/" />; }
export function CbsApprovalsPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('more.approvals')} folderPath="frontend/src/modules/cbs/" backTo="/app/more" />; }
export function CbsMandatesPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('more.mandates')} folderPath="frontend/src/modules/cbs/" backTo="/app/more" />; }
export function CbsBeneficiariesPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('more.beneficiaries')} folderPath="frontend/src/modules/cbs/" backTo="/app/more" />; }
export function CbsAccountsBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.accounts')} folderPath="frontend/src/modules/cbs/" />; }
