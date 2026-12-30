// What uses a thing of the catalogue, as links (design 12, section 5.4: a confirmation names what stops working). The server names a design's
// draft as `solution/design`, a published version as `solution/design@number` and an app by its slug; each is shown as the server wrote it
// and opens the design or the app. A name that is not in that form stays text.
import { Fragment } from 'react';
import { Link as RouterLink } from 'react-router';

/** The names of a comma-separated detail of a problem (`details.versions`): none when the detail is absent or empty. */
export function namesOf(detail: string | undefined): string[] {
  return (detail ?? '').split(',').map((name) => name.trim()).filter((name) => name !== '');
}

/** Where a draft (`solution/design`) or a version (`solution/design@number`) is opened: its design's page; nothing for another form. */
export function designHref(workspace: string, name: string): string | undefined {
  const found = /^([^/@\s]+)\/([^/@\s]+)(?:@\d+)?$/.exec(name);
  return found ? `/w/${workspace}/solutions/${encodeURIComponent(found[1]!)}/designs/${encodeURIComponent(found[2]!)}` : undefined;
}

function Links({ items, href }: { items: readonly string[]; href: (name: string) => string | undefined }) {
  return (
    <>
      {items.map((name, i) => {
        const to = href(name);
        return <Fragment key={name}>{i > 0 && ', '}{to ? <RouterLink to={to}>{name}</RouterLink> : name}</Fragment>;
      })}
    </>
  );
}

/** Drafts and versions, each a link to its design. */
export function DesignLinks({ workspace, items }: { workspace: string; items: readonly string[] }) {
  return <Links items={items} href={(name) => designHref(workspace, name)} />;
}

/** Apps by their slugs, each a link to the app. */
export function AppLinks({ workspace, items }: { workspace: string; items: readonly string[] }) {
  return <Links items={items} href={(name) => (/^[^/\s]+$/.test(name) ? `/w/${workspace}/apps/${encodeURIComponent(name)}` : undefined)} />;
}
