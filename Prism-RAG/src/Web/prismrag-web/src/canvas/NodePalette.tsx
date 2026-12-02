import { Button, Checkbox, Input, Text, makeStyles, tokens } from '@fluentui/react-components';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useShallow } from 'zustand/react/shallow';

import { compatible, exhaustedTypes, inputPort, outputPorts } from './catalogue';
import { useCanvas, useCanvasStoreApi } from './canvasStore';
import { beginType, defaultPort, type CanvasKind, type NodeType, type StepNode } from './document';

const useStyles = makeStyles({
  palette: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS, minWidth: '200px' },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    margin: 0,
    padding: 0,
    listStyle: 'none',
  },
  item: { justifyContent: 'flex-start', width: '100%' },
});

/** Where a node added from the palette goes: after an output port, into a container, at a place. */
export interface PaletteTarget {
  readonly from?: { readonly source: string; readonly port?: string };
  readonly parentId?: string;
  readonly position?: { readonly x: number; readonly y: number };
}

/**
 * The node types the palette offers (design 08, section 4.3): those of the canvas's catalogue not used up (one Begin;
 * in a pipeline one Parser, one chunker and one Indexer, FR-ING-020). From an output port, only the types a node of
 * which that port can connect to: never Begin, and only an input that takes the port's kind of value.
 */
export function paletteTypes(
  catalogue: ReadonlyMap<string, NodeType>,
  kind: CanvasKind,
  present: readonly string[],
  source?: StepNode,
  fromPort?: string,
  parentId?: string,
): NodeType[] {
  const exhausted = exhaustedTypes(kind, present);
  const port = source
    ? outputPorts(catalogue.get(source.data.nodeType), source.data.config).find(
        (candidate) => candidate.name === (fromPort ?? defaultPort),
      )
    : undefined;
  const inside = parentId ?? source?.parentId;
  return [...catalogue.values()]
    .filter((type) => !exhausted(type.typeId))
    .filter((type) => !(type.typeId === beginType && (source !== undefined || inside !== undefined)))
    .filter((type) => !port || compatible(port.dataType, inputPort(type).dataType))
    .sort((left, right) => left.displayName.localeCompare(right.displayName));
}

interface NodePaletteProps {
  readonly target?: PaletteTarget;
  /** Where a node goes when the target names no place: the middle of what the canvas shows. */
  readonly place?: () => { readonly x: number; readonly y: number } | undefined;
  /** Called with the id of the node added, so that a menu can close. */
  readonly onAdded?: (id: string) => void;
}

/**
 * The palette of node types, from the catalogue: a filter and a button per type. As the menu of an output handle it
 * offers only the types that can follow that port, and the node it adds is connected from it.
 */
export function NodePalette({ target = {}, place, onAdded }: NodePaletteProps) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const catalogue = useCanvas((state) => state.catalogue);
  const kind = useCanvas((state) => state.kind);
  // The palette reads the types on the canvas and the node it follows, so a node that moves does not render it.
  const present = useCanvas(useShallow((state) => state.nodes.map((node) => node.data.nodeType)));
  const source = useCanvas((state) =>
    target.from ? state.nodes.find((node) => node.id === target.from?.source) : undefined,
  );
  // From the sidebar, a node added follows the selected node, connected from it: the keyboard's way to build a chain.
  const focused = useCanvas((state) => (target.from ? null : state.focusedId));
  const [follow, setFollow] = useState(true);
  const after = target.from ?? (follow && focused !== null ? { source: focused } : undefined);
  const [filter, setFilter] = useState('');
  const types = useMemo(
    () => paletteTypes(catalogue, kind, present, source, target.from?.port, target.parentId),
    [catalogue, kind, present, source, target.from?.port, target.parentId],
  );
  const shown = types.filter((type) =>
    `${type.displayName} ${type.typeId}`.toLowerCase().includes(filter.trim().toLowerCase()),
  );

  return (
    <section className={styles.palette} aria-label={target.from ? t('palette.after') : t('palette.title')}>
      <Input
        aria-label={t('palette.filter')}
        placeholder={t('palette.filter')}
        value={filter}
        onChange={(_, data) => {
          setFilter(data.value);
        }}
      />
      {target.from ? null : (
        <Checkbox
          label={t('palette.follow')}
          checked={follow}
          onChange={(_, data) => {
            setFollow(data.checked === true);
          }}
        />
      )}
      {shown.length === 0 ? <Text>{t('palette.none')}</Text> : null}
      <ul className={styles.list}>
        {shown.map((type) => (
          <li key={type.typeId}>
            <Button
              className={styles.item}
              appearance="subtle"
              title={type.description ?? undefined}
              onClick={() => {
                const position = target.position ?? (after ? undefined : place?.());
                const id = store.getState().addNode(type.typeId, {
                  ...(after ? { from: after } : {}),
                  ...(target.parentId ? { parentId: target.parentId } : {}),
                  ...(position ? { position } : {}),
                });
                if (id) {
                  onAdded?.(id);
                }
              }}
            >
              {type.displayName}
            </Button>
          </li>
        ))}
      </ul>
    </section>
  );
}
