// The home area (design 12, section 6.2). T13.4 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { HomeRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function HomeArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.home.title')}>
      <EmptyState icon={HomeRegular} title={t('area.home.firstUse')} body={t('area.home.intro')} />
    </Page>
  );
}
