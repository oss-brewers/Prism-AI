import {
  Badge,
  Button,
  Card,
  CardHeader,
  Field,
  Input,
  Spinner,
  Text,
  Title2,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';

import { messageOf } from '@/api/hooks';
import { useAgentTemplates, useAgents, useCreateAgent } from '@/api/agents';

const useStyles = makeStyles({
  page: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, maxWidth: '1080px' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'flex-end', flexWrap: 'wrap' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: {
    display: 'flex',
    gap: tokens.spacingHorizontalM,
    alignItems: 'center',
    flexWrap: 'wrap',
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(240px, 1fr))',
    gap: tokens.spacingHorizontalM,
  },
});

/**
 * The agents of the workspace the caller may see (FR-AGT-001), found by name and filtered by tag, with a link to each
 * one's canvas, runs and triggers; a new one starts blank or from the template gallery.
 */
export function AgentListPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const navigate = useNavigate();
  const [search, setSearch] = useState('');
  const [tag, setTag] = useState<string | undefined>();
  const agents = useAgents(search.trim(), tag);
  const create = useCreateAgent();
  const [name, setName] = useState('');
  const tags = [...new Set((agents.data ?? []).flatMap((agent) => agent.tags))].sort();

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('list.title')}</Title2>
      <div className={styles.row}>
        <Field label={t('list.name')}>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Button
          appearance="primary"
          disabled={name.trim().length === 0 || create.isPending}
          onClick={() => {
            create.mutate(
              { name: name.trim() },
              {
                onSuccess: (agent) => {
                  void navigate(`/agents/${agent.id}`);
                },
              },
            );
          }}
        >
          {t('list.create')}
        </Button>
        <Button
          onClick={() => {
            void navigate('/agents/templates');
          }}
        >
          {t('list.fromTemplate')}
        </Button>
      </div>
      {create.error ? <Text role="alert">{messageOf(create.error)}</Text> : null}
      <div className={styles.row}>
        <Field label={t('list.search')}>
          <Input
            type="search"
            value={search}
            onChange={(_, data) => {
              setSearch(data.value);
            }}
          />
        </Field>
        {tags.map((item) => (
          <Button
            key={item}
            appearance={tag === item ? 'primary' : 'secondary'}
            aria-pressed={tag === item}
            onClick={() => {
              setTag((current) => (current === item ? undefined : item));
            }}
          >
            {item}
          </Button>
        ))}
      </div>
      {agents.isLoading ? <Spinner label={t('list.loading')} /> : null}
      {agents.data?.length === 0 ? <Text>{t('list.none')}</Text> : null}
      <ul className={styles.list} aria-label={t('list.agents')}>
        {(agents.data ?? []).map((agent) => (
          <li key={agent.id} className={styles.item}>
            <Link to={`/agents/${agent.id}`}>{agent.name}</Link>
            <Text>{agent.description ?? ''}</Text>
            {agent.publishedVersion === null ? (
              <Badge color="subtle">{t('list.draft')}</Badge>
            ) : (
              <Badge color="success">{t('list.published', { version: String(agent.publishedVersion) })}</Badge>
            )}
            {agent.tags.map((item) => (
              <Badge key={item} appearance="outline">
                {item}
              </Badge>
            ))}
            <Link to={`/agents/${agent.id}/runs`}>{t('list.runs')}</Link>
            <Link to={`/agents/${agent.id}/triggers`}>{t('list.triggers')}</Link>
          </li>
        ))}
      </ul>
    </main>
  );
}

/** The template gallery (FR-AGT-002): each template with what it does; choosing one names the agent made from it. */
export function TemplateGalleryPage() {
  const styles = useStyles();
  const { t } = useTranslation('agents');
  const navigate = useNavigate();
  const templates = useAgentTemplates();
  const create = useCreateAgent();
  const [names, setNames] = useState<Record<string, string>>({});

  return (
    <main className={styles.page}>
      <Title2 as="h1">{t('templates.title')}</Title2>
      {templates.isLoading ? <Spinner label={t('templates.loading')} /> : null}
      {create.error ? <Text role="alert">{messageOf(create.error)}</Text> : null}
      <section className={styles.grid} aria-label={t('templates.list')}>
        {(templates.data ?? []).map((template) => (
          <Card key={template.slug} aria-label={template.title}>
            <CardHeader
              header={<Text weight="semibold">{template.title}</Text>}
              description={t(`templateCategories.${template.category}`, { defaultValue: template.category })}
            />
            <Text>{template.description ?? ''}</Text>
            <Field label={t('templates.name')}>
              <Input
                value={names[template.slug] ?? template.title}
                onChange={(_, data) => {
                  setNames((current) => ({ ...current, [template.slug]: data.value }));
                }}
              />
            </Field>
            <Button
              appearance="primary"
              disabled={create.isPending}
              onClick={() => {
                create.mutate(
                  { name: (names[template.slug] ?? template.title).trim() || template.title, template: template.slug },
                  {
                    onSuccess: (agent) => {
                      void navigate(`/agents/${agent.id}`);
                    },
                  },
                );
              }}
            >
              {t('templates.use')}
            </Button>
          </Card>
        ))}
      </section>
    </main>
  );
}
