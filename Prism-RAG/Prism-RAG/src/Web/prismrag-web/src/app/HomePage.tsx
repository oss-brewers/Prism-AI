import { Body1, Title1, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { useSession } from '@/api/hooks';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalXXL,
  },
});

/** The first page after signing in. */
export function HomePage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const session = useSession();

  return (
    <main className={styles.page}>
      <Title1 as="h1">{t('home.title', { name: session.data?.displayName ?? '' })}</Title1>
      <Body1>{t('home.intro')}</Body1>
    </main>
  );
}
