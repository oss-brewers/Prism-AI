// The launcher's snippet (T9.2; design 06, section 7.1; design 12, section 6.5): the script tag a site puts on its page to get a button that
// opens the chat app in a frame of Studio's embedded page. Its attributes are the ones Studio's launcher script reads: data-token, the embed
// token (the site must be one of the token's); data-title, the button's words; and optionally data-position ("left") and data-open ("true").
// The integrity hash is the one Studio serves for the script's exact bytes, so a browser refuses a script that is not Studio's. An embed token
// is shown once, when it is made: there the snippet carries it; elsewhere it carries a placeholder for the person to replace.
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api } from '@/api/client';
import { key, outsideWorkspace } from '@/api/keys';
import { CodeBlock } from '@/ui/CodeBlock';
import { Caption1, makeStyles, Text, tokens } from '@/ui/primitives';
import { ErrorState, SkeletonBlock } from '@/ui/States';

const useStyles = makeStyles({
  root: { display: 'grid', gap: tokens.spacingVerticalXS, minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** What stands for the token where its value is not known any more. */
export const tokenPlaceholder = '<embed-token>';

const attribute = (value: string) => value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

/** The script tag, as Studio's launcher expects it: loaded from Studio's own origin, which is where it opens the embedded page. An attribute
 *  to a line, so that the token's line shows without scrolling. */
export function launcherSnippet(origin: string, launcher: { src: string; integrity: string }, token: string, title: string): string {
  return [
    `<script src="${origin}${launcher.src}"`,
    `  integrity="${launcher.integrity}"`,
    '  crossorigin="anonymous"',
    `  data-token="${token === tokenPlaceholder ? token : attribute(token)}"`,
    `  data-title="${attribute(title)}"`,
    '  async></script>',
  ].join('\n');
}

export function LauncherSnippet({ title, token }: { /** The button's words: the app's name. */ title: string; /** The token's value, while it is known. */ token?: string }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const launcher = useQuery({
    queryKey: key(outsideWorkspace, 'embed-tokens', 'launcher'),
    queryFn: async ({ signal }) => (await api.GET('/api/v1/public/launcher', { signal })).data!,
    staleTime: 5 * 60_000,
  });
  return (
    <div className={styles.root} role="group" aria-label={t('apps.access.launcher.title')}>
      <Text weight="semibold">{t('apps.access.launcher.title')}</Text>
      <Caption1 className={styles.muted}>{token === undefined ? t('apps.access.launcher.withPlaceholder', { placeholder: tokenPlaceholder }) : t('apps.access.launcher.withToken')}</Caption1>
      {launcher.error ? <ErrorState error={launcher.error} onRetry={() => void launcher.refetch()} compact />
        : !launcher.data ? <SkeletonBlock lines={2} label={t('app.loading')} />
          : <CodeBlock code={launcherSnippet(window.location.origin, launcher.data, token ?? tokenPlaceholder, title)} language="html" />}
      <Caption1 className={styles.muted}>{t('apps.access.launcher.options')}</Caption1>
    </div>
  );
}
