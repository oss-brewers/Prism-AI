// The workspace's policy (design 12, section 6.12; L08, sections 4 and 5): a form by section, each field with the deployment's bound beside
// it and values beyond the bound unselectable; the policy in force beside each field; each component's state, "not yet in effect" with its
// reason; the history of versions with what each changed; and Save, which lists first the live apps the change would affect. A refusal for a
// rule lands on its field; a version changed meanwhile asks to review. The section Access asks a second factor of the people who use the
// workspace: a deployment that asks it everywhere cannot be undone here; asking it refuses the members who have none until they set one up,
// which the section and Save both say first, and say of the person themselves when they have none.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { components } from '@/api/schema.gen';
import { isApiError } from '@/api/problems';
import { fieldProblems } from '@/forms/serverErrors';
import { formatRelative } from '@/lib/format';
import { atLeast, useRequiredWorkspace, useSignedIn } from '@/lib/session';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Button, Caption1, Card, Field, Input, makeStyles, MessageBar, MessageBarBody, Select, Subtitle2, Switch, Text, Textarea, tokens } from '@/ui/primitives';
import { StatusBadge } from '@/ui/StatusBadge';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

type Policy = components['schemas']['WorkspacePolicy'];
type Effective = components['schemas']['EffectivePolicy'];

const useStyles = makeStyles({
  layout: { display: 'grid', gap: tokens.spacingHorizontalL, gridTemplateColumns: 'minmax(0, 2fr) minmax(280px, 1fr)', alignItems: 'start' },
  sections: { display: 'grid', gap: tokens.spacingVerticalL },
  card: { display: 'grid', gap: tokens.spacingVerticalS },
  field: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) 200px', gap: tokens.spacingHorizontalM, alignItems: 'end' },
  side: { color: tokens.colorNeutralForeground3, display: 'grid', gap: '2px', paddingBlockEnd: tokens.spacingVerticalXS },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalS },
  item: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS },
});

export const risks = ['ReadOnly', 'StateChanging', 'Destructive'] as const;
// The server's levels, weakest first (Policies.cs, SandboxIsolation.All).
export const isolations = ['SharedKernel', 'UserSpaceKernel', 'VirtualMachine'] as const;
const limitNames = ['maxSteps', 'maxTokens', 'maxCost', 'maxDepth', 'maxAgents'] as const;
type LimitName = (typeof limitNames)[number];

const num = (v: unknown): number | undefined => (v === null || v === undefined || v === '' ? undefined : Number(v));
const riskText = (r: string | null | undefined) => (r === 'Destructive' ? 'destructive' : r === 'StateChanging' ? 'stateChanging' : 'readOnly');

/** The leaves of two policies that differ, as dotted paths: what a version changed. */
export function changedPaths(a: unknown, b: unknown, prefix = ''): string[] {
  if (JSON.stringify(a) === JSON.stringify(b)) return [];
  const isObject = (v: unknown) => v !== null && typeof v === 'object' && !Array.isArray(v);
  if (!isObject(a) || !isObject(b)) return [prefix || '.'];
  const keys = new Set([...Object.keys(a as object), ...Object.keys(b as object)]);
  return [...keys].sort().flatMap((k) => changedPaths((a as Record<string, unknown>)[k], (b as Record<string, unknown>)[k], prefix ? `${prefix}.${k}` : k));
}

/** The problems a draft has against the deployment's bounds, by field path. */
export function boundProblems(policy: Policy, deployment: Effective | undefined, t: (k: 'settings.policyPage.atMost', v: { bound: string }) => string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const name of limitNames) {
    const value = num(policy.limitCeiling?.[name]);
    const bound = num(deployment?.limitCeiling?.[name]);
    if (value !== undefined && bound !== undefined && value > bound) out[`limitCeiling.${name}`] = t('settings.policyPage.atMost', { bound: String(bound) });
  }
  return out;
}

function Row({ label, bound, inForce, error, children }: { label: string; bound?: string | undefined; inForce?: string | undefined; error?: string | undefined; children: React.ReactNode }) {
  const { t } = useTranslation();
  const styles = useStyles();
  return (
    <div className={styles.field}>
      <Field label={label} {...(error ? { validationState: 'error' as const, validationMessage: error } : {})}>{children}</Field>
      <div className={styles.side}>
        {bound !== undefined && <Caption1>{t('settings.policyPage.bound', { value: bound })}</Caption1>}
        {inForce !== undefined && <Caption1>{t('settings.policyPage.inForce', { value: inForce })}</Caption1>}
      </div>
    </div>
  );
}

export default function PolicyPage() {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const workspace = useRequiredWorkspace();
  const me = useSignedIn();
  const ws = workspace.slug;
  const canChange = atLeast(workspace.role, 'admin');
  const view = useQuery({ queryKey: key(ws, 'policy', 'view'), queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/policy', { signal, params: { path: { workspace: ws } } })).data! });
  const history = useQuery({ queryKey: key(ws, 'policy', 'history'), enabled: canChange, queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/policy/history', { signal, params: { path: { workspace: ws } } })).data! });
  const [draft, setDraft] = useState<Policy | null>(null);
  const [preview, setPreview] = useState<{ app: string; version: number; rule: string }[] | null>(null);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const policy: Policy | undefined = draft ?? view.data?.policy;
  const deployment = view.data?.deployment;
  const effective = view.data?.effective;
  const errors = useMemo(() => ({ ...(policy ? boundProblems(policy, deployment, t as never) : {}), ...serverErrors }), [policy, deployment, serverErrors, t]);

  const save = useMutation({
    mutationFn: async () => (await api.PUT('/api/v1/workspaces/{workspace}/policy', {
      params: { path: { workspace: ws } }, body: policy!, headers: { 'If-Match': `"${String(view.data!.version ?? 0)}"` },
    })).data!,
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'policy', 'view'), saved);
      void client.invalidateQueries({ queryKey: key(ws, 'policy', 'history') });
      setDraft(null);
      notify.success(t('settings.policyPage.saved', { version: String(saved.version ?? '') }));
    },
    onError: (error) => {
      if (isApiError(error, 'studio.policy.exceeds_deployment')) {
        setServerErrors(Object.fromEntries(fieldProblems(error).map((p) => [p.field, p.message])));
      }
    },
  });
  const askPreview = async () => {
    const r = (await api.POST('/api/v1/workspaces/{workspace}/policy:preview', { params: { path: { workspace: ws } }, body: policy as Record<string, unknown> })).data!;
    setPreview((r.affected ?? []).map((a) => ({ app: a.app, version: Number(a.version), rule: a.rule })));
  };

  if (view.error) return <ErrorState error={view.error} onRetry={() => void view.refetch()} />;
  if (!policy || !view.data) return <SkeletonBlock lines={8} label={t('app.loading')} />;
  const change = (next: Partial<Policy>) => { setDraft({ ...policy, ...next }); setServerErrors({}); };
  const maxRiskBound = deployment?.maxRisk;
  const minIsolation = deployment?.minimumIsolation;
  const list = (v: string[] | null | undefined) => (v ?? []).join('\n');
  const parseList = (text: string) => { const l = text.split(/[\n,]/).map((x) => x.trim()).filter(Boolean); return l.length > 0 ? l : null; };
  const blocked = Object.keys(errors).length > 0;
  // A second factor: the deployment may ask it of every workspace, which none lifts; the workspace may ask it of its own members.
  const factorBound = deployment?.requireSecondFactor === true;
  const factorAsked = factorBound || policy.access?.requireSecondFactor === true;
  // Saving would start asking it: the members who have none are refused from then on, and so is the person saving, when they have none.
  const factorStarts = factorAsked && effective?.requireSecondFactor !== true;
  const factorWarning = factorStarts && (
    <MessageBar intent="warning" layout="multiline">
      <MessageBarBody>
        {t('settings.policyPage.secondFactorStarts')}
        {!me.mfa.enrolled && <> <Text weight="semibold">{t('settings.policyPage.secondFactorSelf')}</Text> <RouterLink to="/me">{t('settings.policyPage.secondFactorSetUp')}</RouterLink></>}
      </MessageBarBody>
    </MessageBar>
  );

  return (
    <div className={styles.layout}>
      <form className={styles.sections} onSubmit={(e) => { e.preventDefault(); if (!blocked) void askPreview(); }} aria-label={t('settings.policy')}>
        <fieldset disabled={!canChange} style={{ border: 0, padding: 0, margin: 0, display: 'grid', gap: tokens.spacingVerticalL }}>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.models')}</Subtitle2>
            <Row label={t('settings.policyPage.connections')} bound={deployment?.permittedConnections ? deployment.permittedConnections.join(', ') : t('settings.policyPage.any')}
              inForce={effective?.permittedConnections ? effective.permittedConnections.join(', ') : t('settings.policyPage.any')}>
              <Textarea value={list(policy.models?.permittedConnections)} onChange={(_, d) => change({ models: { ...policy.models, permittedConnections: parseList(d.value) } })} />
            </Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.tools')}</Subtitle2>
            <Row label={t('settings.policyPage.maxRisk')} bound={maxRiskBound ? t(`catalogue.risk.${riskText(maxRiskBound)}`) : undefined} inForce={effective?.maxRisk ? t(`catalogue.risk.${riskText(effective.maxRisk)}`) : undefined}>
              <Select value={policy.tools?.maxRisk ?? ''} onChange={(_, d) => change({ tools: { ...policy.tools, maxRisk: d.value || null } })}>
                <option value="">{t('settings.policyPage.noNarrowing')}</option>
                {risks.map((r) => <option key={r} value={r} disabled={maxRiskBound !== undefined && risks.indexOf(r) > risks.indexOf(maxRiskBound as (typeof risks)[number])}>{t(`catalogue.risk.${riskText(r)}`)}</option>)}
              </Select>
            </Row>
            <Row label={t('settings.policyPage.hosts')} inForce={effective?.allowedHosts ? effective.allowedHosts.join(', ') : t('settings.policyPage.anyPublic')}>
              <Textarea value={list(policy.tools?.allowedHosts)} onChange={(_, d) => change({ tools: { ...policy.tools, allowedHosts: parseList(d.value) } })} />
            </Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.sandboxes')}</Subtitle2>
            <Row label={t('settings.policyPage.sandboxAllowed')} bound={deployment?.sandboxAllowed === false ? t('settings.policyPage.notAllowed') : undefined}>
              <Switch checked={policy.sandbox?.allowed !== false && deployment?.sandboxAllowed !== false} disabled={deployment?.sandboxAllowed === false}
                onChange={(_, d) => change({ sandbox: { ...policy.sandbox, allowed: d.checked } })} />
            </Row>
            <Row label={t('settings.policyPage.isolation')} bound={minIsolation} inForce={effective?.minimumIsolation}>
              <Select value={policy.sandbox?.minimumIsolation ?? ''} onChange={(_, d) => change({ sandbox: { ...policy.sandbox, minimumIsolation: d.value || null } })}>
                <option value="">{t('settings.policyPage.noNarrowing')}</option>
                {isolations.map((i) => <option key={i} value={i} disabled={minIsolation !== undefined && isolations.indexOf(i) < isolations.indexOf(minIsolation as (typeof isolations)[number])}>{t(`settings.policyPage.isolationOf.${i}`)}</option>)}
              </Select>
            </Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.limits')}</Subtitle2>
            {limitNames.map((name: LimitName) => {
              const bound = num(deployment?.limitCeiling?.[name]);
              const inForce = num(effective?.limitCeiling?.[name]);
              return (
                <Row key={name} label={t(`settings.policyPage.limit.${name}`)} bound={bound !== undefined ? String(bound) : undefined} inForce={inForce !== undefined && Number.isFinite(inForce) ? String(inForce) : undefined}
                  error={errors[`limitCeiling.${name}`]}>
                  <Input type="number" min={0} {...(bound !== undefined ? { max: bound } : {})} value={policy.limitCeiling?.[name] === null || policy.limitCeiling?.[name] === undefined ? '' : String(policy.limitCeiling[name])}
                    onChange={(_, d) => change({ limitCeiling: { ...policy.limitCeiling, [name]: d.value === '' ? null : Number(d.value) } })} />
                </Row>
              );
            })}
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.approvals')}</Subtitle2>
            {(['StateChanging', 'Destructive'] as const).map((r) => {
              const floor = effective?.approvals?.[r]?.required === true && deployment?.approvals?.[r]?.required === true;
              const rule = policy.approvals?.byRisk?.[r];
              return (
                <Row key={r} label={t('settings.policyPage.approvalFor', { risk: t(`catalogue.risk.${riskText(r)}`) })} bound={floor ? t('settings.policyPage.alwaysRequired') : undefined}>
                  <Switch checked={floor || rule?.required === true} disabled={floor}
                    onChange={(_, d) => change({ approvals: { byRisk: { ...policy.approvals?.byRisk, [r]: { ...rule, required: d.checked } } } })} />
                </Row>
              );
            })}
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.context')}</Subtitle2>
            <Row label={t('settings.policyPage.contextAllowed')} bound={deployment?.contextAllowed === false ? t('settings.policyPage.notAllowed') : undefined}>
              <Switch checked={policy.context?.allowed !== false && deployment?.contextAllowed !== false} disabled={deployment?.contextAllowed === false}
                onChange={(_, d) => change({ context: { ...policy.context, allowed: d.checked } })} />
            </Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.publishing')}</Subtitle2>
            <Row label={t('settings.policyPage.secondApprover')}>
              <Switch checked={policy.publishing?.secondApprover === true} onChange={(_, d) => change({ publishing: { ...policy.publishing, secondApprover: d.checked } })} />
            </Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.content')}</Subtitle2>
            <Row label={t('settings.policyPage.captureContent')} bound={deployment?.captureContent === false ? t('settings.policyPage.notAllowed') : undefined}>
              <Switch checked={policy.captureContent !== false && deployment?.captureContent !== false} disabled={deployment?.captureContent === false} onChange={(_, d) => change({ captureContent: d.checked })} />
            </Row>
            <Row label={t('settings.policyPage.testsObeyPolicy')}><Switch checked={policy.testsObeyPolicy !== false} onChange={(_, d) => change({ testsObeyPolicy: d.checked })} /></Row>
            <Row label={t('settings.policyPage.buildersDecideTests')}><Switch checked={policy.buildersMayDecideOwnTests !== false} onChange={(_, d) => change({ buildersMayDecideOwnTests: d.checked })} /></Row>
          </Card>
          <Card className={styles.card}>
            <Subtitle2 as="h2">{t('settings.policyPage.access')}</Subtitle2>
            <Row label={t('settings.policyPage.secondFactor')} bound={factorBound ? t('settings.policyPage.alwaysRequired') : undefined}
              inForce={t(effective?.requireSecondFactor === true ? 'settings.policyPage.required' : 'settings.policyPage.notRequired')}>
              <Switch checked={factorAsked} disabled={factorBound} onChange={(_, d) => change({ access: { ...policy.access, requireSecondFactor: d.checked } })} />
            </Row>
            <Caption1>{t('settings.policyPage.secondFactorHint')}</Caption1>
            {factorWarning}
          </Card>
        </fieldset>
        {save.error && !isApiError(save.error, 'studio.policy.exceeds_deployment') && (
          <ErrorState error={save.error} compact onRetry={() => { setDraft(null); save.reset(); void view.refetch(); }} />
        )}
        {canChange && (
          <div className={styles.actions}>
            <Button type="submit" appearance="primary" disabled={!draft || blocked || save.isPending}>{t('settings.policyPage.save')}</Button>
            <Button disabled={!draft} onClick={() => { setDraft(null); setServerErrors({}); }}>{t('settings.policyPage.discard')}</Button>
          </div>
        )}
      </form>
      <aside className={styles.sections}>
        <Card className={styles.card} role="region" aria-label={t('settings.policyPage.components')}>
          <Subtitle2 as="h2">{t('settings.policyPage.components')}</Subtitle2>
          <ul className={styles.list}>
            {(view.data.projection ?? []).map((p) => (
              <li key={p.target} className={styles.item}>
                <Text>{p.target}</Text>
                {p.state === 'applied' ? <StatusBadge status="active" label={t('settings.workspacePage.inEffect')} /> : <span><StatusBadge status="notInEffect" /> {p.lastError && <Caption1 block>{p.lastError}</Caption1>}</span>}
              </li>
            ))}
          </ul>
        </Card>
        {canChange && (
          <Card className={styles.card} role="region" aria-label={t('settings.policyPage.history')}>
            <Subtitle2 as="h2">{t('settings.policyPage.history')}</Subtitle2>
            <ol className={styles.list}>
              {(history.data ?? []).map((h, i, all) => {
                const before = all[i + 1];
                const paths = before ? changedPaths(before.policy, h.policy) : [];
                return (
                  <li key={String(h.version)}>
                    <Text weight="semibold">{t('settings.policyPage.version', { version: String(h.version), name: h.changedBy, when: formatRelative(h.changedAt) })}</Text>
                    {paths.length > 0 && <Caption1 block>{t('settings.policyPage.changed', { paths: paths.join(', ') })}</Caption1>}
                  </li>
                );
              })}
            </ol>
          </Card>
        )}
      </aside>
      <ConfirmDialog open={preview !== null} title={t('settings.policyPage.confirmTitle')} confirmLabel={t('settings.policyPage.save')} onClose={() => setPreview(null)}
        onConfirm={async () => { await save.mutateAsync().catch(() => undefined); }}>
        {preview && preview.length > 0 ? (
          <>
            <Text>{t('settings.policyPage.affects', { count: preview.length })}</Text>
            <ul aria-label={t('settings.policyPage.affected')}>{preview.map((a) => <li key={`${a.app}-${a.version}`}><Text>{t('settings.policyPage.affectedApp', { app: a.app, version: String(a.version), rule: a.rule })}</Text></li>)}</ul>
          </>
        ) : <Text>{t('settings.policyPage.affectsNone')}</Text>}
        {factorWarning}
      </ConfirmDialog>
    </div>
  );
}
