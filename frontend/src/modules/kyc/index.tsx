import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function KycCustomerPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('more.kyc')} folderPath="frontend/src/modules/kyc/" backTo="/app/more" />; }
export function KycBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.kycReview')} folderPath="frontend/src/modules/kyc/" />; }
