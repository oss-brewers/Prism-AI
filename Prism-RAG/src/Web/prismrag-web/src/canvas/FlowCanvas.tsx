import { Button, makeStyles, tokens } from '@fluentui/react-components';
import {
  Background,
  Controls,
  MiniMap,
  ReactFlow,
  useReactFlow,
  type Connection,
  type Edge,
  type NodeTypes,
  type OnConnectEnd,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';

import { useCanvas, useCanvasStoreApi } from './canvasStore';
import { checkConnection } from './connection';
import type { LinkEdge, StepNode } from './document';
import { handleCanvasKey } from './keyboard';
import { ContainerCard, StepCard } from './NodeCard';
import { NodePalette, type PaletteTarget } from './NodePalette';

// Declared once, outside the component: a new object on every render would make the library rebuild every node.
/** How long the view takes to move to the node in focus, in milliseconds. */
const moveDuration = 150;

const nodeTypes: NodeTypes = { step: StepCard, container: ContainerCard };

const useStyles = makeStyles({
  surface: {
    position: 'relative',
    height: '100%',
    minHeight: '480px',
    outline: 'none',
    ':focus-visible': { boxShadow: `inset 0 0 0 2px ${tokens.colorStrokeFocus2}` },
  },
  connecting: { cursor: 'crosshair' },
  status: {
    position: 'absolute',
    left: tokens.spacingHorizontalM,
    bottom: tokens.spacingVerticalM,
    zIndex: 5,
    padding: `${tokens.spacingVerticalXXS} ${tokens.spacingHorizontalS}`,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    boxShadow: tokens.shadow4,
  },
  menu: {
    position: 'absolute',
    zIndex: 20,
    maxHeight: '320px',
    overflowY: 'auto',
    padding: tokens.spacingHorizontalS,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: tokens.shadow16,
  },
});

/** The live region of the canvas: what a screen reader is told after each action. */
function Announcer({ className }: { readonly className: string }) {
  const { t } = useTranslation('canvas');
  const announcement = useCanvas((state) => state.announcement);
  // The store announces by key, known when it runs: each is a key of the canvas's resources under `announce`, and its
  // values are the key's interpolations, which the typed signature cannot follow.
  const announce = t as unknown as (key: string, values: Readonly<Record<string, string>>) => string;
  const text = announcement ? announce(`announce.${announcement.key}`, announcement.values ?? {}) : '';
  return (
    <div className={className} role="status" aria-live="polite" data-testid="canvas-status">
      {text}
    </div>
  );
}

interface FlowCanvasProps {
  readonly label: string;
  /** Called once the library has measured the nodes, for the performance journey. */
  readonly onReady?: () => void;
}

/**
 * The graph surface (design 08, section 4.3), controlled by the editor's store: custom node types drawn from the
 * catalogue, typed handles whose connections are checked before they are made, containers that confine their children,
 * pan and zoom, a minimap, zoom to fit and the editor's own keyboard model. A connection dropped on the empty canvas
 * opens the add menu of its port, which offers only the node types that may follow it.
 */
export function FlowCanvas({ label, onReady }: FlowCanvasProps) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const store = useCanvasStoreApi();
  const nodes = useCanvas((state) => state.nodes);
  const stored = useCanvas((state) => state.edges);
  const nodeNames = useCanvas((state) => state.nodes);
  // Each edge is named by the nodes it joins, in the user's language; the library's own name is English.
  const edges = useMemo(() => {
    const names = new Map(nodeNames.map((node) => [node.id, node.data.name ?? node.id]));
    return stored.map((edge) => ({
      ...edge,
      ariaLabel: t('canvas.edge', {
        from: names.get(edge.source) ?? edge.source,
        to: names.get(edge.target) ?? edge.target,
      }),
    }));
  }, [stored, nodeNames, t]);
  // The library's controls and descriptions, in the user's language.
  const ariaLabelConfig = useMemo(
    () => ({
      'node.a11yDescription.default': t('canvas.a11y.node'),
      'node.a11yDescription.keyboardDisabled': t('canvas.a11y.node'),
      'edge.a11yDescription.default': t('canvas.a11y.edge'),
      'controls.ariaLabel': t('canvas.a11y.controls'),
      'controls.zoomIn.ariaLabel': t('canvas.a11y.zoomIn'),
      'controls.zoomOut.ariaLabel': t('canvas.a11y.zoomOut'),
      'controls.fitView.ariaLabel': t('canvas.a11y.fitView'),
      'controls.interactive.ariaLabel': t('canvas.a11y.interactive'),
      'minimap.ariaLabel': t('canvas.minimap'),
      'handle.ariaLabel': t('canvas.a11y.handle'),
    }),
    [t],
  );
  const onNodesChange = useCanvas((state) => state.onNodesChange);
  const onEdgesChange = useCanvas((state) => state.onEdgesChange);
  const connecting = useCanvas((state) => state.connectingFrom !== null);
  const focusedId = useCanvas((state) => state.focusedId);
  const flow = useReactFlow<StepNode, LinkEdge>();
  const [menu, setMenu] = useState<{ x: number; y: number; target: PaletteTarget } | undefined>();

  const isValidConnection = useCallback(
    (connection: Connection | Edge) => {
      const state = store.getState();
      return checkConnection(state.nodes, state.edges, state.catalogue, {
        source: connection.source,
        target: connection.target,
        sourceHandle: connection.sourceHandle ?? null,
      }).ok;
    },
    [store],
  );

  const onConnect = useCallback(
    (connection: Connection) => {
      store.getState().connect({
        source: connection.source,
        target: connection.target,
        sourceHandle: connection.sourceHandle ?? null,
      });
    },
    [store],
  );

  // A connection dropped where there is no node asks what to add there, connected from its port.
  const onConnectEnd = useCallback<OnConnectEnd>(
    (event, connection) => {
      if (connection.toNode !== null || connection.fromNode === null) {
        return;
      }

      const point = 'changedTouches' in event ? event.changedTouches[0] : event;
      if (!point) {
        return;
      }

      const bounds = (event.target as Element | null)?.closest('.react-flow')?.getBoundingClientRect();
      setMenu({
        x: point.clientX - (bounds?.left ?? 0),
        y: point.clientY - (bounds?.top ?? 0),
        target: {
          from: {
            source: connection.fromNode.id,
            ...(connection.fromHandle.id ? { port: connection.fromHandle.id } : {}),
          },
          position: flow.screenToFlowPosition({ x: point.clientX, y: point.clientY }),
        },
      });
    },
    [flow],
  );

  // The focused node is kept in view as the keyboard moves the focus. While the view is still moving to the last one, where
  // it is now says nothing about where it will be, so it is sent to the new one.
  const movingUntil = useRef(0);
  useEffect(() => {
    if (focusedId === null) {
      return;
    }

    const node = flow.getInternalNode(focusedId);
    if (node) {
      const { x, y } = node.internals.positionAbsolute;
      const width = node.measured.width ?? 0;
      const height = node.measured.height ?? 0;
      const view = flow.getViewport();
      const pane = document.querySelector('.react-flow')?.getBoundingClientRect();
      const left = x * view.zoom + view.x;
      const top = y * view.zoom + view.y;
      if (
        pane &&
        (performance.now() < movingUntil.current ||
          left < 0 ||
          top < 0 ||
          left + width * view.zoom > pane.width ||
          top + height * view.zoom > pane.height)
      ) {
        movingUntil.current = performance.now() + moveDuration;
        void flow.setCenter(x + width / 2, y + height / 2, { zoom: view.zoom, duration: moveDuration });
      }
    }
  }, [flow, focusedId]);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    // Keys typed in a field of the canvas, such as the add menu's filter, are that field's.
    if (event.target !== event.currentTarget) {
      return;
    }

    if (menu && event.key === 'Escape') {
      setMenu(undefined);
      event.preventDefault();
      return;
    }

    handleCanvasKey(store, event);
  };

  return (
    <div
      className={connecting ? `${styles.surface} ${styles.connecting}` : styles.surface}
      role="application"
      aria-label={label}
      aria-roledescription={t('canvas.role')}
      tabIndex={0}
      onKeyDown={onKeyDown}
      data-testid="flow-canvas"
    >
      <ReactFlow<StepNode, LinkEdge>
        nodes={nodes}
        edges={edges}
        ariaLabelConfig={ariaLabelConfig}
        nodeTypes={nodeTypes}
        onNodesChange={onNodesChange}
        onEdgesChange={onEdgesChange}
        onConnect={onConnect}
        onConnectEnd={onConnectEnd}
        isValidConnection={isValidConnection}
        onNodeClick={(_, node) => {
          store.getState().focus(node.id);
        }}
        onNodeDoubleClick={(_, node) => {
          store.getState().openConfig(node.id);
        }}
        onPaneClick={() => {
          setMenu(undefined);
        }}
        onInit={() => {
          // Two frames after the library is ready, the nodes are measured and painted.
          requestAnimationFrame(() => requestAnimationFrame(() => onReady?.()));
        }}
        fitView
        minZoom={0.05}
        // The editor owns the keyboard: the library's would move a node on a bare arrow key and delete on its own.
        disableKeyboardA11y
        deleteKeyCode={null}
        selectionKeyCode="Shift"
        multiSelectionKeyCode={['Meta', 'Control']}
        onlyRenderVisibleElements
      >
        <Background />
        <Controls showInteractive={false} />
        <MiniMap pannable zoomable ariaLabel={t('canvas.minimap')} />
      </ReactFlow>
      {menu ? (
        <div
          className={styles.menu}
          style={{ left: menu.x, top: menu.y }}
          role="dialog"
          aria-label={t('palette.after')}
        >
          <NodePalette
            target={menu.target}
            onAdded={() => {
              setMenu(undefined);
            }}
          />
          <Button
            appearance="subtle"
            onClick={() => {
              setMenu(undefined);
            }}
          >
            {t('palette.cancel')}
          </Button>
        </div>
      ) : null}
      <Announcer className={styles.status} />
    </div>
  );
}
