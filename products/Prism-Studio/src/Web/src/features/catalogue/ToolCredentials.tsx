// Tool credentials (T8.2; L02, section 5), a section of the Tools tab: a name, a kind and the parts that are not secret here, the value in the
// secret store under the secret of the same name, written once and never read back. A tool names the credential it reads when a design names
// none. An administrator sets, changes and deletes one; deleting names the tools that read it, and is refused while any does. A builder tries
// one through a tool that reads it, or through a tool chosen.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AddRegular, DeleteRegular, PlayRegular } from '@fluentui/react-icons';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import { isApiError } from '@/api/problems';
import { asTool, asToolCredential, asToolTest, credentialKinds, type ToolCredential, type ToolTest } from '@/api/tools';
import { formatDuration, formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace } from '@/lib/session';
import { fieldProblems } from '@/forms/serverErrors';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Text, Textarea, tokens, Tooltip } from '@/ui/primitives';
import { EmptyState, ErrorState, SkeletonRows } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  card: { display: 'grid', gap: tokens.spacingVerticalS, marginBlockStart: tokens.spacingVerticalXL },
  head: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalM },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  muted: { color: tokens.colorNeutralForeground3 },
});

// The server's rule for a credential's name (ToolCredentialService.Name).
const credentialName = /^[a-z][a-z0-9-]{0,62}$/;

/** Public fields typed one per line as name=value. */
export function parsePublicFields(text: string): Record<string, string> {
  return Object.fromEntries(text.split('\n').map((line) => line.trim()).filter((line) => line !== '').map((line) => {
    const at = line.indexOf('=');
    return at < 0 ? [line, ''] : [line.slice(0, at).trim(), line.slice(at + 1).trim()];
  }));
}

const fieldsText = (fields: Record<string, string>) => Object.entries(fields).map(([k, v]) => `${k}=${v}`).join('\n');

function CredentialDialog({ editing, taken, onClose }: { editing: ToolCredential | null; taken: readonly string[]; onClose: () => void }) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const ws = useRequiredWorkspace().slug;
  const [name, setName] = useState('');
  const [kind, setKind] = useState<string>(editing?.kind ?? 'bearer');
  const [fields, setFields] = useState(editing ? fieldsText(editing.publicFields) : '');
  const [tried, setTried] = useState(false);
  const [error, setError] = useState<unknown>(null);
  // The value is typed into an uncontrolled field and read once on submit; it is never held in state (design 12, section 5.3).
  const value = useRef<HTMLInputElement | null>(null);
  const nameError = editing ? undefined : !credentialName.test(name) ? t('catalogue.credentials.nameRule')
    : taken.includes(name) ? t('catalogue.credentials.nameTaken', { name }) : undefined;
  const problems = fieldProblems(error);
  const problemOf = (field: string) => problems.find((p) => p.field === field)?.message ?? null;
  return (
    <FormDialog open title={editing ? t('catalogue.credentials.changeTitle', { name: editing.name }) : t('catalogue.credentials.add')}
      submitLabel={editing ? t('catalogue.credentials.save') : t('catalogue.credentials.set')} onClose={onClose}
      onSubmit={async () => {
        setTried(true);
        if (nameError) return false;
        const target = editing?.name ?? name;
        const typed = value.current?.value ?? '';
        setError(null);
        try {
          await api.PUT('/api/v1/workspaces/{workspace}/tool-credentials/{name}', {
            params: { path: { workspace: ws, name: target } }, body: { kind, publicFields: parsePublicFields(fields), ...(typed ? { value: typed } : {}) },
          });
        } catch (e) {
          setError(e);
          throw e;
        } finally {
          if (value.current) value.current.value = '';
        }
        void client.invalidateQueries({ queryKey: key(ws, 'tools') });
        notify.success(t('catalogue.credentials.saved', { name: target }));
      }}>
      {!editing && (
        <Field label={t('catalogue.credentials.name')} hint={t('catalogue.credentials.nameHint')} required validationMessage={(tried ? nameError : undefined) ?? problemOf('name')}>
          <Input value={name} onChange={(_, d) => setName(d.value)} />
        </Field>
      )}
      <Field label={t('catalogue.credentials.kind')} validationMessage={problemOf('kind')}>
        <Select value={kind} onChange={(_, d) => setKind(d.value)}>
          {credentialKinds.map((k) => <option key={k} value={k}>{t(`catalogue.credentials.kinds.${k}`)}</option>)}
        </Select>
      </Field>
      <Field label={editing ? t('catalogue.credentials.replaceValue') : t('catalogue.credentials.value')} validationMessage={problemOf('value')}
        hint={editing ? t('catalogue.credentials.keepHint') : kind === 'basic' ? t('catalogue.credentials.basicHint') : t('catalogue.credentials.valueHint')}>
        <Input ref={(el: HTMLInputElement | null) => { value.current = el; }} type="password" defaultValue="" autoComplete="new-password" spellCheck={false} />
      </Field>
      <Field label={t('catalogue.credentials.publicFields')} hint={t('catalogue.credentials.publicFieldsHint')} validationMessage={problemOf('publicFields')}>
        <Textarea value={fields} rows={2} onChange={(_, d) => setFields(d.value)} />
      </Field>
    </FormDialog>
  );
}

function TestDialog({ credential, onClose }: { credential: ToolCredential; onClose: () => void }) {
  const { t } = useTranslation();
  const ws = useRequiredWorkspace().slug;
  const tools = useQuery({
    queryKey: key(ws, 'tools', 'list'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tools', { signal, params: { path: { workspace: ws } } })).data!.items.map(asTool),
  });
  // The tools that read it come first; with none, the person picks one to try it through.
  const readers = credential.usedBy;
  const others = (tools.data ?? []).map((x) => x.slug).filter((s) => !readers.includes(s));
  const [tool, setTool] = useState('');
  const chosen = tool || readers[0] || others[0] || '';
  const [result, setResult] = useState<ToolTest | null>(null);
  return (
    <FormDialog open title={t('catalogue.credentials.testTitle', { name: credential.name })} submitLabel={t('catalogue.tools.runTest')} submitDisabled={!chosen} onClose={onClose}
      onSubmit={async () => {
        setResult(null);
        const answer = (await api.POST('/api/v1/workspaces/{workspace}/tool-credentials/{name}:test', {
          params: { path: { workspace: ws, name: credential.name } }, body: chosen === readers[0] && !tool ? {} : { tool: chosen },
        })).data!;
        setResult(asToolTest(answer));
        return false;
      }}>
      <Field label={t('catalogue.credentials.testWith')}>
        <Select value={chosen} onChange={(_, d) => setTool(d.value)}>
          {[...readers, ...others].map((s) => <option key={s} value={s}>{s}</option>)}
        </Select>
      </Field>
      {result && (
        <Text role="status">
          {result.succeeded ? t('catalogue.credentials.worked', { status: String(result.status ?? ''), time: formatDuration(result.durationMs) })
            : t('catalogue.credentials.failed', { reason: result.result })}
        </Text>
      )}
    </FormDialog>
  );
}

export function ToolCredentials() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const [dialog, setDialog] = useState<{ editing: ToolCredential | null } | null>(null);
  const [testing, setTesting] = useState<ToolCredential | null>(null);
  const [deleting, setDeleting] = useState<ToolCredential | null>(null);
  const credentials = useQuery({
    queryKey: key(ws, 'tools', 'credentials'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/tool-credentials', { signal, params: { path: { workspace: ws } } })).data!.items.map(asToolCredential),
  });
  const remove = useMutation({
    mutationFn: async (name: string) => { await api.DELETE('/api/v1/workspaces/{workspace}/tool-credentials/{name}', { params: { path: { workspace: ws, name } } }); },
  });
  const items = credentials.data ?? [];
  return (
    <Card className={styles.card} role="region" aria-labelledby="tool-credentials-title">
      <div className={styles.head}>
        <Subtitle2 as="h2" id="tool-credentials-title">{t('catalogue.credentials.title')}</Subtitle2>
        {canChange && <Button icon={<AddRegular />} onClick={() => setDialog({ editing: null })}>{t('catalogue.credentials.add')}</Button>}
      </div>
      <Caption1 className={styles.muted}>{t('catalogue.credentials.intro')}</Caption1>
      {credentials.isPending ? <SkeletonRows rows={2} label={t('app.loading')} /> : credentials.error ? <ErrorState error={credentials.error} compact onRetry={() => void credentials.refetch()} />
        : items.length === 0 ? <EmptyState title={t('catalogue.credentials.none')} compact /> : (
          <ul className={styles.list} aria-label={t('catalogue.credentials.title')}>
            {items.map((c) => (
              <li key={c.name} className={styles.head}>
                <span>
                  <Text weight="semibold">{c.name}</Text>{' '}
                  <Caption1 className={styles.muted}>{t('catalogue.credentials.line', { kind: t(`catalogue.credentials.kinds.${(credentialKinds as readonly string[]).includes(c.kind) ? c.kind as (typeof credentialKinds)[number] : 'bearer'}`), when: formatRelative(c.updatedAt ?? c.createdAt) })}</Caption1>
                  {Object.keys(c.publicFields).length > 0 && <Caption1 block className={styles.muted}>{Object.entries(c.publicFields).map(([k, v]) => `${k}: ${v}`).join(' · ')}</Caption1>}
                  <Caption1 block>
                    {c.usedBy.length === 0 ? t('catalogue.credentials.unused') : (
                      <>{t('catalogue.credentials.readBy')}{' '}{c.usedBy.map((s, i) => <span key={s}>{i > 0 && ', '}<RouterLink to={`/w/${ws}/catalogue/tools/${s}`}>{s}</RouterLink></span>)}</>
                    )}
                  </Caption1>
                </span>
                <span className={styles.row}>
                  <Button size="small" icon={<PlayRegular />} onClick={() => setTesting(c)} aria-label={t('catalogue.credentials.testNamed', { name: c.name })}>{t('catalogue.credentials.test')}</Button>
                  {canChange && <Button size="small" onClick={() => setDialog({ editing: c })} aria-label={t('catalogue.credentials.changeNamed', { name: c.name })}>{t('catalogue.credentials.change')}</Button>}
                  {canChange && (
                    <Tooltip content={c.usedBy.length > 0 ? t('catalogue.credentials.deleteBlocked', { tools: c.usedBy.join(', ') }) : t('catalogue.credentials.deleteNamed', { name: c.name })} relationship="label">
                      <Button size="small" appearance="subtle" icon={<DeleteRegular />} disabledFocusable={c.usedBy.length > 0} onClick={() => { remove.reset(); setDeleting(c); }} />
                    </Tooltip>
                  )}
                </span>
              </li>
            ))}
          </ul>
        )}
      {dialog && <CredentialDialog editing={dialog.editing} taken={items.map((c) => c.name)} onClose={() => setDialog(null)} />}
      {testing && <TestDialog credential={testing} onClose={() => setTesting(null)} />}
      <ConfirmDialog open={deleting !== null} title={t('catalogue.credentials.deleteTitle', { name: deleting?.name ?? '' })} confirmLabel={t('catalogue.credentials.delete')} danger
        onClose={() => setDeleting(null)}
        onConfirm={async () => {
          const name = deleting!.name;
          try {
            await remove.mutateAsync(name);
          } finally {
            void client.invalidateQueries({ queryKey: key(ws, 'tools') });
          }
          notify.success(t('catalogue.credentials.deleted', { name }));
        }}>
        <Text>{t('catalogue.credentials.deleteBody')}</Text>
        {remove.error && isApiError(remove.error, 'studio.catalogue.in_use') && (
          <MessageBar intent="warning"><MessageBarBody>{t('catalogue.credentials.stillRead', { tools: (remove.error.problem.details?.tools ?? '').split(',').join(', ') })}</MessageBarBody></MessageBar>
        )}
      </ConfirmDialog>
    </Card>
  );
}
