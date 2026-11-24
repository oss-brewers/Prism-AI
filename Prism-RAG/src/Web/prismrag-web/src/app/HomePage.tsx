import { Body1, Title1, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalXXL,
  },
});

/** Placeholder for the home page. The application shell and the first real pages arrive with WP-1.12. */
export function HomePage() {
  const { t } = useTranslation();
  const styles = useStyles();

  return (
    <main className={styles.page}>
      <Title1 as="h1">{t('app.name')}</Title1>
      <Body1>{t('home.placeholder')}</Body1>
    </main>
  );
}
