import { useTranslation } from 'react-i18next';
import { PageHeader } from '../shared/components';
export function ModulePlaceholder({ title, folderPath, backTo }: { title: string; folderPath: string; backTo?: string }) {
  const { t } = useTranslation();
  return <div><PageHeader title={title} backTo={backTo} /><div className="eb-banner-info"><strong>{t('modules.placeholderTitle')}</strong><p style={{ marginBottom: 0 }}>{t('modules.placeholderBody')} <code>{folderPath}</code></p></div></div>;
}
