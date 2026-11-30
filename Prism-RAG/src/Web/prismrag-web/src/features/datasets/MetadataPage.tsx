import {
  Badge,
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';

import { useMetadata, useMetadataField, useUpdateMetadata, type MetadataField } from '@/api/chunks';
import { count, useDocuments } from '@/api/datasets';
import { messageOf } from '@/api/hooks';
import { ConfirmDialog, DataGrid, EmptyState, ErrorState } from '@/components';

import { DatasetNavigation } from './DatasetPages';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  documents: { display: 'flex', flexDirection: 'column', maxHeight: '240px', overflowY: 'auto' },
});

const types = ['text', 'number', 'date', 'boolean', 'list'] as const;

/** A value as typed: JSON where it reads as JSON (a number, true, a list in brackets), text otherwise. */
export function valueOf(text: string): unknown {
  const trimmed = text.trim();
  try {
    return JSON.parse(trimmed) as unknown;
  } catch {
    return trimmed;
  }
}

/**
 * A dataset's metadata (FR-DS-011, 012): every field, configured or held by a document, with its type, the documents
 * that have it and its most frequent values; fields added, renamed and deleted; and a value set on, or a field taken
 * from, the documents chosen, which their chunks' filters follow.
 */
export function MetadataPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const { datasetId = '' } = useParams();
  const metadata = useMetadata(datasetId);
  const documents = useDocuments(datasetId);
  const fields = useMetadataField(datasetId);
  const update = useUpdateMetadata(datasetId);
  const [newName, setNewName] = useState('');
  const [newType, setNewType] = useState<(typeof types)[number]>('text');
  const [renaming, setRenaming] = useState<{ field: string; name: string }>();
  const [deleting, setDeleting] = useState<string>();
  const [chosen, setChosen] = useState<readonly string[]>([]);
  const [key, setKey] = useState('');
  const [value, setValue] = useState('');

  const apply = (remove: boolean) => {
    update.mutate(
      remove
        ? { documentIds: [...chosen], remove: [key] }
        : { documentIds: [...chosen], set: { [key]: valueOf(value) } as never },
      {
        onSuccess: () => {
          setValue('');
        },
      },
    );
  };

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('metadata.title')}</Title2>
      <DatasetNavigation dataset={datasetId} />
      {metadata.isPending ? <Spinner label={t('loading')} /> : null}
      {metadata.error ? <ErrorState title={t('metadata.failed')} message={messageOf(metadata.error)} /> : null}
      {metadata.data?.fields.length === 0 ? <EmptyState title={t('metadata.empty')} /> : null}
      {metadata.data && metadata.data.fields.length > 0 ? (
        <DataGrid<MetadataField>
          label={t('metadata.fields')}
          items={metadata.data.fields}
          rowKey={(field) => field.name}
          columns={[
            { key: 'name', header: t('metadata.name'), render: (field) => field.name },
            {
              key: 'type',
              header: t('metadata.type'),
              render: (field) => t(`metadata.types.${field.type}`, { defaultValue: field.type }),
            },
            {
              key: 'configured',
              header: t('metadata.generated'),
              render: (field) => (field.configured ? <Badge>{t('metadata.configured')}</Badge> : ''),
            },
            { key: 'documents', header: t('metadata.documents'), render: (field) => count(field.documents) },
            {
              key: 'values',
              header: t('metadata.values'),
              render: (field) => field.values.map((item) => `${item.value} (${String(count(item.count))})`).join(', '),
            },
            {
              key: 'actions',
              header: t('metadata.actions'),
              render: (field) => (
                <div className={styles.row}>
                  <Button
                    onClick={() => {
                      setRenaming({ field: field.name, name: field.name });
                    }}
                  >
                    {t('metadata.rename')}
                  </Button>
                  <Button
                    onClick={() => {
                      setDeleting(field.name);
                    }}
                  >
                    {t('metadata.delete')}
                  </Button>
                </div>
              ),
            },
          ]}
        />
      ) : null}
      {fields.error ? <Text role="alert">{messageOf(fields.error)}</Text> : null}
      {renaming ? (
        <form
          className={styles.row}
          aria-label={t('metadata.renameOf', { name: renaming.field })}
          onSubmit={(event) => {
            event.preventDefault();
            fields.mutate(
              { kind: 'update', name: renaming.field, update: { name: renaming.name } },
              {
                onSuccess: () => {
                  setRenaming(undefined);
                },
              },
            );
          }}
        >
          <Field label={t('metadata.newName')}>
            <Input
              value={renaming.name}
              onChange={(_, data) => {
                setRenaming({ ...renaming, name: data.value });
              }}
            />
          </Field>
          <Button type="submit" appearance="primary">
            {t('metadata.rename')}
          </Button>
          <Button
            onClick={() => {
              setRenaming(undefined);
            }}
          >
            {t('metadata.cancel')}
          </Button>
        </form>
      ) : null}
      <section aria-label={t('metadata.add')}>
        <Title3 as="h2">{t('metadata.add')}</Title3>
        <form
          className={styles.row}
          onSubmit={(event) => {
            event.preventDefault();
            fields.mutate(
              { kind: 'add', field: { name: newName.trim(), type: newType } },
              {
                onSuccess: () => {
                  setNewName('');
                },
              },
            );
          }}
        >
          <Field label={t('metadata.name')}>
            <Input
              value={newName}
              onChange={(_, data) => {
                setNewName(data.value);
              }}
            />
          </Field>
          <Field label={t('metadata.type')}>
            <Dropdown
              value={t(`metadata.types.${newType}`)}
              selectedOptions={[newType]}
              onOptionSelect={(_, data) => {
                setNewType(types.find((type) => type === data.optionValue) ?? 'text');
              }}
            >
              {types.map((type) => (
                <Option key={type} value={type}>
                  {t(`metadata.types.${type}`)}
                </Option>
              ))}
            </Dropdown>
          </Field>
          <Button type="submit" appearance="primary" disabled={newName.trim().length === 0}>
            {t('metadata.addButton')}
          </Button>
        </form>
      </section>
      <section aria-label={t('metadata.bulk')}>
        <Title3 as="h2">{t('metadata.bulk')}</Title3>
        <div className={styles.documents} role="group" aria-label={t('metadata.chooseDocuments')}>
          {(documents.data ?? []).map((document) => (
            <Checkbox
              key={document.id}
              label={document.name}
              checked={chosen.includes(document.id)}
              onChange={(_, data) => {
                setChosen((list) =>
                  data.checked === true ? [...list, document.id] : list.filter((id) => id !== document.id),
                );
              }}
            />
          ))}
        </div>
        <div className={styles.row}>
          <Field label={t('metadata.field')}>
            <Input
              value={key}
              onChange={(_, data) => {
                setKey(data.value);
              }}
            />
          </Field>
          <Field label={t('metadata.value')} hint={t('metadata.valueHint')}>
            <Input
              value={value}
              onChange={(_, data) => {
                setValue(data.value);
              }}
            />
          </Field>
          <Button
            appearance="primary"
            disabled={chosen.length === 0 || key.trim().length === 0}
            onClick={() => {
              apply(false);
            }}
          >
            {t('metadata.set')}
          </Button>
          <Button
            disabled={chosen.length === 0 || key.trim().length === 0}
            onClick={() => {
              apply(true);
            }}
          >
            {t('metadata.remove')}
          </Button>
        </div>
        {update.isSuccess ? <Text>{t('metadata.updated', { count: count(update.data?.affected) })}</Text> : null}
        {update.error ? <Text role="alert">{messageOf(update.error)}</Text> : null}
      </section>
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('metadata.deleteTitle')}
        message={t('metadata.deleteMessage', { name: deleting ?? '' })}
        confirmLabel={t('metadata.delete')}
        onConfirm={() => {
          if (deleting) fields.mutate({ kind: 'delete', name: deleting });
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
    </main>
  );
}
