// The catalogue area (design 12, section 6.9). T13.9 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { BookRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function CatalogueArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.catalogue.title')}>
      <EmptyState icon={BookRegular} title={t('area.catalogue.firstUse')} body={t('area.catalogue.intro')} />
    </Page>
  );
}
