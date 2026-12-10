import { useTranslation } from 'react-i18next';
import { ModulePlaceholder } from '../placeholders';
export function CardsCustomerPage() { const { t } = useTranslation(); return <ModulePlaceholder title={t('nav.cards')} folderPath="frontend/src/modules/cards/" />; }
