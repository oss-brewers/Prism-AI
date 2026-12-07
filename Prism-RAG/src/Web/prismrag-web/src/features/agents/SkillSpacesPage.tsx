import {
  Button,
  Dropdown,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useFolder } from '@/api/files';
import {
  useCreateSkillSpace,
  useDeleteSkillSpace,
  useReindexSkillSpace,
  useSearchSkills,
  useSkillSpaces,
  useSkills,
  type SkillSpace,
} from '@/api/skills';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  hint: { color: tokens.colorNeutralForeground3 },
});

/**
 * The skill spaces of the workspace (FR-TOOL-030): each a folder of the file manager whose skills are indexed; a space
 * is made over a top-level folder, indexed again, and deleted; its skills and what its indexing could not take are
 * shown; and the skills of every space are searched by their names and descriptions.
 */
export function SkillSpacesPage() {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const spaces = useSkillSpaces();
  const remove = useDeleteSkillSpace();
  const reindex = useReindexSkillSpace();
  const [selected, setSelected] = useState<string>();
  const [deleting, setDeleting] = useState<SkillSpace>();
  if (spaces.isPending) return <Spinner label={t('skills.loading')} />;
  if (spaces.isError) return <ErrorState title={t('skills.failed')} error={spaces.error} />;
  const current = spaces.data.find((space) => space.id === selected);
  return (
    <div className={styles.page}>
      <Title2 as="h1">{t('skills.title')}</Title2>
      <Text className={styles.hint}>{t('skills.intro')}</Text>
      <CreateSkillSpace />
      <SkillSearch />
      {spaces.data.length === 0 ? (
        <EmptyState title={t('skills.none')}>{t('skills.noneNext')}</EmptyState>
      ) : (
        <Table aria-label={t('skills.title')}>
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('skills.name')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.count')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.issues')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.actions')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {spaces.data.map((space) => (
              <TableRow key={space.id}>
                <TableCell>
                  <Button
                    appearance="transparent"
                    aria-pressed={space.id === selected}
                    onClick={() => {
                      setSelected(space.id);
                    }}
                  >
                    {space.name}
                  </Button>
                </TableCell>
                <TableCell>{String(space.skillCount)}</TableCell>
                <TableCell>{String(space.issues?.length ?? 0)}</TableCell>
                <TableCell>
                  <div className={styles.row}>
                    <Button
                      size="small"
                      disabled={reindex.isPending}
                      aria-label={t('skills.reindexSpace', { name: space.name })}
                      onClick={() => {
                        reindex.mutate(space.id);
                      }}
                    >
                      {t('skills.reindex')}
                    </Button>
                    <Button
                      size="small"
                      aria-label={t('skills.deleteSpace', { name: space.name })}
                      onClick={() => {
                        setDeleting(space);
                      }}
                    >
                      {t('skills.delete')}
                    </Button>
                  </div>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      {current ? <SpaceSkills space={current} /> : null}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('skills.deleteTitle', { name: deleting?.name ?? '' })}
        message={t('skills.deleteMessage')}
        confirmLabel={t('skills.delete')}
        busy={remove.isPending}
        onConfirm={() => {
          if (deleting) remove.mutate(deleting.id);
          if (deleting?.id === selected) setSelected(undefined);
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
    </div>
  );
}

/** Makes a skill space over one of the file manager's top-level folders. */
function CreateSkillSpace() {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const folders = useFolder(undefined, '');
  const create = useCreateSkillSpace();
  const [name, setName] = useState('');
  const [folder, setFolder] = useState<string>();
  const options = folders.data?.folders ?? [];
  const chosen = options.find((item) => item.id === folder);
  return (
    <section aria-label={t('skills.create')}>
      <Title3 as="h2">{t('skills.create')}</Title3>
      <div className={styles.row}>
        <Field label={t('skills.name')} required>
          <Input
            value={name}
            onChange={(_, data) => {
              setName(data.value);
            }}
          />
        </Field>
        <Field label={t('skills.folder')} required hint={t('skills.folderHint')}>
          <Dropdown
            value={chosen?.name ?? ''}
            selectedOptions={folder ? [folder] : []}
            onOptionSelect={(_, data) => {
              setFolder(data.optionValue);
            }}
          >
            {options.map((item) => (
              <Option key={item.id} value={item.id}>
                {item.name}
              </Option>
            ))}
          </Dropdown>
        </Field>
        <Button
          appearance="primary"
          disabled={name.trim().length === 0 || folder === undefined || create.isPending}
          onClick={() => {
            if (folder === undefined) return;
            create.mutate(
              { name: name.trim(), folderId: folder },
              {
                onSuccess: () => {
                  setName('');
                  setFolder(undefined);
                },
              },
            );
          }}
        >
          {t('skills.make')}
        </Button>
      </div>
      {create.isError ? <ErrorState title={t('skills.createFailed')} error={create.error} /> : null}
    </section>
  );
}

/** The skills of a space, and the files its indexing could not take. */
function SpaceSkills({ space }: { readonly space: SkillSpace }) {
  const { t } = useTranslation('agents');
  const skills = useSkills(space.id);
  if (skills.isPending) return <Spinner label={t('skills.loading')} />;
  if (skills.isError) return <ErrorState title={t('skills.failed')} error={skills.error} />;
  return (
    <section aria-label={t('skills.of', { name: space.name })}>
      <Title3 as="h2">{t('skills.of', { name: space.name })}</Title3>
      {skills.data.length === 0 ? (
        <EmptyState title={t('skills.noSkills')}>{t('skills.noSkillsNext')}</EmptyState>
      ) : (
        <Table aria-label={t('skills.of', { name: space.name })}>
          <TableHeader>
            <TableRow>
              <TableHeaderCell>{t('skills.skill')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.description')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.resources')}</TableHeaderCell>
              <TableHeaderCell>{t('skills.scripts')}</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {skills.data.map((skill) => (
              <TableRow key={skill.name}>
                <TableCell>{skill.name}</TableCell>
                <TableCell>{skill.description}</TableCell>
                <TableCell>{String(skill.resources.length)}</TableCell>
                <TableCell>{String(skill.scripts.length)}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      {(space.issues?.length ?? 0) > 0 ? (
        <MessageBar intent="warning">
          <MessageBarBody>
            {t('skills.issuesTitle')}
            <ul>
              {(space.issues ?? []).map((issue) => (
                <li key={`${issue.path}:${issue.message}`}>
                  {t('skills.issue', { path: issue.path, message: issue.message })}
                </li>
              ))}
            </ul>
          </MessageBarBody>
        </MessageBar>
      ) : null}
    </section>
  );
}

/** Searches the skills of every space by the words of their names and descriptions. */
function SkillSearch() {
  const { t } = useTranslation('agents');
  const styles = useStyles();
  const search = useSearchSkills();
  const [query, setQuery] = useState('');
  return (
    <section aria-label={t('skills.search')}>
      <div className={styles.row}>
        <Field label={t('skills.search')}>
          <Input
            value={query}
            onChange={(_, data) => {
              setQuery(data.value);
            }}
          />
        </Field>
        <Button
          disabled={query.trim().length === 0 || search.isPending}
          onClick={() => {
            search.mutate(query.trim());
          }}
        >
          {t('skills.find')}
        </Button>
      </div>
      {search.isError ? <ErrorState title={t('skills.searchFailed')} error={search.error} /> : null}
      {search.data?.length === 0 ? <Text>{t('skills.noHits')}</Text> : null}
      {search.data && search.data.length > 0 ? (
        <ul aria-label={t('skills.hits')}>
          {search.data.map((hit) => (
            <li key={`${hit.spaceId}:${hit.name}`}>
              {t('skills.hit', { name: hit.name, space: hit.spaceName, description: hit.description })}
            </li>
          ))}
        </ul>
      ) : null}
    </section>
  );
}
