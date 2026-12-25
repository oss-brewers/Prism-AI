// Sign-in (design 12, section 6.1). T13.3 builds the form, the passkey and the identity providers; until then the page says where the
// person is and, in development, that the development credential signs them in.
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Card, makeStyles, Text, Title3, tokens } from '@/ui/primitives';

const useStyles = makeStyles({
  root: { display: 'grid', placeItems: 'center', minHeight: '100dvh', padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground2 },
  card: { maxWidth: '420px', width: '100%', display: 'grid', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXXL },
  mark: { width: '40px', height: '40px' },
});

export default function SignInPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <main className={styles.root}>
      <Card className={styles.card}>
        <img src="/prism.svg" alt="" className={styles.mark} />
        <Title3 as="h1">{t('signIn.title')}</Title3>
        <Text>{t('signIn.intro')}</Text>
        <Link to="/">{t('signIn.continue')}</Link>
      </Card>
    </main>
  );
}
