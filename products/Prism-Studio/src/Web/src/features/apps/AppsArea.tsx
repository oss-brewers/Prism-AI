// The apps area (design 12, section 6.5 and 6.6). T13.7 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { AppsRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function AppsArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.apps.title')}>
      <EmptyState icon={AppsRegular} title={t('area.apps.firstUse')} body={t('area.apps.intro')} />
    </Page>
  );
}
