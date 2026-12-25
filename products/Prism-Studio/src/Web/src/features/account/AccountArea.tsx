// The account area (design 12, section 6.14). T13.3 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { PersonRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function AccountArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.account.title')}>
      <EmptyState icon={PersonRegular} title={t('area.account.firstUse')} body={t('area.account.intro')} />
    </Page>
  );
}
