import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function AmlQueueBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.amlQueue')} folderPath="frontend/src/modules/aml/" />; }
export function AuditLogBackofficePage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('backoffice.auditLog')} folderPath="frontend/src/modules/aml/" />; }
