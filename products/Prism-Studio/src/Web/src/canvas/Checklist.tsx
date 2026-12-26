// The checklist (design 12, section 6.4; STU-CNV-4; L10, section 6.8): every finding, grouped by node, each selecting its node when chosen.
// The client's findings (passes 1 to 4) and the server's (passes 5 to 7) while their hash is the saved one; "checking" otherwise.
import { CheckmarkCircleRegular, ErrorCircleRegular, InfoRegular, WarningRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { Button, Caption1, makeStyles, Text, tokens } from '@/ui/primitives';
import type { CanvasFinding } from './validation/validate';
import { rules } from './validation/rules';
import { useCanvas, useCanvasStore } from './store';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalS, padding: tokens.spacingHorizontalM },
  list: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', gap: tokens.spacingVerticalXXS },
  item: { width: '100%', justifyContent: 'flex-start', textAlign: 'start', gap: tokens.spacingHorizontalS },
  error: { color: tokens.colorPaletteRedForeground1 },
  warning: { color: tokens.colorPaletteMarigoldForeground2 },
  ok: { color: tokens.colorPaletteGreenForeground1, display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** A finding in words: the client's text for a rule it knows; for one only the server knows (passes 5 to 7), the server's own message. */
export function messageOf(t: (key: never, values?: Record<string, string>) => string, finding: CanvasFinding & { message?: string }): string {
  const rule = rules[finding.code];
  return rule ? t(rule.text as never, finding.arguments ?? {}) : finding.message || finding.code;
}

export function Checklist({ savedHash }: { savedHash: string | undefined }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const findings = useCanvas((s) => s.findings);
  const server = useCanvas((s) => s.serverFindings);
  const nodes = useCanvas((s) => s.nodes);
  const { select, openConfig, focus } = useCanvasStore().getState();
  // The server's passes repeat the client's 1 to 4; only what the client did not find is added.
  const fromServer = (server && server.forHash === savedHash ? server.items : [])
    .filter((s) => !findings.some((c) => c.code === s.code && c.nodeId === s.nodeId && c.pointer === s.pointer));
  const all = [...findings, ...fromServer];
  const nameOf = (id: string | undefined) => (id === undefined ? t('canvas.checklist.design') : nodes.find((n) => n.id === id)?.data.node.name ?? id);
  const pick = (f: CanvasFinding) => {
    if (f.nodeId === undefined || !nodes.some((n) => n.id === f.nodeId)) return;
    select([f.nodeId]);
    focus(f.nodeId);
    openConfig(f.nodeId);
  };
  const icon = (f: CanvasFinding) => (f.severity === 'error' ? <ErrorCircleRegular className={styles.error} aria-hidden /> : f.severity === 'warning' ? <WarningRegular className={styles.warning} aria-hidden /> : <InfoRegular aria-hidden />);
  return (
    <section className={styles.root} aria-label={t('canvas.checklist.title')}>
      {all.length === 0 ? (
        <Text className={styles.ok}><CheckmarkCircleRegular aria-hidden />{t('canvas.checklist.clear')}</Text>
      ) : (
        <ul className={styles.list}>
          {all.map((f, i) => (
            <li key={`${f.code}-${f.nodeId ?? ''}-${f.pointer ?? ''}-${i}`}>
              <Button className={styles.item} appearance="subtle" icon={icon(f)} onClick={() => pick(f)}>
                <span>
                  <Text weight="semibold">{nameOf(f.nodeId)}</Text>{' '}
                  <Text>{messageOf(t as never, f)}</Text>{' '}
                  <Caption1 className={styles.muted}>{f.code}</Caption1>
                </span>
              </Button>
            </li>
          ))}
        </ul>
      )}
      {server !== null && server.forHash !== savedHash && <Caption1 className={styles.muted}>{t('canvas.checklist.checking')}</Caption1>}
    </section>
  );
}
