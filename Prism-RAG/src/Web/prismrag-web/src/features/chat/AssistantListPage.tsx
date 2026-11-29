import {
  Button,
  Card,
  CardFooter,
  CardHeader,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Spinner,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';

import {
  useAssistants,
  useCreateAssistant,
  useDeleteAssistant,
  useDuplicateAssistant,
  type Assistant,
} from '@/api/assistants';
import { fieldErrors, messageOf } from '@/api/hooks';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';

import { AssistantAvatar } from './AssistantAvatar';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  cards: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(260px, 1fr))',
    gap: tokens.spacingHorizontalL,
  },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM },
  error: { color: tokens.colorPaletteRedForeground1 },
});

/** The assistants of the caller as cards (FR-CHAT-001): chat, settings, duplicate and delete, and the dialog that creates one. */
export function AssistantListPage() {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const assistants = useAssistants();
  const [creating, setCreating] = useState(false);
  const [deleting, setDeleting] = useState<Assistant | undefined>(undefined);
  const remove = useDeleteAssistant();
  const duplicate = useDuplicateAssistant();

  return (
    <main className={styles.page}>
      <div className={styles.row}>
        <Title2 as="h1">{t('list.title')}</Title2>
        <Button
          appearance="primary"
          onClick={() => {
            setCreating(true);
          }}
        >
          {t('list.create')}
        </Button>
      </div>
      {assistants.isPending ? <Spinner label={t('loading')} /> : null}
      {assistants.error ? <ErrorState title={t('list.failed')} message={messageOf(assistants.error)} /> : null}
      {assistants.data?.length === 0 ? <EmptyState title={t('list.empty')} /> : null}
      {duplicate.error ? <Text className={styles.error}>{messageOf(duplicate.error)}</Text> : null}
      <div className={styles.cards}>
        {assistants.data?.map((assistant) => (
          <Card key={assistant.id} aria-label={assistant.name}>
            <CardHeader
              image={<AssistantAvatar assistant={assistant} size={40} />}
              header={
                <Link to={`/chat/${assistant.id}`}>
                  <Title3 as="h2">{assistant.name}</Title3>
                </Link>
              }
              description={
                <Text size={200}>
                  {assistant.datasets.length === 0
                    ? t('list.noDatasets')
                    : t('list.datasets', { count: assistant.datasets.length })}
                </Text>
              }
            />
            {assistant.description ? <Text>{assistant.description}</Text> : null}
            <CardFooter>
              <Link to={`/chat/${assistant.id}/settings`}>{t('list.settings')}</Link>
              <Button
                size="small"
                disabled={duplicate.isPending}
                onClick={() => {
                  duplicate.mutate(assistant.id);
                }}
              >
                {t('list.duplicate')}
              </Button>
              <Button
                size="small"
                onClick={() => {
                  setDeleting(assistant);
                }}
              >
                {t('list.delete')}
              </Button>
            </CardFooter>
          </Card>
        ))}
      </div>
      <CreateAssistantDialog
        open={creating}
        onClose={() => {
          setCreating(false);
        }}
      />
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('list.deleteTitle', { name: deleting?.name ?? '' })}
        message={t('list.deleteBody')}
        confirmLabel={t('list.delete')}
        busy={remove.isPending}
        onCancel={() => {
          setDeleting(undefined);
        }}
        onConfirm={() => {
          if (deleting) {
            remove.mutate(deleting.id, {
              onSettled: () => {
                setDeleting(undefined);
              },
            });
          }
        }}
      />
    </main>
  );
}

/** Creates an assistant by its name, with every other setting at its default, and opens its settings. */
function CreateAssistantDialog({ open, onClose }: { readonly open: boolean; readonly onClose: () => void }) {
  const { t } = useTranslation('chat');
  const styles = useStyles();
  const navigate = useNavigate();
  const create = useCreateAssistant();
  const [name, setName] = useState('');
  const errors = fieldErrors(create.error);
  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    create.mutate(
      { name },
      {
        onSuccess: (created) => {
          onClose();
          setName('');
          if (created) void navigate(`/chat/${created.id}/settings`);
        },
      },
    );
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(_, data) => {
        if (!data.open) onClose();
      }}
    >
      <DialogSurface>
        <form onSubmit={submit}>
          <DialogBody>
            <DialogTitle>{t('create.title')}</DialogTitle>
            <DialogContent className={styles.form}>
              <Field label={t('create.name')} required {...(errors.name ? { validationMessage: errors.name } : {})}>
                <Input
                  value={name}
                  onChange={(_, data) => {
                    setName(data.value);
                  }}
                />
              </Field>
              {create.error && Object.keys(errors).length === 0 ? (
                <Text className={styles.error}>{messageOf(create.error)}</Text>
              ) : null}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={onClose}>
                {t('chat.cancelEdit')}
              </Button>
              <Button appearance="primary" type="submit" disabled={create.isPending || name.trim().length === 0}>
                {t('create.submit')}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
      </DialogSurface>
    </Dialog>
  );
}
