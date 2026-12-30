// The whole workspace as a package (T12.1; design 04, section 10), for moving a workspace between deployments: an administrator or the owner
// exports its solutions, its catalogue without any secret, its policy and its retention as one file, and imports such a file here. An import
// names what the package needs and this workspace lacks: a model or a credential is mapped to one the workspace has and the import tried
// again; what the deployment does not offer cannot be mapped, and the import says so. What an import made is listed: the solutions, their
// designs (each a draft, to publish under this workspace's policy) and the catalogue items made and kept.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowExportRegular, ArrowImportRegular } from '@fluentui/react-icons';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { useModels } from '@/api/hooks/solutions';
import { key } from '@/api/keys';
import { bytesOf, fileOf, importResultOf, mappingFor, missingOf, readAsBase64, type ImportResult, type Missing, type MissingKind } from '@/api/packages';
import { fieldProblems } from '@/forms/serverErrors';
import type { TextKey } from '@/i18n/i18n';
import { saveFile } from '@/lib/saveFile';
import { FormDialog } from '@/ui/Dialogs';
import { DropZone } from '@/ui/DropZone';
import { Button, Caption1, Card, Field, makeStyles, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Select, Subtitle2, Text, tokens } from '@/ui/primitives';
import { ErrorState } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

export const workspacePackageTypes = ['.zip', '.json', 'application/zip', 'application/x-zip-compressed', 'application/json'] as const;
export const workspacePackageLimit = 64 * 1024 * 1024;

/** What the deployment lacks, in words, by its kind. */
const missingText: Readonly<Record<MissingKind, TextKey>> = {
  model: 'package.missing.model', credential: 'package.missing.credential', binding: 'package.missing.binding',
  capability: 'package.missing.capability', 'tool-source': 'package.missing.toolSource', guardrail: 'package.missing.guardrail',
};

const useStyles = makeStyles({
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: tokens.spacingVerticalXXS },
  muted: { color: tokens.colorNeutralForeground3 },
  group: { display: 'grid', gap: tokens.spacingVerticalS },
});

/** The fields that map what the package names to what the workspace has: a model to one of its models, a credential to one of its own. */
function MappingFields({ workspace, missing, chosen, onChoose }: {
  workspace: string; missing: readonly Missing[]; chosen: Readonly<Record<string, string>>; onChoose: (name: string, value: string) => void;
}) {
  const { t } = useTranslation();
  const styles = useStyles();
  const needsCredentials = missing.some((m) => m.kind === 'credential' && m.mappable);
  const models = useModels(workspace);
  const credentials = useQuery({
    queryKey: key(workspace, 'tools', 'credentials', 'names'),
    enabled: needsCredentials,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tool-credentials', { signal, params: { path: { workspace } } })).data!.items.map((c) => c.name),
  });
  const secrets = useQuery({
    queryKey: key(workspace, 'secrets', 'list'),
    enabled: needsCredentials,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/secrets', { signal, params: { path: { workspace } } })).data!,
  });
  const names = [...new Set([...(credentials.data ?? []), ...(secrets.data ?? []).map((s) => s.name)])].sort();
  const mappable = missing.filter((m) => m.mappable);
  const rest = missing.filter((m) => !m.mappable);
  return (
    <div className={styles.group} role="group" aria-label={t('package.mapping')}>
      <Text weight="semibold">{t('package.mapping')}</Text>
      <Text>{t('package.mappingIntro')}</Text>
      {mappable.map((m) => {
        const name = `${m.kind}:${m.name}`;
        return m.kind === 'model' ? (
          <Field key={name} label={t('package.mapModel', { name: m.name })} hint={t('package.mapModelHint')}>
            <Select value={chosen[name] ?? ''} onChange={(_, d) => onChoose(name, d.value)}>
              <option value="">{t('package.choose')}</option>
              <option value="default">{t('package.defaultModel')}</option>
              {(models.data?.items ?? []).map((model) => <option key={model.id} value={model.id}>{model.name}</option>)}
            </Select>
          </Field>
        ) : (
          <Field key={name} label={t('package.mapCredential', { name: m.name })} hint={names.length === 0 && !credentials.isPending ? t('package.noCredentials') : t('package.mapCredentialHint')}>
            <Select value={chosen[name] ?? ''} onChange={(_, d) => onChoose(name, d.value)}>
              <option value="">{t('package.choose')}</option>
              {names.map((n) => <option key={n} value={n}>{n}</option>)}
            </Select>
          </Field>
        );
      })}
      {rest.length > 0 && (
        <div role="alert">
          <Text weight="semibold">{t('package.cannotMap')}</Text>
          <ul className={styles.list}>
            {rest.map((m) => <li key={`${m.kind}:${m.name}`}><Text>{m.kind === 'other' ? m.message : t(missingText[m.kind], { name: m.name })}</Text></li>)}
          </ul>
        </div>
      )}
    </div>
  );
}

function ImportDialog({ workspace, onClose, onImported }: { workspace: string; onClose: () => void; onImported: (file: string, result: ImportResult) => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const [file, setFile] = useState<File | null>(null);
  const [missing, setMissing] = useState<Missing[]>([]);
  const [chosen, setChosen] = useState<Record<string, string>>({});
  const [taken, setTaken] = useState<string | undefined>(undefined);
  const choose = (next: File | null) => { setFile(next); setMissing([]); setChosen({}); setTaken(undefined); };
  const unmappable = missing.some((m) => !m.mappable);
  const unanswered = missing.some((m) => m.mappable && (chosen[`${m.kind}:${m.name}`] ?? '') === '');
  return (
    <FormDialog open title={t('package.importTitle')} submitLabel={missing.length > 0 ? t('package.importAgain') : t('package.import')}
      submitDisabled={file === null || unmappable || unanswered} onClose={onClose}
      onSubmit={async () => {
        if (!file) return false;
        setTaken(undefined);
        try {
          const mapping = mappingFor(missing, chosen);
          const operation = (await api.POST('/api/v1/workspaces/{workspace}/package:import', {
            params: { path: { workspace } }, body: { blob: await readAsBase64(file), ...(mapping ? { mapping } : {}) },
          })).data!;
          // An import changes the solutions, the catalogue, the policy and the retention: everything the workspace has cached is read again.
          await client.invalidateQueries({ queryKey: [workspace] });
          onImported(file.name, importResultOf(operation.result));
          return true;
        } catch (e) {
          const found = missingOf(e);
          if (found.length > 0) { setMissing(found); return false; }
          const solution = fieldProblems(e).find((p) => p.field === 'solution');
          if (solution) { setTaken(solution.message); return false; }
          throw e;
        }
      }}>
      <Text>{t('package.importIntro')}</Text>
      <DropZone accept={workspacePackageTypes} maxBytes={workspacePackageLimit} onFiles={(files) => choose(files[0] ?? null)}
        describe={() => t('package.dropToImport')} browseLabel={t('package.choosePackage')} />
      {file && <Text weight="semibold" role="status">{t('package.chosen', { name: file.name })}</Text>}
      {taken !== undefined && <MessageBar intent="error" layout="multiline"><MessageBarBody><MessageBarTitle>{t('package.taken')}</MessageBarTitle>{taken}</MessageBarBody></MessageBar>}
      {missing.length > 0 && <MappingFields workspace={workspace} missing={missing} chosen={chosen} onChoose={(name, value) => setChosen((c) => ({ ...c, [name]: value }))} />}
    </FormDialog>
  );
}

/** What an import made, in words and with a link to each solution. */
function Imported({ workspace, file, result, onDismiss }: { workspace: string; file: string; result: ImportResult; onDismiss: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <MessageBar intent="success" layout="multiline" role="status">
      <MessageBarBody>
        <MessageBarTitle>{t('package.imported', { name: file })}</MessageBarTitle>
        <Text block>{t('package.madeSolutions', { count: result.solutions.length })} {t('package.madeDesigns', { count: result.designs.length })}</Text>
        {result.solutions.length > 0 && (
          <ul className={styles.list} aria-label={t('package.solutionsMade')}>
            {result.solutions.map((slug) => (
              <li key={slug}>
                <RouterLink to={`/w/${workspace}/solutions/${slug}`}>{slug}</RouterLink>
                <Caption1 className={styles.muted}> {t('package.designsOf', { count: result.designs.filter((d) => d.startsWith(`${slug}/`)).length })}</Caption1>
              </li>
            ))}
          </ul>
        )}
        <Text block>{result.catalogue.created.length > 0 ? `${t('package.catalogueMade', { count: result.catalogue.created.length })} ${result.catalogue.created.join(', ')}` : t('package.catalogueNone')}</Text>
        {result.catalogue.kept.length > 0 && <Text block>{t('package.catalogueKept', { count: result.catalogue.kept.length })} {result.catalogue.kept.join(', ')}</Text>}
        <Text block>{t('package.settingsApplied')}</Text>
      </MessageBarBody>
      <MessageBarActions><Button onClick={onDismiss}>{t('common.dismiss')}</Button></MessageBarActions>
    </MessageBar>
  );
}

export function WorkspacePackage({ workspace }: { workspace: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const notify = useNotify();
  const [importing, setImporting] = useState(false);
  const [made, setMade] = useState<{ file: string; result: ImportResult } | null>(null);
  const exporting = useMutation({
    mutationFn: async () => (await api.POST('/api/v1/workspaces/{workspace}/package:export', { params: { path: { workspace } } })).data!,
    onSuccess: (operation) => {
      const file = fileOf(operation.result);
      if (!file) return;
      saveFile(file.fileName, bytesOf(file));
      notify.success(t('package.exported', { name: file.fileName }));
    },
  });
  return (
    <Card className={styles.card} role="region" aria-label={t('package.title')}>
      <Subtitle2 as="h2">{t('package.title')}</Subtitle2>
      <Text>{t('package.intro')}</Text>
      <Caption1 className={styles.muted}>{t('package.noSecrets')}</Caption1>
      <div className={styles.row}>
        <Button icon={<ArrowExportRegular />} disabled={exporting.isPending} onClick={() => exporting.mutate()}>{exporting.isPending ? t('package.exporting') : t('package.export')}</Button>
        <Button icon={<ArrowImportRegular />} onClick={() => setImporting(true)}>{t('package.importAction')}</Button>
      </div>
      {exporting.error && <ErrorState error={exporting.error} onRetry={() => exporting.mutate()} compact />}
      {made && <Imported workspace={workspace} file={made.file} result={made.result} onDismiss={() => setMade(null)} />}
      {importing && <ImportDialog workspace={workspace} onClose={() => setImporting(false)} onImported={(file, result) => setMade({ file, result })} />}
    </Card>
  );
}
