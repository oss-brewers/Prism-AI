// The workspace's own cap on tokens and cost (design 12, section 6.9; STU-OPS-2): within the operator's assignment, which is shown beside each
// field; a value above it is refused here as the server refuses it (studio.policy.exceeds_deployment). An empty field is no cap of the
// workspace's own; 0 stops every call. The cap is a route of its own, so it has its own Save, apart from the model settings' form it sits in.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key } from '@/api/keys';
import type { components } from '@/api/schema.gen';
import { fieldProblems } from '@/forms/serverErrors';
import { formatCurrency, formatNumber } from '@/lib/format';
import { Button, Caption1, Field, Input, makeStyles, Subtitle2, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';
import { useNotify } from '@/ui/Toaster';

const useStyles = makeStyles({
  group: { display: 'grid', gap: tokens.spacingVerticalS, borderTopWidth: '1px', borderTopStyle: 'solid', borderTopColor: tokens.colorNeutralStroke2, paddingBlockStart: tokens.spacingVerticalM },
  pair: { display: 'grid', gap: tokens.spacingHorizontalM, gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))' },
  row: { display: 'flex', gap: tokens.spacingHorizontalS },
});

type Limits = components['schemas']['ModelQuotaLimits'];

/** The kinds of quota in the order the server shows them (ModelSettingsService.QuotaKinds), each a whole number of tokens or an amount. */
export const quotaKinds = ['tokensPerDay', 'tokensPerMonth', 'costPerDay', 'costPerMonth'] as const;
type QuotaKind = (typeof quotaKinds)[number];
const isCost = (kind: QuotaKind) => kind.startsWith('cost');

type Form = Record<QuotaKind, string>;

function formOf(cap: Limits | null | undefined): Form {
  return Object.fromEntries(quotaKinds.map((k) => [k, cap?.[k] != null ? String(cap[k]) : ''])) as Form;
}

const limitOf = (limits: Limits | undefined, kind: QuotaKind) => (limits?.[kind] != null ? Number(limits[kind]) : undefined);

export function QuotaEditor({ ws }: { ws: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const client = useQueryClient();
  const notify = useNotify();
  const quotas = useQuery({
    queryKey: key(ws, 'models', 'quotas'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/workspaces/{workspace}/models/quotas', { signal, params: { path: { workspace: ws } } })).data!,
  });
  const [draft, setDraft] = useState<Form | null>(null);
  const [tried, setTried] = useState(false);
  const current = draft ?? formOf(quotas.data?.workspace);
  const currency = quotas.data?.currency ?? 'USD';
  const show = (kind: QuotaKind, n: number) => (isCost(kind) ? formatCurrency(n, currency) : formatNumber(n));
  const errorOf = (kind: QuotaKind): string | undefined => {
    const text = current[kind].trim();
    if (text === '') return undefined;
    const n = Number(text);
    if (!Number.isFinite(n) || n < 0 || (!isCost(kind) && !Number.isInteger(n))) return isCost(kind) ? t('catalogue.quotas.amountRule') : t('catalogue.quotas.wholeRule');
    const allowed = limitOf(quotas.data?.operator, kind);
    return allowed !== undefined && n > allowed ? t('catalogue.quotas.aboveOperator', { limit: show(kind, allowed) }) : undefined;
  };
  const save = useMutation({
    mutationFn: async () => {
      const body = Object.fromEntries(quotaKinds.map((k) => [k, current[k].trim() === '' ? null : Number(current[k])])) as Limits;
      return (await api.PUT('/api/v1/workspaces/{workspace}/models/quotas', { params: { path: { workspace: ws } }, body })).data!;
    },
    onSuccess: (saved) => {
      client.setQueryData(key(ws, 'models', 'quotas'), saved);
      // The settings show the quotas in force, which the cap lowers.
      void client.invalidateQueries({ queryKey: key(ws, 'models', 'settings') });
      setDraft(null);
      setTried(false);
      notify.success(t('catalogue.quotas.saved'));
    },
  });
  if (quotas.isPending) return <SkeletonBlock lines={3} label={t('app.loading')} />;
  if (quotas.error) return <ErrorState error={quotas.error} compact onRetry={() => void quotas.refetch()} />;
  const problems = fieldProblems(save.error);
  const valid = quotaKinds.every((k) => errorOf(k) === undefined);
  const placed = problems.length > 0 && problems.every((p) => (quotaKinds as readonly string[]).includes(p.field));
  const submit = () => { setTried(true); if (valid) save.mutate(); };
  return (
    // Not a form of its own (it sits in the settings' form): Enter in a field saves the cap instead of the settings.
    <div className={styles.group} role="group" aria-label={t('catalogue.quotas.title')}
      onKeyDown={(e) => { if (e.key === 'Enter' && e.target instanceof HTMLInputElement) { e.preventDefault(); submit(); } }}>
      <Subtitle2 as="h3">{t('catalogue.quotas.title')}</Subtitle2>
      <Caption1>{t('catalogue.quotas.hint')}</Caption1>
      <div className={styles.pair}>
        {quotaKinds.map((kind) => {
          const allowed = limitOf(quotas.data.operator, kind);
          return (
            <Field key={kind} label={t(`catalogue.quotas.kind.${kind}`, { currency })}
              hint={allowed !== undefined ? t('catalogue.quotas.operatorAllows', { limit: show(kind, allowed) }) : t('catalogue.quotas.operatorNone')}
              validationMessage={(tried ? errorOf(kind) : undefined) ?? problems.find((p) => p.field === kind)?.message ?? null}>
              {/* No min, max or step: the settings' form around it would refuse its own submit on them. The rules are checked here instead. */}
              <Input type="number" inputMode={isCost(kind) ? 'decimal' : 'numeric'} value={current[kind]}
                onChange={(_, d) => setDraft({ ...current, [kind]: d.value })} />
            </Field>
          );
        })}
      </div>
      {save.error && !placed && <ErrorState error={save.error} compact />}
      <div className={styles.row}>
        <Button appearance="primary" disabled={!draft || save.isPending} onClick={submit}>{t('catalogue.quotas.save')}</Button>
        <Button disabled={!draft || save.isPending} onClick={() => { setDraft(null); setTried(false); save.reset(); }}>{t('catalogue.quotas.discard')}</Button>
      </div>
    </div>
  );
}
