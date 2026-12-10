import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function CrmProfilePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('more.profile')} folderPath="frontend/src/modules/crm/" backTo="/app/more" />; }
export function CrmCustomersBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.customers')} folderPath="frontend/src/modules/crm/" />; }
