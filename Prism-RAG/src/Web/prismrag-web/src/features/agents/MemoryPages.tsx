import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Spinner,
  Tab,
  TabList,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink, useParams } from 'react-router';

import { messageOf } from '@/api/hooks';
import {
  extractedTypes,
  memoryTypes,
  useDeleteMemory,
  useDeleteMemoryItem,
  useMemories,
  useMemory,
  useMemoryItemSource,
  useMemoryItems,
  useMemoryMessages,
  useSaveMemory,
  useSearchMemory,
  useUpdateMemoryItem,
  type Memory,
  type MemoryItem,
} from '@/api/memories';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  form: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalM, maxWidth: '48rem' },
  box: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  content: { whiteSpace: 'pre-wrap', wordBreak: 'break-word' },
});

const mebibyte = 1024 * 1024;

/** A size in bytes as MiB with one decimal. */
export function mebibytes(bytes: number | string): string {
  return `${(Number(bytes) / mebibyte).toFixed(1)} MiB`;
}

interface Draft {
  readonly name: string;
  readonly description: string;
  readonly embeddingModel: string;
  readonly chatModel: string;
  readonly types: readonly string[];
  readonly sizeLimitMiB: string;
  readonly isolation: string;
  readonly sharingScope: string;
  readonly temperature: string;
  readonly prompts: Readonly<Record<string, { readonly system: string; readonly user: string }>>;
}

/** The form's values for a memory, or for a new one; a prompt shows only when it is custom. */
export function draftOf(memory?: Memory): Draft {
  return {
    name: memory?.name ?? '',
    description: memory?.description ?? '',
    embeddingModel: memory?.embeddingModel ?? '',
    chatModel: memory?.chatModel ?? '',
    types: memory?.types ?? ['raw', 'semantic'],
    sizeLimitMiB: String(Number(memory?.sizeLimitBytes ?? 5 * mebibyte) / mebibyte),
    isolation: memory?.isolation ?? 'shared',
    sharingScope: memory?.sharingScope ?? 'private',
    temperature: String(memory?.extraction.temperature ?? 0),
    prompts: Object.fromEntries(
      Object.entries(memory?.extraction.prompts ?? {})
        .filter(([, prompt]) => prompt.custom)
        .map(([type, prompt]) => [type, { system: prompt.systemPrompt, user: prompt.userPrompt }]),
    ),
  };
}

/** The request a form's values make: the prompts of the kept types that were written, the size in bytes. */
export function requestOf(draft: Draft) {
  const prompts = Object.fromEntries(
    Object.entries(draft.prompts)
      .filter(([type, prompt]) => draft.types.includes(type) && (prompt.system.trim() || prompt.user.trim()))
      .map(([type, prompt]) => [
        type,
        { systemPrompt: prompt.system.trim() || null, userPrompt: prompt.user.trim() || null },
      ]),
  );
  return {
    name: draft.name.trim(),
    description: draft.description.trim() || null,
    embeddingModel: draft.embeddingModel.trim() || null,
    chatModel: draft.chatModel.trim() || null,
    types: [...draft.types],
    sizeLimitBytes: Math.round(Number(draft.sizeLimitMiB) * mebibyte),
    isolation: draft.isolation,
    sharingScope: draft.sharingScope,
    extraction: { temperature: Number(draft.temperature), prompts },
  };
}

/** A memory's settings (FR-MEM-001…005, FR-MEM-009); the embedding model and the types are fixed once it holds messages. */
function MemorySettingsForm({ memory, onDone }: { readonly memory?: Memory; readonly onDone: () => void }) {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const save = useSaveMemory();
  const [value, setValue] = useState(() => draftOf(memory));
  const locked = memory?.locked === true;
  const defaults = memory?.extraction.prompts ?? {};
  return (
    <section className={styles.form} aria-label={memory ? t('memory.configuration') : t('memory.new')}>
      {memory ? null : <Title3 as="h2">{t('memory.new')}</Title3>}
      {locked ? (
        <MessageBar intent="info">
          <MessageBarBody>{t('memory.locked')}</MessageBarBody>
        </MessageBar>
      ) : null}
      <Field label={t('memory.name')} required>
        <Input
          value={value.name}
          onChange={(_, data) => {
            setValue({ ...value, name: data.value });
          }}
        />
      </Field>
      <Field label={t('memory.description')}>
        <Textarea
          value={value.description}
          onChange={(_, data) => {
            setValue({ ...value, description: data.value });
          }}
        />
      </Field>
      <Field label={t('memory.embeddingModel')} hint={t('memory.embeddingHint')}>
        <Input
          value={value.embeddingModel}
          disabled={locked}
          onChange={(_, data) => {
            setValue({ ...value, embeddingModel: data.value });
          }}
        />
      </Field>
      <Field label={t('memory.chatModel')} hint={t('memory.chatHint')}>
        <Input
          value={value.chatModel}
          onChange={(_, data) => {
            setValue({ ...value, chatModel: data.value });
          }}
        />
      </Field>
      <fieldset className={styles.box}>
        <legend>{t('memory.types')}</legend>
        {memoryTypes.map((type) => (
          <Checkbox
            key={type}
            label={`${t(`memory.typeNames.${type}`)}: ${t(`memory.typeHints.${type}`)}`}
            checked={value.types.includes(type)}
            disabled={locked || type === 'raw'}
            onChange={(_, data) => {
              const types =
                data.checked === true ? [...value.types, type] : value.types.filter((kept) => kept !== type);
              setValue({ ...value, types: memoryTypes.filter((kept) => types.includes(kept)) });
            }}
          />
        ))}
      </fieldset>
      <div className={styles.row}>
        <Field label={t('memory.sizeLimit')} hint={t('memory.sizeHint')}>
          <Input
            type="number"
            value={value.sizeLimitMiB}
            onChange={(_, data) => {
              setValue({ ...value, sizeLimitMiB: data.value });
            }}
          />
        </Field>
        <Field label={t('memory.temperature')} hint={t('memory.temperatureHint')}>
          <Input
            type="number"
            value={value.temperature}
            onChange={(_, data) => {
              setValue({ ...value, temperature: data.value });
            }}
          />
        </Field>
      </div>
      <div className={styles.row}>
        <Field label={t('memory.isolation')}>
          <Dropdown
            value={t(`memory.isolations.${value.isolation}`, { defaultValue: value.isolation })}
            selectedOptions={[value.isolation]}
            onOptionSelect={(_, data) => {
              setValue({ ...value, isolation: data.optionValue ?? 'shared' });
            }}
          >
            <Option value="shared">{t('memory.isolations.shared')}</Option>
            <Option value="per_user">{t('memory.isolations.per_user')}</Option>
          </Dropdown>
        </Field>
        <Field label={t('memory.sharing')}>
          <Dropdown
            value={t(`memory.scopes.${value.sharingScope}`, { defaultValue: value.sharingScope })}
            selectedOptions={[value.sharingScope]}
            onOptionSelect={(_, data) => {
              setValue({ ...value, sharingScope: data.optionValue ?? 'private' });
            }}
          >
            <Option value="private">{t('memory.scopes.private')}</Option>
            <Option value="workspace">{t('memory.scopes.workspace')}</Option>
          </Dropdown>
        </Field>
      </div>
      {extractedTypes
        .filter((type) => value.types.includes(type))
        .map((type) => {
          const prompt = value.prompts[type] ?? { system: '', user: '' };
          const typeName = t(`memory.typeNames.${type}`);
          return (
            <fieldset key={type} className={styles.box}>
              <legend>{t('memory.prompts', { type: typeName })}</legend>
              <Field label={t('memory.systemPrompt')} hint={t('memory.promptHint')}>
                <Textarea
                  value={prompt.system}
                  placeholder={defaults[type]?.systemPrompt ?? ''}
                  onChange={(_, data) => {
                    setValue({ ...value, prompts: { ...value.prompts, [type]: { ...prompt, system: data.value } } });
                  }}
                />
              </Field>
              <Field label={t('memory.userPrompt')}>
                <Textarea
                  value={prompt.user}
                  placeholder={defaults[type]?.userPrompt ?? ''}
                  onChange={(_, data) => {
                    setValue({ ...value, prompts: { ...value.prompts, [type]: { ...prompt, user: data.value } } });
                  }}
                />
              </Field>
            </fieldset>
          );
        })}
      <div className={styles.row}>
        <Button
          appearance="primary"
          disabled={save.isPending || value.name.trim().length === 0}
          onClick={() => {
            save.mutate({ ...(memory ? { memory: memory.id } : {}), request: requestOf(value) }, { onSuccess: onDone });
          }}
        >
          {t('memory.save')}
        </Button>
        {memory ? null : <Button onClick={onDone}>{t('memory.cancel')}</Button>}
      </div>
      {save.isError ? <ErrorState title={t('memory.saveFailed')} message={messageOf(save.error)} /> : null}
    </section>
  );
}

/**
 * The memories (FR-MEM-001): each with its types, how full it is, its messages and items, and its sharing; a memory
 * created or deleted. A memory's own page shows its messages, its items and its settings.
 */
export function MemoryListPage() {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const memories = useMemories();
  const remove = useDeleteMemory();
  const [creating, setCreating] = useState(false);
  const [deleting, setDeleting] = useState<Memory>();
  if (memories.isPending) return <Spinner label={t('memory.loading')} />;
  if (memories.isError) return <ErrorState title={t('memory.failed')} message={messageOf(memories.error)} />;
  return (
    <div className={styles.page}>
      <Title2 as="h1">{t('memory.title')}</Title2>
      {creating ? (
        <MemorySettingsForm
          onDone={() => {
            setCreating(false);
          }}
        />
      ) : (
        <div className={styles.row}>
          <Button
            appearance="primary"
            onClick={() => {
              setCreating(true);
            }}
          >
            {t('memory.new')}
          </Button>
        </div>
      )}
      {memories.data.length === 0 ? (
        <EmptyState title={t('memory.none')} />
      ) : (
        <Table aria-label={t('memory.title')}>
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('memory.name')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.types')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.size')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.messages')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.items')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.sharing')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.actions')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {memories.data.map((memory) => (
              <TableRow key={memory.id}>
                <TableCell>
                  <RouterLink to={`/memories/${memory.id}`}>{memory.name}</RouterLink>
                </TableCell>
                <TableCell>
                  {memory.types.map((type) => t(`memory.typeNames.${type}`, { defaultValue: type })).join(', ')}
                </TableCell>
                <TableCell>
                  {t('memory.sizeOf', { used: mebibytes(memory.sizeBytes), limit: mebibytes(memory.sizeLimitBytes) })}
                </TableCell>
                <TableCell>{String(memory.messages)}</TableCell>
                <TableCell>{String(memory.items)}</TableCell>
                <TableCell>
                  {t(`memory.scopes.${memory.sharingScope}`, { defaultValue: memory.sharingScope })}
                </TableCell>
                <TableCell>
                  <Button
                    size="small"
                    aria-label={t('memory.deleteMemory', { name: memory.name })}
                    onClick={() => {
                      setDeleting(memory);
                    }}
                  >
                    {t('memory.delete')}
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('memory.deleteTitle', { name: deleting?.name ?? '' })}
        message={t('memory.deleteMessage')}
        confirmLabel={t('memory.delete')}
        busy={remove.isPending}
        onConfirm={() => {
          if (deleting) remove.mutate(deleting.id);
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
    </div>
  );
}

function MessagesTab({ memory }: { readonly memory: string }) {
  const { t } = useTranslation('agents');
  const messages = useMemoryMessages(memory);
  if (messages.isPending) return <Spinner label={t('memory.loading')} />;
  if (messages.isError) return <ErrorState title={t('memory.failed')} message={messageOf(messages.error)} />;
  if (messages.data.length === 0) return <EmptyState title={t('memory.noMessages')} />;
  return (
    <Table aria-label={t('memory.messages')}>
      <TableHeader>
        <TableRow>
          <TableHeaderCell>{t('memory.role')}</TableHeaderCell>
          <TableHeaderCell>{t('memory.content')}</TableHeaderCell>
          <TableHeaderCell>{t('memory.endUser')}</TableHeaderCell>
          <TableHeaderCell>{t('memory.session')}</TableHeaderCell>
          <TableHeaderCell>{t('memory.at')}</TableHeaderCell>
          <TableHeaderCell>{t('memory.extracted')}</TableHeaderCell>
        </TableRow>
      </TableHeader>
      <TableBody>
        {messages.data.map((message) => (
          <TableRow key={message.id}>
            <TableCell>{message.role}</TableCell>
            <TableCell>{message.content}</TableCell>
            <TableCell>{message.endUser ?? ''}</TableCell>
            <TableCell>{message.sessionId ?? ''}</TableCell>
            <TableCell>{new Date(message.at).toLocaleString()}</TableCell>
            <TableCell>
              {message.extractedAt ? new Date(message.extractedAt).toLocaleString() : t('memory.waiting')}
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}

function ItemRow({
  memory,
  item,
  onSource,
}: {
  readonly memory: string;
  readonly item: MemoryItem;
  readonly onSource: () => void;
}) {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const update = useUpdateMemoryItem(memory);
  const remove = useDeleteMemoryItem(memory);
  const [editing, setEditing] = useState<string>();
  return (
    <TableRow>
      <TableCell>{t(`memory.typeNames.${item.type}`, { defaultValue: item.type })}</TableCell>
      <TableCell>
        {editing === undefined ? (
          <Text className={styles.content}>{item.content}</Text>
        ) : (
          <div className={styles.row}>
            <Textarea
              aria-label={t('memory.content')}
              value={editing}
              onChange={(_, data) => {
                setEditing(data.value);
              }}
            />
            <Button
              size="small"
              appearance="primary"
              disabled={update.isPending || editing.trim().length === 0}
              onClick={() => {
                update.mutate(
                  { item: item.id, content: editing },
                  {
                    onSuccess: () => {
                      setEditing(undefined);
                    },
                  },
                );
              }}
            >
              {t('memory.save')}
            </Button>
            <Button
              size="small"
              onClick={() => {
                setEditing(undefined);
              }}
            >
              {t('memory.cancel')}
            </Button>
          </div>
        )}
        {update.isError || remove.isError ? (
          <ErrorState title={t('memory.itemFailed')} message={messageOf(update.error ?? remove.error)} />
        ) : null}
      </TableCell>
      <TableCell>{item.endUser ?? ''}</TableCell>
      <TableCell>{new Date(item.at).toLocaleString()}</TableCell>
      <TableCell>
        <Button
          size="small"
          onClick={() => {
            setEditing(item.content);
          }}
        >
          {t('memory.editItem')}
        </Button>
        <Button
          size="small"
          disabled={update.isPending}
          onClick={() => {
            update.mutate({ item: item.id, forgotten: !item.forgotten });
          }}
        >
          {item.forgotten ? t('memory.recall') : t('memory.forget')}
        </Button>
        <Button size="small" onClick={onSource}>
          {t('memory.source')}
        </Button>
        <Button
          size="small"
          aria-label={t('memory.deleteItem')}
          disabled={remove.isPending}
          onClick={() => {
            remove.mutate(item.id);
          }}
        >
          {t('memory.delete')}
        </Button>
      </TableCell>
    </TableRow>
  );
}

function SourcePanel({
  memory,
  item,
  onClose,
}: {
  readonly memory: string;
  readonly item: string;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const source = useMemoryItemSource(memory, item);
  return (
    <section className={styles.box} aria-label={t('memory.sourceTitle')}>
      <Title3 as="h2">{t('memory.sourceTitle')}</Title3>
      {source.isPending ? <Spinner label={t('memory.loading')} /> : null}
      {source.isError ? <ErrorState title={t('memory.failed')} message={messageOf(source.error)} /> : null}
      {source.data ? (
        <>
          {source.data.messages.map((message) => (
            <Text key={message.id} className={styles.content}>
              {`${message.role}: ${message.content}`}
            </Text>
          ))}
          {Number(source.data.missing) > 0 ? (
            <Text>{t('memory.sourceMissing', { count: Number(source.data.missing) })}</Text>
          ) : null}
        </>
      ) : null}
      <div className={styles.row}>
        <Button onClick={onClose}>{t('memory.close')}</Button>
      </div>
    </section>
  );
}

function ItemsTab({ memory }: { readonly memory: Memory }) {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const [type, setType] = useState('');
  const [forgotten, setForgotten] = useState(false);
  const [query, setQuery] = useState('');
  const [source, setSource] = useState<string>();
  const items = useMemoryItems(memory.id, type, forgotten);
  const search = useSearchMemory(memory.id);
  return (
    <div className={styles.form}>
      <div className={styles.row}>
        <Field label={t('memory.search')}>
          <Input
            value={query}
            onChange={(_, data) => {
              setQuery(data.value);
            }}
          />
        </Field>
        <Button
          disabled={search.isPending || query.trim().length === 0}
          onClick={() => {
            search.mutate({ query, ...(type ? { types: [type] } : {}) });
          }}
        >
          {t('memory.searchAction')}
        </Button>
      </div>
      {search.isError ? <ErrorState title={t('memory.failed')} message={messageOf(search.error)} /> : null}
      {search.data ? (
        <section className={styles.box} aria-label={t('memory.results')}>
          {search.data.length === 0 ? <Text>{t('memory.noResults')}</Text> : null}
          {search.data.map((hit) => (
            <Text key={hit.id} className={styles.content}>
              {`${t(`memory.typeNames.${hit.type}`, { defaultValue: hit.type })} · ${t('memory.score', { score: Number(hit.score ?? 0).toFixed(2) })} · ${hit.content}`}
            </Text>
          ))}
        </section>
      ) : null}
      <div className={styles.row}>
        <Field label={t('memory.type')}>
          <Dropdown
            value={type ? t(`memory.typeNames.${type}`, { defaultValue: type }) : t('memory.allTypes')}
            selectedOptions={[type]}
            onOptionSelect={(_, data) => {
              setType(data.optionValue ?? '');
            }}
          >
            <Option value="">{t('memory.allTypes')}</Option>
            {extractedTypes.map((kept) => (
              <Option key={kept} value={kept}>
                {t(`memory.typeNames.${kept}`)}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Checkbox
          label={t('memory.showForgotten')}
          checked={forgotten}
          onChange={(_, data) => {
            setForgotten(data.checked === true);
          }}
        />
      </div>
      {source ? (
        <SourcePanel
          memory={memory.id}
          item={source}
          onClose={() => {
            setSource(undefined);
          }}
        />
      ) : null}
      {items.isPending ? <Spinner label={t('memory.loading')} /> : null}
      {items.isError ? <ErrorState title={t('memory.failed')} message={messageOf(items.error)} /> : null}
      {items.data?.length === 0 ? <EmptyState title={t('memory.noItems')} /> : null}
      {items.data && items.data.length > 0 ? (
        <Table aria-label={forgotten ? t('memory.forgotten') : t('memory.items')}>
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('memory.type')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.content')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.endUser')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.at')}</TableHeaderCell>
              <TableHeaderCell>{t('memory.actions')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {items.data.map((item) => (
              <ItemRow
                key={item.id}
                memory={memory.id}
                item={item}
                onSource={() => {
                  setSource(item.id);
                }}
              />
            ))}
          </TableBody>
        </Table>
      ) : null}
    </div>
  );
}

/** A memory (FR-MEM-008): its raw messages, its items to browse, search, edit, forget and trace to their source, and its settings. */
export function MemoryDetailPage() {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const { memoryId = '' } = useParams();
  const memory = useMemory(memoryId);
  const [tab, setTab] = useState('items');
  if (memory.isPending) return <Spinner label={t('memory.loading')} />;
  if (memory.isError) return <ErrorState title={t('memory.notFound')} message={messageOf(memory.error)} />;
  return (
    <div className={styles.page}>
      <RouterLink to="/memories">{t('memory.title')}</RouterLink>
      <Title2 as="h1">{memory.data.name}</Title2>
      {memory.data.description ? <Text>{memory.data.description}</Text> : null}
      <Text>
        {t('memory.sizeOf', { used: mebibytes(memory.data.sizeBytes), limit: mebibytes(memory.data.sizeLimitBytes) })}
      </Text>
      <TabList
        selectedValue={tab}
        onTabSelect={(_, data) => {
          setTab(String(data.value));
        }}
      >
        <Tab value="items">{t('memory.items')}</Tab>
        <Tab value="messages">{t('memory.messages')}</Tab>
        <Tab value="configuration">{t('memory.configuration')}</Tab>
      </TabList>
      {tab === 'items' ? <ItemsTab memory={memory.data} /> : null}
      {tab === 'messages' ? <MessagesTab memory={memory.data.id} /> : null}
      {tab === 'configuration' ? (
        <MemorySettingsForm
          key={memory.data.updatedAt}
          memory={memory.data}
          onDone={() => {
            // The saved settings arrive with the memory's next read.
          }}
        />
      ) : null}
    </div>
  );
}
