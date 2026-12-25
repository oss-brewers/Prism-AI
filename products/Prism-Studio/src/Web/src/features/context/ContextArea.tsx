// The context area (design 12, section 6.10). T13.12 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { DatabaseMultipleRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function ContextArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.context.title')}>
      <EmptyState icon={DatabaseMultipleRegular} title={t('area.context.firstUse')} body={t('area.context.intro')} />
    </Page>
  );
}
