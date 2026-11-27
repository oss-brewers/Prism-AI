import { Button, Text, Title3, makeStyles, tokens } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';

import { messageOf } from '@/api/hooks';
import { useDefaultModels, useResetDefaultModel, useSetDefaultModel, useUsableModels } from '@/api/models';
import { ErrorState, ModelSelector } from '@/components';

const useStyles = makeStyles({
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '640px' },
  row: { display: 'flex', alignItems: 'flex-end', columnGap: tokens.spacingHorizontalM },
  selector: { flexGrow: 1 },
});

/** The labels of the capabilities a workspace has a default model of, in the order the API lists them. */
const capabilityLabels = {
  chat: 'defaults.chat',
  embedding: 'defaults.embedding',
  rerank: 'defaults.rerank',
  vision: 'defaults.vision',
  'speech-to-text': 'defaults.speech-to-text',
  'text-to-speech': 'defaults.text-to-speech',
  'document-ocr': 'defaults.document-ocr',
} as const;

function isKnown(capability: string): capability is keyof typeof capabilityLabels {
  return capability in capabilityLabels;
}

/** The workspace's default model of each capability (FR-MOD-008, 009): chosen and reset by owners and admins. */
export function DefaultModelsPanel({ canManage }: { readonly canManage: boolean }) {
  const { t } = useTranslation('models');
  const styles = useStyles();
  const defaults = useDefaultModels();
  const usable = useUsableModels();
  const set = useSetDefaultModel();
  const reset = useResetDefaultModel();
  return (
    <section className={styles.section} aria-labelledby="defaults">
      <Title3 as="h2" id="defaults">
        {t('defaults.title')}
      </Title3>
      <Text>{t('defaults.intro')}</Text>
      {defaults.error ? <ErrorState title={t('defaults.error')} message={messageOf(defaults.error)} /> : null}
      {set.error ? <ErrorState title={t('defaults.error')} message={messageOf(set.error)} /> : null}
      {(defaults.data ?? []).map((entry) => {
        const label = isKnown(entry.capability) ? t(capabilityLabels[entry.capability]) : entry.capability;
        return (
          <div key={entry.capability} className={styles.row}>
            <div className={styles.selector}>
              <ModelSelector
                label={label}
                capability={entry.capability}
                models={usable.data ?? []}
                value={entry.model}
                defaultModel={entry.model}
                disabled={!canManage || set.isPending}
                onChange={(model) => {
                  set.mutate({ capability: entry.capability, model });
                }}
              />
            </div>
            {canManage && entry.model ? (
              <Button
                disabled={reset.isPending}
                onClick={() => {
                  reset.mutate(entry.capability);
                }}
              >
                {t('defaults.reset', { capability: label })}
              </Button>
            ) : null}
          </div>
        );
      })}
    </section>
  );
}
