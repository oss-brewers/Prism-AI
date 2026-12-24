import { act, fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { renderCanvas } from '@/test/canvas';

import { agentCatalogue, loopAgent, supportAgent } from './canvasFixtures';
import { documentToCanvas } from './canvasSerializer';
import { createCanvasStore } from './canvasStore';
import { VariablePicker } from './VariablePicker';
import { accepts, filterVariables, insertReference, triggerAt, variablesFor } from './variables';

function references(nodeId: string, document = supportAgent) {
  const { nodes, edges, variables } = documentToCanvas(document, agentCatalogue);
  return variablesFor(nodes, edges, agentCatalogue, variables, nodeId).map((option) => option.reference);
}

/** VariablePickerTests (WP-6.15): what a node may reference, and how a reference is put in a field. */
describe('VariablePicker', () => {
  it('lists the system and declared variables and the outputs of upstream nodes only', () => {
    const offered = references('answer');

    expect(offered).toEqual(
      expect.arrayContaining(['sys.query', 'conv.tier', 'env.ORDER_API_KEY', 'kb.formalized_content', 'kb.chunks']),
    );
    // reply is downstream of answer and sorry is on another branch: neither is offered, nor answer itself.
    expect(
      offered.some(
        (reference) =>
          reference.startsWith('reply.') || reference.startsWith('sorry.') || reference.startsWith('answer.'),
      ),
    ).toBe(false);
  });

  it('offers a body node its container variables, the nodes before it in the body and those before the container', () => {
    const offered = references('note', loopAgent);

    expect(offered).toEqual(expect.arrayContaining(['loop.index', 'think.content']));
    expect(references('done', loopAgent).some((reference) => reference.startsWith('think.'))).toBe(false);
  });

  it('filters by the type the field takes and by what was typed', () => {
    const { nodes, edges, variables } = documentToCanvas(supportAgent, agentCatalogue);
    const options = variablesFor(nodes, edges, agentCatalogue, variables, 'answer');

    expect(filterVariables(options, '', 'array').map((option) => option.reference)).toEqual([
      'sys.files',
      'sys.history',
      'kb.chunks',
    ]);
    expect(filterVariables(options, 'formal').map((option) => option.reference)).toEqual(['kb.formalized_content']);
    expect(accepts('string', 'number')).toBe(true);
    expect(accepts('integer', 'string')).toBe(false);
    expect(accepts('object', 'any')).toBe(true);
    expect(accepts('date', 'string')).toBe(false);
  });

  it('opens on {{ or on / at the start of a word, and inserts a well-formed reference', () => {
    expect(triggerAt('Hello {{ kb.fo', 14)).toEqual({ start: 6, query: 'kb.fo' });
    expect(triggerAt('See /sys', 8)).toEqual({ start: 4, query: 'sys' });
    expect(triggerAt('https://example.com/a', 21)).toBeUndefined();
    expect(insertReference('Hello {{ kb.fo}} there', { start: 6 }, 14, 'kb.formalized_content')).toEqual({
      text: 'Hello {{kb.formalized_content}} there',
      caret: 31,
    });
  });

  it('lists the choices as the person types, and puts the one chosen with the keyboard in the field', () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    const onCommit = vi.fn();
    renderCanvas(
      <VariablePicker label="User prompt" nodeId="answer" value="" fieldType="string" onCommit={onCommit} />,
      store,
    );
    const field = screen.getByRole('combobox', { name: 'User prompt' });

    act(() => {
      field.focus();
    });
    fireEvent.change(field, { target: { value: 'Use {{kb', selectionStart: 8 } });
    const list = screen.getByRole('listbox', { name: 'Variables' });
    // The field takes text: the chunks, an array, are not offered.
    expect(
      within(list)
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['kb.formalized_contentRetrieval · string']);

    fireEvent.keyDown(field, { key: 'ArrowDown' });
    fireEvent.keyDown(field, { key: 'ArrowUp' });
    fireEvent.keyDown(field, { key: 'Enter' });
    expect(field).toHaveValue('Use {{kb.formalized_content}}');
    expect(screen.queryByRole('listbox')).toBeNull();

    fireEvent.blur(field);
    expect(onCommit).toHaveBeenCalledWith('Use {{kb.formalized_content}}');
  });

  it('chooses with the pointer, and closes on Escape', () => {
    const store = createCanvasStore(documentToCanvas(supportAgent, agentCatalogue), agentCatalogue);
    renderCanvas(<VariablePicker label="Prompt" nodeId="answer" value="" onCommit={vi.fn()} />, store);
    const field = screen.getByRole('combobox', { name: 'Prompt' });

    fireEvent.change(field, { target: { value: '/conv', selectionStart: 5 } });
    fireEvent.mouseDown(screen.getByRole('option', { name: /conv\.tier/ }));
    expect(field).toHaveValue('{{conv.tier}}');

    fireEvent.change(field, { target: { value: '{{conv.tier}} {{', selectionStart: 16 } });
    expect(screen.getByRole('listbox')).toBeInTheDocument();
    fireEvent.keyDown(field, { key: 'Escape' });
    expect(screen.queryByRole('listbox')).toBeNull();
  });
});
