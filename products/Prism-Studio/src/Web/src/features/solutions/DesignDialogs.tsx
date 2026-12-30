// A design's own actions (design 12, sections 6.3 and 6.4), from its row on the solution's page and from its canvas: rename; delete, confirmed
// with the apps that use it named; and, for a flow, its export as a Prism AI Workflow document (T12.1), the draft or a version, which gives the
// document to download or names each node that keeps the flow from being one, and why.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownloadRegular } from '@fluentui/react-icons';
import { useContext, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { asVersion } from '@/api/designs';
import { areaKey, key } from '@/api/keys';
import type { App, Design } from '@/api/pending';
import type { components } from '@/api/schema.gen';
import { useDesignService } from '@/canvas/services';
import { CanvasStoreContext } from '@/canvas/store';
import { ConfirmDialog, FormDialog } from '@/ui/Dialogs';
import { Button, Field, Input, makeStyles, MessageBar, MessageBarBody, MessageBarTitle, Select, Text, tokens } from '@/ui/primitives';
import { useNotify } from '@/ui/Toaster';

type WorkflowExport = components['schemas']['WorkflowExportView'];

const useStyles = makeStyles({
  list: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL, display: 'grid', gap: tokens.spacingVerticalXXS },
});

/** The server's rule for a design's name (SolutionService.Rename). */
export function designNameProblem(name: string): 'solution.designActions.nameNeeded' | 'solution.designActions.nameTooLong' | undefined {
  const trimmed = name.trim();
  return trimmed === '' ? 'solution.designActions.nameNeeded' : trimmed.length > 100 ? 'solution.designActions.nameTooLong' : undefined;
}

/** Renames a design and reads the designs again, the solution's list and the design's own page alike. */
export function useRenameDesign(workspace: string, solution: string) {
  const client = useQueryClient();
  return async (design: string, name: string) => {
    await api.PATCH('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', { params: { path: { workspace, solution, design } }, body: { name: name.trim() } });
    await client.invalidateQueries({ queryKey: areaKey(workspace, 'designs') });
  };
}

export function RenameDesignDialog({ workspace, solution, design, onClose }: { workspace: string; solution: string; design: Design | null; onClose: () => void }) {
  const { t } = useTranslation();
  const notify = useNotify();
  const rename = useRenameDesign(workspace, solution);
  const [name, setName] = useState<string | null>(null);
  const value = name ?? design?.name ?? '';
  const problem = designNameProblem(value);
  return (
    <FormDialog open={design !== null} title={t('solution.designActions.renameTitle', { name: design?.name ?? '' })} submitLabel={t('solution.designActions.rename')}
      submitDisabled={problem !== undefined || value.trim() === design?.name} onClose={() => { setName(null); onClose(); }}
      onSubmit={async () => {
        await rename(design!.slug, value);
        notify.success(t('solution.designActions.renamed', { name: value.trim() }));
        setName(null);
      }}>
      <Field label={t('solution.designName')} required validationMessage={name !== null && problem ? t(problem) : null}>
        <Input value={value} onChange={(_, d) => setName(d.value)} />
      </Field>
    </FormDialog>
  );
}

export function DeleteDesignDialog({ workspace, solution, design, apps, onClose, onDeleted }: {
  workspace: string; solution: string; design: Design | null; apps: readonly App[]; onClose: () => void; onDeleted?: () => void;
}) {
  const { t } = useTranslation();
  const client = useQueryClient();
  const notify = useNotify();
  const using = design ? apps.filter((a) => a.design.id === design.id || (a.design.slug === design.slug && a.design.solution === solution)) : [];
  return (
    <ConfirmDialog open={design !== null} danger title={t('solution.designActions.deleteTitle', { name: design?.name ?? '' })} confirmLabel={t('solution.designActions.delete')}
      onClose={onClose}
      onConfirm={async () => {
        await api.DELETE('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}', { params: { path: { workspace, solution, design: design!.slug } } });
        await Promise.all([client.invalidateQueries({ queryKey: areaKey(workspace, 'designs') }), client.invalidateQueries({ queryKey: areaKey(workspace, 'solutions') })]);
        notify.success(t('solution.designActions.deleted', { name: design!.name }));
        onDeleted?.();
      }}>
      <Text block>{t('solution.designActions.deleteBody')}</Text>
      {using.length > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{t('solution.designActions.usedBy', { count: using.length })}</MessageBarTitle>
            {using.map((a) => a.name).join(', ')}. {t('solution.designActions.usedByBody')}
          </MessageBarBody>
        </MessageBar>
      )}
    </ConfirmDialog>
  );
}

function saveFile(fileName: string, text: string): void {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

function fileOf(result: WorkflowExport): { name: string; text: string } | null {
  return result.exportable && result.fileName && result.document !== undefined && result.document !== null
    ? { name: result.fileName, text: `${JSON.stringify(result.document, null, 2)}\n` } : null;
}

export function ExportWorkflowDialog({ workspace, solution, design, onClose }: { workspace: string; solution: string; design: Design | null; onClose: () => void }) {
  const { t } = useTranslation();
  const styles = useStyles();
  // On the canvas: what is unsaved is saved before the draft is exported, and a node is named as the canvas names it.
  const canvas = useDesignService();
  const store = useContext(CanvasStoreContext);
  const [what, setWhat] = useState('draft');
  const [result, setResult] = useState<WorkflowExport | null>(null);
  const open = design !== null;
  const versions = useQuery({
    queryKey: key(workspace, 'versions', solution, design?.slug ?? ''),
    enabled: open,
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions', {
      signal, params: { path: { workspace, solution, design: design!.slug }, query: { limit: 100 } },
    })).data!.items.map(asVersion),
  });
  const nameOf = (id: string) => store?.getState().nodes.find((n) => n.id === id)?.data.node.name ?? id;
  const close = () => { setResult(null); setWhat('draft'); onClose(); };
  const file = result ? fileOf(result) : null;
  return (
    <FormDialog open={open} title={t('solution.workflowExport.title', { name: design?.name ?? '' })}
      submitLabel={result ? t('common.done') : t('solution.workflowExport.export')} onClose={close}
      onSubmit={async () => {
        if (result) return true;
        if (what === 'draft' && canvas) await canvas.prepare();
        const answer = (await api.POST('/api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:export-workflow', {
          params: { path: { workspace, solution, design: design!.slug } }, body: what === 'draft' ? {} : { version: Number(what) },
        })).data!;
        setResult(answer);
        const written = fileOf(answer);
        if (written) saveFile(written.name, written.text);
        return false;
      }}>
      <Text block>{t('solution.workflowExport.intro')}</Text>
      <Field label={t('solution.workflowExport.what')}>
        <Select value={what} disabled={result !== null} onChange={(_, d) => setWhat(d.value)}>
          <option value="draft">{t('solution.workflowExport.draft')}</option>
          {(versions.data ?? []).map((v) => <option key={v.number} value={v.number}>{t('versions.number', { number: v.number })}</option>)}
        </Select>
      </Field>
      {result && file && (
        <MessageBar intent="success" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{t('solution.workflowExport.done', { name: file.name })}</MessageBarTitle>
            {t('solution.workflowExport.version', { version: result.version })}
          </MessageBarBody>
        </MessageBar>
      )}
      {result && file && <span><Button icon={<ArrowDownloadRegular />} onClick={() => saveFile(file.name, file.text)}>{t('solution.workflowExport.again')}</Button></span>}
      {result && !file && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{t('solution.workflowExport.blocked')}</MessageBarTitle>
            <ul className={styles.list} aria-label={t('solution.workflowExport.blockers')}>
              {result.blockers.map((b, i) => (
                <li key={`${b.node ?? ''}${i}`}>{b.node ? t('solution.workflowExport.blocker', { name: nameOf(b.node), reason: b.reason }) : t('solution.workflowExport.blockerFlow', { reason: b.reason })}</li>
              ))}
            </ul>
          </MessageBarBody>
        </MessageBar>
      )}
    </FormDialog>
  );
}
