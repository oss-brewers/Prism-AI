import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';

import { AppProviders } from '@/app/AppProviders';
import { findAccessibilityViolations } from '@/test/a11y';

import {
  RetrievalOptions,
  badConditions,
  inputsOf,
  optionProblems,
  parseCondition,
  settingsOf,
  type RetrievalOptionInputs,
} from './RetrievalOptions';

function Harness({ onSettings }: { readonly onSettings: (inputs: RetrievalOptionInputs) => void }) {
  const [value, setValue] = useState(inputsOf(undefined));
  return (
    <RetrievalOptions
      value={value}
      onChange={(next) => {
        setValue(next);
        onSettings(next);
      }}
    />
  );
}

describe('RetrievalOptionsTests', () => {
  it('reads a condition with the longest operator that fits, its value as JSON where it is one', () => {
    expect(parseCondition('year ≥ 2024')).toEqual({ key: 'year', operator: '≥', value: 2024 });
    expect(parseCondition('department in ["Finance","Legal"]')).toEqual({
      key: 'department',
      operator: 'in',
      value: ['Finance', 'Legal'],
    });
    expect(parseCondition('title not contains annual report')).toEqual({
      key: 'title',
      operator: 'not contains',
      value: 'annual report',
    });
    expect(parseCondition('topics is not empty')).toEqual({ key: 'topics', operator: 'is not empty' });
    expect(parseCondition('topics is empty now')).toBeUndefined();
    expect(parseCondition('year')).toBeUndefined();
    expect(parseCondition('year =')).toBeUndefined();
    expect(badConditions('year ≥ 2024\n\nnonsense')).toEqual(['nonsense']);
  });

  it('turns the inputs into settings and back, leaving out what is empty', () => {
    const settings = settingsOf({
      ...inputsOf(undefined),
      rerankModel: ' rerank@main@cohere ',
      multiTurn: true,
      crossLanguages: 'de, fr,',
      kinds: 'text',
      filterMode: 'manual',
      filterLogic: 'or',
      conditions: 'year ≥ 2024\ndepartment = Finance',
    });

    expect(settings).toMatchObject({
      rerankModel: 'rerank@main@cohere',
      queryModel: null,
      multiTurn: true,
      keywordAnalysis: false,
      crossLanguages: ['de', 'fr'],
      kinds: ['text'],
      expandParents: true,
      highlight: true,
      metadataFilter: {
        mode: 'manual',
        logic: 'or',
        conditions: [
          { key: 'year', operator: '≥', value: 2024 },
          { key: 'department', operator: '=', value: 'Finance' },
        ],
        fields: null,
      },
    });
    expect(inputsOf(settings)).toMatchObject({
      crossLanguages: 'de, fr',
      conditions: 'year ≥ 2024\ndepartment = Finance',
      filterMode: 'manual',
      filterLogic: 'or',
    });
    expect(
      settingsOf({ ...inputsOf(undefined), filterMode: 'semi', filterFields: 'department' }).metadataFilter,
    ).toEqual({ mode: 'semi', logic: 'and', conditions: null, fields: ['department'] });
    expect(settingsOf(inputsOf(undefined)).metadataFilter).toBeNull();
    expect(
      inputsOf({
        metadataFilter: { mode: 'manual', logic: 'and', conditions: [{ key: 'topics', operator: 'is empty' }] },
      }).conditions,
    ).toBe('topics is empty');
  });

  it('finds the problems of the manual and semi-automatic modes', () => {
    expect(optionProblems({ ...inputsOf(undefined), filterMode: 'manual', conditions: '' })).toEqual({
      conditions: 'retrievalOptions.invalidConditions',
    });
    expect(optionProblems({ ...inputsOf(undefined), filterMode: 'manual', conditions: 'year 2024' })).toEqual({
      conditions: 'retrievalOptions.invalidConditions',
    });
    expect(optionProblems({ ...inputsOf(undefined), filterMode: 'semi', filterFields: ' , ' })).toEqual({
      filterFields: 'retrievalOptions.invalidFields',
    });
    expect(optionProblems({ ...inputsOf(undefined), filterMode: 'auto' })).toEqual({});
  });

  it('changes the settings from its controls, shows the fields of the mode chosen, and is accessible', async () => {
    const onSettings = vi.fn();
    const { container } = render(
      <AppProviders>
        <Harness onSettings={onSettings} />
      </AppProviders>,
    );

    await userEvent.click(screen.getByRole('switch', { name: 'Keyword analysis' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Rerank model' }), 'r@m@p');
    await userEvent.click(screen.getByRole('combobox', { name: 'Metadata filter' }));
    await userEvent.click(screen.getByRole('option', { name: 'Manual' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Conditions' }), 'year');

    expect(onSettings).toHaveBeenLastCalledWith(
      expect.objectContaining({
        keywordAnalysis: true,
        rerankModel: 'r@m@p',
        filterMode: 'manual',
        conditions: 'year',
      }),
    );
    expect(
      screen.getByText('Write each condition as key operator value, with an operator of the list.'),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('combobox', { name: 'Metadata filter' }));
    await userEvent.click(screen.getByRole('option', { name: 'Semi-automatic' }));
    expect(screen.getByRole('textbox', { name: 'Fields the model may filter on' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Conditions' })).not.toBeInTheDocument();
    expect(await findAccessibilityViolations(container)).toEqual([]);
  });
});
