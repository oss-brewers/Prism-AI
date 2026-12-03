import {
  Button,
  Checkbox,
  Dropdown,
  Field,
  Input,
  Option,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  Textarea,
  Title2,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  useBuiltinTemplates,
  useDeleteTemplateGroup,
  useSaveTemplateGroup,
  useTemplateGroups,
  type BuiltinTemplate,
  type TemplateGroup,
} from '@/api/compilation';
import { messageOf } from '@/api/hooks';
import { ConfirmDialog, EmptyState, ErrorState } from '@/components';

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
    padding: tokens.spacingHorizontalXXL,
  },
  row: { display: 'flex', columnGap: tokens.spacingHorizontalS, alignItems: 'end', flexWrap: 'wrap' },
  template: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalM,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
});

interface Property {
  readonly type?: string;
  readonly title?: string;
  readonly description?: string;
  readonly minimum?: number;
  readonly maximum?: number;
}

/** The settings a compiler's schema offers that a form can edit: whole numbers, numbers, true or false, and text. */
export function settingsOf(schema: unknown): [string, Property][] {
  const properties = (schema as { properties?: Record<string, Property> } | null)?.properties ?? {};
  return Object.entries(properties).filter(
    ([name, property]) =>
      name !== 'globalRules' && ['integer', 'number', 'boolean', 'string'].includes(property.type ?? ''),
  );
}

interface Draft {
  readonly id?: string;
  readonly name: string;
  readonly description: string;
  readonly sharingScope: string;
  readonly templates: Record<string, { readonly globalRules: string; readonly settings: Record<string, unknown> }>;
}

/** An object without one of its keys. */
function without<T>(value: Record<string, T>, key: string): Record<string, T> {
  return Object.fromEntries(Object.entries(value).filter(([name]) => name !== key));
}

function draftOf(group?: TemplateGroup): Draft {
  return {
    ...(group ? { id: group.id } : {}),
    name: group?.name ?? '',
    description: group?.description ?? '',
    sharingScope: group?.sharingScope ?? 'private',
    templates: Object.fromEntries(
      (group?.templates ?? []).map((template) => [
        template.kind,
        { globalRules: template.globalRules ?? '', settings: (template.settings ?? {}) as Record<string, unknown> },
      ]),
    ),
  };
}

function SettingsForm({
  builtin,
  value,
  onChange,
}: {
  readonly builtin: BuiltinTemplate;
  readonly value: Record<string, unknown>;
  readonly onChange: (value: Record<string, unknown>) => void;
}) {
  const { t } = useTranslation('datasets');
  return (
    <>
      {settingsOf(builtin.optionsSchema).map(([name, property]) => {
        const label = property.title ?? name;
        if (property.type === 'boolean') {
          return (
            <Checkbox
              key={name}
              label={label}
              checked={value[name] === true}
              onChange={(_, data) => {
                onChange({ ...value, [name]: data.checked === true });
              }}
            />
          );
        }

        const numeric = property.type === 'integer' || property.type === 'number';
        return (
          <Field
            key={name}
            label={label}
            hint={
              property.description ??
              (numeric
                ? t('templates.range', { minimum: property.minimum ?? '—', maximum: property.maximum ?? '—' })
                : '')
            }
          >
            <Input
              type={numeric ? 'number' : 'text'}
              value={typeof value[name] === 'number' || typeof value[name] === 'string' ? String(value[name]) : ''}
              onChange={(_, data) => {
                onChange(
                  data.value === ''
                    ? without(value, name)
                    : { ...value, [name]: numeric ? Number(data.value) : data.value },
                );
              }}
            />
          </Field>
        );
      })}
    </>
  );
}

function GroupEditor({
  draft,
  builtins,
  onDone,
}: {
  readonly draft: Draft;
  readonly builtins: readonly BuiltinTemplate[];
  readonly onDone: () => void;
}) {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const save = useSaveTemplateGroup();
  const [value, setValue] = useState(draft);
  return (
    <section aria-label={draft.id ? t('templates.edit') : t('templates.new')}>
      <Title3 as="h2">{draft.id ? t('templates.edit') : t('templates.new')}</Title3>
      <div className={styles.row}>
        <Field label={t('templates.name')} required>
          <Input
            value={value.name}
            onChange={(_, data) => {
              setValue({ ...value, name: data.value });
            }}
          />
        </Field>
        <Field label={t('templates.sharing')}>
          <Dropdown
            value={t(`templates.scopes.${value.sharingScope}`, { defaultValue: value.sharingScope })}
            selectedOptions={[value.sharingScope]}
            onOptionSelect={(_, data) => {
              setValue({ ...value, sharingScope: data.optionValue ?? 'private' });
            }}
          >
            <Option value="private">{t('templates.scopes.private')}</Option>
            <Option value="workspace">{t('templates.scopes.workspace')}</Option>
          </Dropdown>
        </Field>
      </div>
      <Field label={t('templates.description')}>
        <Textarea
          value={value.description}
          onChange={(_, data) => {
            setValue({ ...value, description: data.value });
          }}
        />
      </Field>
      {builtins.map((builtin) => {
        const template = value.templates[builtin.kind];
        return (
          <div key={builtin.kind} className={styles.template}>
            <Checkbox
              label={`${t(`artifacts.kinds.${builtin.kind}`, { defaultValue: builtin.displayName })} (${t(`templates.scope.${builtin.scope}`, { defaultValue: builtin.scope })})`}
              checked={template !== undefined}
              onChange={(_, data) => {
                const templates =
                  data.checked === true
                    ? { ...value.templates, [builtin.kind]: { globalRules: '', settings: {} } }
                    : without(value.templates, builtin.kind);
                setValue({ ...value, templates });
              }}
            />
            {template ? (
              <>
                <Field label={t('templates.rules')} hint={t('templates.rulesHint')}>
                  <Textarea
                    value={template.globalRules}
                    onChange={(_, data) => {
                      setValue({
                        ...value,
                        templates: { ...value.templates, [builtin.kind]: { ...template, globalRules: data.value } },
                      });
                    }}
                  />
                </Field>
                <SettingsForm
                  builtin={builtin}
                  value={template.settings}
                  onChange={(settings) => {
                    setValue({
                      ...value,
                      templates: { ...value.templates, [builtin.kind]: { ...template, settings } },
                    });
                  }}
                />
              </>
            ) : null}
          </div>
        );
      })}
      <div className={styles.row}>
        <Button
          appearance="primary"
          disabled={save.isPending || value.name.trim().length === 0}
          onClick={() => {
            save.mutate(
              {
                ...(value.id ? { group: value.id } : {}),
                request: {
                  name: value.name,
                  description: value.description || null,
                  sharingScope: value.sharingScope,
                  templates: Object.entries(value.templates).map(([kind, template]) => ({
                    kind,
                    globalRules: template.globalRules || null,
                    settings: Object.keys(template.settings).length === 0 ? null : template.settings,
                  })),
                },
              },
              { onSuccess: onDone },
            );
          }}
        >
          {t('templates.save')}
        </Button>
        <Button onClick={onDone}>{t('templates.cancel')}</Button>
      </div>
      {save.isError ? <ErrorState title={t('templates.failed')} message={messageOf(save.error)} /> : null}
    </section>
  );
}

/**
 * The compilation templates (FR-KC-001…003): the workspace's template groups, each with a template per kind of artifact,
 * its global rules and the settings its compiler's schema offers as a form; a group created, edited or deleted. A
 * pipeline's Compiler stage names a group.
 */
export function CompilationTemplatesPage() {
  const { t } = useTranslation('datasets');
  const styles = useStyles();
  const groups = useTemplateGroups();
  const builtins = useBuiltinTemplates();
  const remove = useDeleteTemplateGroup();
  const [editing, setEditing] = useState<Draft>();
  const [deleting, setDeleting] = useState<TemplateGroup>();
  if (groups.isPending || builtins.isPending) return <Spinner label={t('templates.loading')} />;
  if (groups.isError) return <ErrorState title={t('templates.failed')} message={messageOf(groups.error)} />;
  if (builtins.isError) return <ErrorState title={t('templates.failed')} message={messageOf(builtins.error)} />;
  return (
    <div className={styles.page}>
      <Title2 as="h1">{t('templates.title')}</Title2>
      {editing ? (
        <GroupEditor
          draft={editing}
          builtins={builtins.data}
          onDone={() => {
            setEditing(undefined);
          }}
        />
      ) : (
        <>
          <div className={styles.row}>
            <Button
              appearance="primary"
              onClick={() => {
                setEditing(draftOf());
              }}
            >
              {t('templates.new')}
            </Button>
          </div>
          {builtins.data.length === 0 ? <Text>{t('templates.noCompilers')}</Text> : null}
          {groups.data.length === 0 ? (
            <EmptyState title={t('templates.none')} />
          ) : (
            <Table aria-label={t('templates.title')}>
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>{t('templates.name')}</TableHeaderCell>
                  <TableHeaderCell>{t('templates.kinds')}</TableHeaderCell>
                  <TableHeaderCell>{t('templates.sharing')}</TableHeaderCell>
                  <TableHeaderCell>{t('templates.actions')}</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {groups.data.map((group) => (
                  <TableRow key={group.id}>
                    <TableCell>{group.name}</TableCell>
                    <TableCell>
                      {group.templates
                        .map((template) => t(`artifacts.kinds.${template.kind}`, { defaultValue: template.kind }))
                        .join(', ')}
                    </TableCell>
                    <TableCell>
                      {t(`templates.scopes.${group.sharingScope}`, { defaultValue: group.sharingScope })}
                    </TableCell>
                    <TableCell>
                      <Button
                        size="small"
                        aria-label={t('templates.editGroup', { name: group.name })}
                        onClick={() => {
                          setEditing(draftOf(group));
                        }}
                      >
                        {t('templates.edit')}
                      </Button>
                      <Button
                        size="small"
                        aria-label={t('templates.deleteGroup', { name: group.name })}
                        onClick={() => {
                          setDeleting(group);
                        }}
                      >
                        {t('templates.delete')}
                      </Button>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </>
      )}
      <ConfirmDialog
        open={deleting !== undefined}
        title={t('templates.deleteTitle', { name: deleting?.name ?? '' })}
        message={t('templates.deleteMessage')}
        confirmLabel={t('templates.delete')}
        busy={remove.isPending}
        onConfirm={() => {
          if (deleting) remove.mutate(deleting.id);
          setDeleting(undefined);
        }}
        onCancel={() => {
          setDeleting(undefined);
        }}
      />
    </div>
  );
}
