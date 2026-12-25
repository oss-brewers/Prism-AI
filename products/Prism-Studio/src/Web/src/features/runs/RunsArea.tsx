// The runs area (design 12, section 6.8). T13.8 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { HistoryRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function RunsArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.runs.title')}>
      <EmptyState icon={HistoryRegular} title={t('area.runs.firstUse')} body={t('area.runs.intro')} />
    </Page>
  );
}
