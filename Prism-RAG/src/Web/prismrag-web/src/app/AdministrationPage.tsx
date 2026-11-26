import { Title2, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { api } from '@/api/client';
import { messageOf, useApiQuery } from '@/api/hooks';
import { DataGrid, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
});

/** The platform's runtime settings, for platform administrators (FR-ADM-003); the full administration arrives in Phase 9. */
export function AdministrationPage() {
  const { t } = useTranslation('common');
  const styles = useStyles();
  const settings = useApiQuery(['admin', 'settings'], async () => (await api.GET('/api/v1/admin/settings')).data ?? []);

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('nav.administration')}</Title2>
      {settings.error ? <ErrorState title={t('error.title')} message={messageOf(settings.error)} /> : null}
      <DataGrid
        label={t('nav.administration')}
        items={settings.data ?? []}
        rowKey={(setting) => setting.name}
        columns={[
          { key: 'name', header: 'Setting', render: (setting) => setting.name },
          { key: 'value', header: 'Value', render: (setting) => setting.value ?? setting.default },
        ]}
      />
    </main>
  );
}
