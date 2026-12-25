// The settings area (design 12, section 6.12). T13.10 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { SettingsRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function SettingsArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.settings.title')}>
      <EmptyState icon={SettingsRegular} title={t('area.settings.firstUse')} body={t('area.settings.intro')} />
    </Page>
  );
}
