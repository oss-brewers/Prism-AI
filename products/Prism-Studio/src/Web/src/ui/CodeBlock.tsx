// A block of code (L10, section 4): shown at once as plain text, then highlighted when the highlighter has loaded; in the high-contrast theme
// it stays plain, in the system's colours. A copy button; the region scrolls on its own rather than the page.
import { Button, Caption1, makeStyles, tokens, Tooltip } from '@fluentui/react-components';
import { CheckmarkRegular, CopyRegular } from '@fluentui/react-icons';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useThemeMode } from './StudioProvider';

const useStyles = makeStyles({
  root: {
    position: 'relative', borderRadius: tokens.borderRadiusMedium, border: `1px solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground3, minWidth: 0,
  },
  bar: {
    display: 'flex', alignItems: 'center', justifyContent: 'space-between', paddingInline: tokens.spacingHorizontalS,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, minHeight: '32px',
  },
  body: {
    margin: 0, padding: tokens.spacingHorizontalM, overflowX: 'auto', fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase300,
    '& pre': { margin: 0, backgroundColor: 'transparent !important', fontFamily: 'inherit' },
  },
});

export function CodeBlock({ code, language = '' }: { code: string; language?: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const mode = useThemeMode();
  const [highlighted, setHighlighted] = useState<{ key: string; node: ReactNode } | null>(null);
  const [copied, setCopied] = useState(false);
  const wanted = `${mode}|${language}|${code}`;

  useEffect(() => {
    if (mode === 'high-contrast' || language === '') return undefined;
    let live = true;
    import('./highlight')
      .then((m) => m.highlight(code, language, mode === 'dark'))
      .then((node) => { if (live && node !== undefined) setHighlighted({ key: wanted, node }); })
      .catch(() => undefined);
    return () => { live = false; };
  }, [code, language, mode, wanted]);

  const shown = highlighted?.key === wanted ? highlighted.node : <pre><code>{code}</code></pre>;

  return (
    <div className={styles.root}>
      <div className={styles.bar}>
        <Caption1>{language === '' ? t('code.plain') : language}</Caption1>
        <Tooltip content={copied ? t('common.copied') : t('code.copy')} relationship="label">
          <Button appearance="subtle" size="small" icon={copied ? <CheckmarkRegular /> : <CopyRegular />}
            onClick={() => { void navigator.clipboard?.writeText(code).then(() => setCopied(true), () => setCopied(false)); }} />
        </Tooltip>
      </div>
      <div className={styles.body} tabIndex={0} role="region" aria-label={t('code.region', { language: language === '' ? t('code.plain') : language })}>
        {shown}
      </div>
    </div>
  );
}
