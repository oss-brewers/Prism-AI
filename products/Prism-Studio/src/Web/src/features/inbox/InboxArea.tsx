// The inbox area (design 12, section 6.7). T13.8 builds its screens; until then the area introduces itself, as a first use does
// (design 12, section 7).
import { MailInboxRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Page } from '@/ui/Page';
import { EmptyState } from '@/ui/States';

export default function InboxArea() {
  const { t } = useTranslation();
  return (
    <Page title={t('area.inbox.title')}>
      <EmptyState icon={MailInboxRegular} title={t('area.inbox.firstUse')} body={t('area.inbox.intro')} />
    </Page>
  );
}
