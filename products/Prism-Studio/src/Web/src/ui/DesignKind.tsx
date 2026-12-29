// Each kind of design has an icon and a hue used consistently (design 12, section 11): agent, team, flow, context layer.
import { makeStyles, tokens } from '@fluentui/react-components';
import { BotRegular, DatabaseMultipleRegular, FlowRegular, PeopleTeamRegular, type FluentIcon } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import type { DesignKind } from '@/api/pending';
import type { TextKey } from '@/i18n/i18n';

export const kindVisuals: Readonly<Record<DesignKind, { icon: FluentIcon; text: TextKey; colour: string }>> = {
  agent: { icon: BotRegular, text: 'kind.agent', colour: tokens.colorBrandForeground1 },
  team: { icon: PeopleTeamRegular, text: 'kind.team', colour: tokens.colorPaletteTealForeground2 },
  flow: { icon: FlowRegular, text: 'kind.flow', colour: tokens.colorPaletteDarkOrangeForeground2 },
  context: { icon: DatabaseMultipleRegular, text: 'kind.context', colour: tokens.colorPaletteGreenForeground2 },
};

const useStyles = makeStyles({
  root: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS },
  icon: { fontSize: '20px' },
});

/** The kind's icon, and its word unless `iconOnly`, in which case the word is the icon's accessible name. */
export function DesignKindLabel({ kind, iconOnly = false }: { kind: DesignKind; iconOnly?: boolean }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const visual = kindVisuals[kind];
  const Icon = visual.icon;
  return (
    <span className={styles.root}>
      <Icon className={styles.icon} style={{ color: visual.colour }} aria-label={iconOnly ? t(visual.text) : undefined} aria-hidden={!iconOnly} role={iconOnly ? 'img' : undefined} />
      {!iconOnly && <span>{t(visual.text)}</span>}
    </span>
  );
}
