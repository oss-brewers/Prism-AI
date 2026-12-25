import { screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { expectAccessible } from '@/test/a11y';
import { renderUi } from '@/test/render';
import { DesignKindLabel, kindVisuals } from './DesignKind';
import { asStatus, StatusBadge, statusVisuals, type Status } from './StatusBadge';

describe('StatusBadge', () => {
  it('shows every state with its word, so that colour is never the only signal', async () => {
    renderUi(<div>{(Object.keys(statusVisuals) as Status[]).map((s) => <StatusBadge key={s} status={s} />)}</div>);
    for (const word of ['Draft', 'Saved', 'Live', 'Running', 'Waiting', 'Failed', 'Provisioning', 'Suspended', 'Degraded', 'Not yet in effect']) {
      expect(screen.getByText(word)).toBeInTheDocument();
    }
    await expectAccessible();
  });

  it('maps the server\'s words to the same badge', () => {
    expect(asStatus('completed')).toBe('succeeded');
    expect(asStatus('running')).toBe('running');
    expect(asStatus('nonsense')).toBeUndefined();
  });

  it('keeps icon and colour with another word', () => {
    renderUi(<StatusBadge status="live" label="Live: version 3" />);
    expect(screen.getByText('Live: version 3').closest('[data-status]')).toHaveAttribute('data-status', 'live');
  });
});

describe('DesignKindLabel', () => {
  it('names each kind, as a word or as the icon\'s name', async () => {
    renderUi(<div><DesignKindLabel kind="agent" /><DesignKindLabel kind="context" iconOnly /></div>);
    expect(screen.getByText('Agent')).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Context layer' })).toBeInTheDocument();
    expect(Object.keys(kindVisuals)).toEqual(['agent', 'team', 'flow', 'context']);
    await expectAccessible();
  });
});
