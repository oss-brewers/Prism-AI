import { Button, Dropdown, Field, Option, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';

import { useSessionStore } from '@/api/client';
import { dataSourceCommands, useDataSources, useDatasetLinks } from '@/api/dataSources';
import { messageOf } from '@/api/hooks';

const useStyles = makeStyles({
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
});

/** The data sources of a dataset, on its settings page (FR-DS-015): those linked, and an existing source linked to it. */
export function DatasetDataSourcesSection({ datasetId }: { readonly datasetId: string }) {
  const styles = useStyles();
  const { t } = useTranslation('settings');
  const workspace = useSessionStore((state) => state.workspace);
  const queryClient = useQueryClient();
  const links = useDatasetLinks(datasetId);
  const sources = useDataSources();
  const [chosen, setChosen] = useState<string | undefined>();
  const [error, setError] = useState<string | undefined>();

  return (
    <section className={styles.panel} aria-label={t('dataSources.ofDataset')}>
      <Title3 as="h2">{t('dataSources.ofDataset')}</Title3>
      {links.data?.length === 0 ? <Text>{t('dataSources.noneLinked')}</Text> : null}
      <ul className={styles.list}>
        {links.data?.map((item) => (
          <li key={item.id} className={styles.row}>
            <RouterLink to={`/data-sources/${item.dataSource}`}>{item.dataSourceName ?? item.dataSource}</RouterLink>
            <Text>{t('dataSources.schedule', { schedule: item.schedule, timeZone: item.timeZone ?? 'UTC' })}</Text>
          </li>
        ))}
      </ul>
      <div className={styles.row}>
        <Field label={t('dataSources.source')}>
          <Dropdown
            value={sources.data?.find((item) => item.id === chosen)?.name ?? ''}
            selectedOptions={chosen ? [chosen] : []}
            onOptionSelect={(_, data) => {
              setChosen(data.optionValue);
            }}
          >
            {sources.data?.map((item) => (
              <Option key={item.id} value={item.id}>
                {item.name}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Button
          disabled={!chosen}
          onClick={() => {
            setError(undefined);
            void dataSourceCommands
              .linkDataset(datasetId, chosen ?? '', undefined)
              .then(() => queryClient.invalidateQueries({ queryKey: ['data-sources', workspace ?? 'personal'] }))
              .catch((failure: unknown) => {
                setError(messageOf(failure));
              });
          }}
        >
          {t('dataSources.link')}
        </Button>
      </div>
      {error ? <Text role="alert">{error}</Text> : null}
    </section>
  );
}
