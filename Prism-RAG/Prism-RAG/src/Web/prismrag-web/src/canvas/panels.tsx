import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useMcpServers, useMcpServerTools, useToolCatalogue } from '@/api/agents';
import { useSkillSpaces } from '@/api/skills';
import { validation } from '@/components/validation';

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  group: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalS,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  row: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'flex-end', flexWrap: 'wrap' },
  grow: { flexGrow: 1, minWidth: '120px' },
  hint: { color: tokens.colorNeutralForeground3 },
});

/** A text input that hands its value over when it loses focus or Enter is pressed, so that typing is one change. */
export function CommitInput({
  label,
  value,
  onCommit,
  className,
}: {
  readonly label: string;
  readonly value: string;
  readonly onCommit: (value: string) => void;
  readonly className?: string;
}) {
  const [text, setText] = useState(value);
  useEffect(() => {
    setText(value);
  }, [value]);
  const commit = () => {
    if (text !== value) {
      onCommit(text);
    }
  };

  return (
    <Field label={label} className={className}>
      <Input
        value={text}
        onChange={(_, data) => {
          setText(data.value);
        }}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            commit();
          }
        }}
      />
    </Field>
  );
}

type Json = Record<string, unknown>;

function objectOf(value: unknown): Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value) ? (value as Json) : {};
}

/** The comparisons of a condition (design 04, section 4; FR-AGT-015). */
export const conditionOperators = [
  'equals',
  'not_equals',
  'greater_than',
  'greater_than_or_equal',
  'less_than',
  'less_than_or_equal',
  'contains',
  'not_contains',
  'starts_with',
  'ends_with',
  'is_empty',
  'not_empty',
] as const;

const unary = new Set(['is_empty', 'not_empty']);

/** The resource key of a comparison: the keys are written without underscores, which i18next reads as plural forms. */
function operatorKey(operator: string) {
  return `conditions.operators.${operator.replace(/_([a-z])/g, (_, letter: string) => letter.toUpperCase())}` as 'conditions.operators.equals';
}

interface ConditionRow {
  readonly left: string;
  readonly operator: string;
  readonly right: string;
}

interface CaseModel {
  readonly name: string;
  readonly logic: 'and' | 'or';
  readonly conditions: readonly ConditionRow[];
}

function textOf(value: unknown): string {
  return typeof value === 'string' ? value : value === undefined || value === null ? '' : JSON.stringify(value);
}

/** A case as the builder edits it: a group of comparisons, whether the configuration wrote one or a group. */
function caseModelOf(value: unknown): CaseModel {
  const item = objectOf(value);
  const condition = objectOf(item.condition);
  const rows = condition.kind === 'group' && Array.isArray(condition.conditions) ? condition.conditions : [condition];
  return {
    name: typeof item.name === 'string' ? item.name : '',
    logic: condition.logic === 'or' ? 'or' : 'and',
    conditions: rows
      .map(objectOf)
      .filter((row) => row.kind === 'condition' || row.operator !== undefined)
      .map((row) => ({
        left: textOf(row.left),
        operator: typeof row.operator === 'string' ? row.operator : 'equals',
        right: textOf(row.right),
      })),
  };
}

/** A case as the configuration writes it: a single comparison, or a group of them. */
function caseOf(model: CaseModel): Json {
  const conditions = model.conditions.map((row) => ({
    kind: 'condition',
    left: row.left,
    operator: row.operator,
    ...(unary.has(row.operator) ? {} : { right: row.right }),
  }));
  return {
    name: model.name,
    condition: conditions.length === 1 ? conditions[0] : { kind: 'group', logic: model.logic, conditions },
  };
}

/**
 * The condition builder of a Switch (FR-AGT-015): its cases in order, each a name — which is the port the run goes on
 * by — and comparisons joined by all or any. A value may be a reference.
 */
export function ConditionBuilder({
  value,
  onChange,
}: {
  readonly value: unknown;
  readonly onChange: (cases: Json[]) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const cases = (Array.isArray(value) ? value : []).map(caseModelOf);
  const emit = (next: readonly CaseModel[]) => {
    onChange(next.map(caseOf));
  };
  const change = (index: number, patch: Partial<CaseModel>) => {
    emit(cases.map((item, position) => (position === index ? { ...item, ...patch } : item)));
  };
  const changeRow = (index: number, row: number, patch: Partial<ConditionRow>) => {
    const item = cases[index];
    if (!item) {
      return;
    }

    change(index, {
      conditions: item.conditions.map((current, position) => (position === row ? { ...current, ...patch } : current)),
    });
  };

  return (
    <section className={styles.stack} aria-label={t('conditions.title')}>
      {cases.map((item, index) => (
        <div
          key={index}
          className={styles.group}
          role="group"
          aria-label={t('conditions.case', { name: item.name || String(index + 1) })}
        >
          <div className={styles.row}>
            <CommitInput
              className={styles.grow}
              label={t('conditions.name')}
              value={item.name}
              onCommit={(name) => {
                change(index, { name });
              }}
            />
            <Field label={t('conditions.logic')}>
              <Dropdown
                value={t(`conditions.${item.logic}`)}
                selectedOptions={[item.logic]}
                onOptionSelect={(_, data) => {
                  change(index, { logic: data.optionValue === 'or' ? 'or' : 'and' });
                }}
              >
                <Option value="and">{t('conditions.and')}</Option>
                <Option value="or">{t('conditions.or')}</Option>
              </Dropdown>
            </Field>
            <Button
              onClick={() => {
                emit(cases.filter((_, position) => position !== index));
              }}
            >
              {t('conditions.removeCase')}
            </Button>
          </div>
          {item.conditions.map((row, rowIndex) => (
            <div key={rowIndex} className={styles.row}>
              <CommitInput
                className={styles.grow}
                label={t('conditions.left')}
                value={row.left}
                onCommit={(left) => {
                  changeRow(index, rowIndex, { left });
                }}
              />
              <Field label={t('conditions.operator')}>
                <Dropdown
                  value={t(operatorKey(row.operator))}
                  selectedOptions={[row.operator]}
                  onOptionSelect={(_, data) => {
                    changeRow(index, rowIndex, { operator: data.optionValue ?? 'equals' });
                  }}
                >
                  {conditionOperators.map((operator) => (
                    <Option key={operator} value={operator}>
                      {t(operatorKey(operator))}
                    </Option>
                  ))}
                </Dropdown>
              </Field>
              {unary.has(row.operator) ? null : (
                <CommitInput
                  className={styles.grow}
                  label={t('conditions.right')}
                  value={row.right}
                  onCommit={(right) => {
                    changeRow(index, rowIndex, { right });
                  }}
                />
              )}
              <Button
                aria-label={t('conditions.removeCondition')}
                onClick={() => {
                  change(index, { conditions: item.conditions.filter((_, position) => position !== rowIndex) });
                }}
              >
                ×
              </Button>
            </div>
          ))}
          <Button
            onClick={() => {
              change(index, { conditions: [...item.conditions, { left: '', operator: 'equals', right: '' }] });
            }}
          >
            {t('conditions.addCondition')}
          </Button>
        </div>
      ))}
      <Button
        onClick={() => {
          emit([
            ...cases,
            {
              name: `case_${String(cases.length + 1)}`,
              logic: 'and',
              conditions: [{ left: '', operator: 'equals', right: '' }],
            },
          ]);
        }}
      >
        {t('conditions.addCase')}
      </Button>
    </section>
  );
}

/** The tools of one MCP server, read when the person opens it. */
function McpServerTools({
  server,
  chosen,
  onChange,
}: {
  readonly server: { readonly id: string; readonly name: string };
  readonly chosen: readonly string[] | 'all' | undefined;
  readonly onChange: (tools: readonly string[] | 'all' | undefined) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const tools = useMcpServerTools(server.id, chosen !== undefined);
  return (
    <div className={styles.group}>
      <Checkbox
        label={t('tools.server', { name: server.name })}
        checked={chosen !== undefined}
        onChange={(_, data) => {
          onChange(data.checked === true ? 'all' : undefined);
        }}
      />
      {chosen !== undefined && tools.data
        ? tools.data.map((tool) => (
            <Checkbox
              key={tool.name}
              label={tool.name}
              checked={chosen === 'all' || chosen.includes(tool.name)}
              onChange={(_, data) => {
                const current = chosen === 'all' ? tools.data.map((item) => item.name) : [...chosen];
                const next =
                  data.checked === true ? [...current, tool.name] : current.filter((name) => name !== tool.name);
                onChange(next.length === tools.data.length ? 'all' : next);
              }}
            />
          ))
        : null}
    </div>
  );
}

/**
 * The tool selector of an Agent node (FR-TOOL-001): the tools of the catalogue the node may call, and the MCP servers
 * of the workspace, each with all its tools or some of them.
 */
export function ToolSelector({
  tools,
  mcpTools,
  onChange,
}: {
  readonly tools: unknown;
  readonly mcpTools: unknown;
  readonly onChange: (next: { tools: string[]; mcpTools: Json[] }) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const catalogue = useToolCatalogue();
  const servers = useMcpServers();
  const chosen = Array.isArray(tools) ? tools.filter((name): name is string => typeof name === 'string') : [];
  const mcp = (Array.isArray(mcpTools) ? mcpTools : []).map(objectOf);
  const chosenOf = (name: string): readonly string[] | 'all' | undefined => {
    const entry = mcp.find((item) => item.server === name);
    if (!entry) {
      return undefined;
    }

    return Array.isArray(entry.tools) ? entry.tools.filter((tool): tool is string => typeof tool === 'string') : 'all';
  };

  return (
    <section className={styles.stack} aria-label={t('tools.title')}>
      <Text weight="semibold">{t('tools.catalogue')}</Text>
      {(catalogue.data ?? []).map((tool) => (
        <Checkbox
          key={tool.name}
          label={tool.hasSideEffects ? t('tools.withEffects', { name: tool.name }) : tool.name}
          checked={chosen.includes(tool.name)}
          onChange={(_, data) => {
            onChange({
              tools: data.checked === true ? [...chosen, tool.name] : chosen.filter((name) => name !== tool.name),
              mcpTools: mcp,
            });
          }}
        />
      ))}
      <Text weight="semibold">{t('tools.mcp')}</Text>
      {(servers.data ?? []).length === 0 ? <Text className={styles.hint}>{t('tools.noServers')}</Text> : null}
      {(servers.data ?? []).map((server) => (
        <McpServerTools
          key={server.id}
          server={server}
          chosen={chosenOf(server.name)}
          onChange={(selection) => {
            const others = mcp.filter((item) => item.server !== server.name);
            onChange({
              tools: chosen,
              mcpTools:
                selection === undefined
                  ? others
                  : [
                      ...others,
                      selection === 'all' ? { server: server.name } : { server: server.name, tools: selection },
                    ],
            });
          }}
        />
      ))}
    </section>
  );
}

/**
 * The skill spaces of an Agent node (FR-TOOL-030): the model is told the skills of the spaces ticked, and loads one when
 * the task needs it.
 */
export function SkillSpaceSelector({
  value,
  onChange,
}: {
  readonly value: unknown;
  readonly onChange: (spaces: string[]) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const spaces = useSkillSpaces();
  const chosen = Array.isArray(value) ? value.filter((id): id is string => typeof id === 'string') : [];
  const known = new Set((spaces.data ?? []).map((space) => space.id));

  return (
    <section className={styles.stack} aria-label={t('skills.title')}>
      <Text weight="semibold">{t('skills.title')}</Text>
      {(spaces.data ?? []).length === 0 ? <Text className={styles.hint}>{t('skills.none')}</Text> : null}
      {(spaces.data ?? []).map((space) => (
        <Checkbox
          key={space.id}
          label={t('skills.space', { name: space.name, total: space.skillCount })}
          checked={chosen.includes(space.id)}
          onChange={(_, data) => {
            onChange(data.checked === true ? [...chosen, space.id] : chosen.filter((id) => id !== space.id));
          }}
        />
      ))}
      {spaces.data && chosen.some((id) => !known.has(id)) ? (
        <Text className={styles.hint}>{t('skills.missing')}</Text>
      ) : null}
    </section>
  );
}

/**
 * The structured-output schema of an Agent node: a JSON Schema object, checked as it is written; empty leaves the
 * answer as text.
 */
export function StructuredOutputEditor({
  value,
  onChange,
}: {
  readonly value: unknown;
  readonly onChange: (schema: Json | undefined) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const initial = value === undefined ? '' : JSON.stringify(value, null, 2);
  const [text, setText] = useState(initial);
  const [error, setError] = useState<string | undefined>();
  useEffect(() => {
    setText(initial);
  }, [initial]);

  const commit = () => {
    if (text.trim().length === 0) {
      setError(undefined);
      if (value !== undefined) {
        onChange(undefined);
      }

      return;
    }

    try {
      const parsed: unknown = JSON.parse(text);
      if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed) || !('type' in parsed)) {
        setError(t('output.notSchema'));
        return;
      }

      setError(undefined);
      onChange(parsed);
    } catch {
      setError(t('output.invalid'));
    }
  };

  return (
    <Field
      label={t('output.title')}
      hint={t('output.hint')}
      validationState={error ? 'error' : 'none'}
      {...validation(error)}
      className={styles.stack}
    >
      <Textarea
        value={text}
        resize="vertical"
        rows={6}
        onChange={(_, data) => {
          setText(data.value);
        }}
        onBlur={commit}
      />
    </Field>
  );
}

/** The built-in heading rule sets of the title chunker. */
export const builtInRuleSets = ['markdown', 'decimal', 'roman', 'structure'] as const;

/** Whether a pattern is a regular expression this browser reads; the server reads the same dialect for these rules. */
function patternError(pattern: string): boolean {
  try {
    new RegExp(pattern);
    return false;
  } catch {
    return true;
  }
}

/**
 * The heading-rule editor of a pipeline's title chunker: which built-in rule sets it uses, and rule sets of the
 * workspace's own, each a name and a pattern per heading level, at most five.
 */
export function HeadingRuleEditor({
  ruleSets,
  customRuleSets,
  onChange,
}: {
  readonly ruleSets: unknown;
  readonly customRuleSets: unknown;
  readonly onChange: (next: { ruleSets: string[]; customRuleSets: Record<string, string[]> }) => void;
}) {
  const styles = useStyles();
  const { t } = useTranslation('canvas');
  const chosen = Array.isArray(ruleSets) ? ruleSets.filter((name): name is string => typeof name === 'string') : [];
  const custom = Object.entries(objectOf(customRuleSets)).map(([name, levels]) => ({
    name,
    levels: Array.isArray(levels) ? levels.filter((level): level is string => typeof level === 'string') : [],
  }));
  const emit = (sets: readonly string[], sets2: readonly { name: string; levels: readonly string[] }[]) => {
    onChange({
      ruleSets: [...sets],
      customRuleSets: Object.fromEntries(sets2.map((set) => [set.name, [...set.levels]])),
    });
  };

  return (
    <section className={styles.stack} aria-label={t('headings.title')}>
      {builtInRuleSets.map((name) => (
        <Checkbox
          key={name}
          label={t(`headings.sets.${name}`)}
          checked={chosen.includes(name)}
          onChange={(_, data) => {
            emit(data.checked === true ? [...chosen, name] : chosen.filter((item) => item !== name), custom);
          }}
        />
      ))}
      {custom.map((set, index) => (
        <div key={index} className={styles.group} role="group" aria-label={t('headings.custom', { name: set.name })}>
          <CommitInput
            label={t('headings.name')}
            value={set.name}
            onCommit={(name) => {
              emit(
                chosen,
                custom.map((item, position) => (position === index ? { ...item, name } : item)),
              );
            }}
          />
          {set.levels.map((level, levelIndex) => (
            <Field
              key={levelIndex}
              validationState={patternError(level) ? 'error' : 'none'}
              {...validation(patternError(level) ? t('headings.invalid') : undefined)}
            >
              <CommitInput
                label={t('headings.level', { level: String(levelIndex + 1) })}
                value={level}
                onCommit={(pattern) => {
                  emit(
                    chosen,
                    custom.map((item, position) =>
                      position === index
                        ? { ...item, levels: item.levels.map((current, at) => (at === levelIndex ? pattern : current)) }
                        : item,
                    ),
                  );
                }}
              />
            </Field>
          ))}
          <div className={styles.row}>
            <Button
              disabled={set.levels.length >= 5}
              onClick={() => {
                emit(
                  chosen,
                  custom.map((item, position) =>
                    position === index ? { ...item, levels: [...item.levels, ''] } : item,
                  ),
                );
              }}
            >
              {t('headings.addLevel')}
            </Button>
            <Button
              onClick={() => {
                emit(
                  chosen,
                  custom.filter((_, position) => position !== index),
                );
              }}
            >
              {t('headings.remove')}
            </Button>
          </div>
        </div>
      ))}
      <Button
        onClick={() => {
          emit(chosen, [...custom, { name: `rules_${String(custom.length + 1)}`, levels: ['^#\\s'] }]);
        }}
      >
        {t('headings.add')}
      </Button>
    </section>
  );
}
