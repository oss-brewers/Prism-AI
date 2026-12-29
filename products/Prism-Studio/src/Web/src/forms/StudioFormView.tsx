// A form's frame (design 12, section 5.3): the summary at the top, each item a link to its field; the restored-values notice; the fields; the
// actions at the foot, right-aligned, the primary last with Cancel beside it; and the question before leaving a dirty form.
import { WarningRegular } from '@fluentui/react-icons';
import type { ReactNode } from 'react';
import { FormProvider, type FieldValues } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Button, Link, makeStyles, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Text, tokens } from '@/ui/primitives';
import { SecretsContext, type StudioForm } from './useStudioForm';

const useStyles = makeStyles({
  form: { display: 'grid', gap: tokens.spacingVerticalL, maxWidth: '640px' },
  actions: { display: 'flex', justifyContent: 'flex-end', gap: tokens.spacingHorizontalS },
  summaryList: { margin: 0, paddingInlineStart: tokens.spacingHorizontalL },
});

/** The element id of a field, for the summary's links. */
export function fieldId(name: string): string {
  return `field-${name.replace(/[^\w-]/g, '-')}`;
}

export function FormSummary<T extends FieldValues>({ studio }: { studio: StudioForm<T> }) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { message, fields } = studio.summary;
  if (message === null && fields.length === 0) return null;
  return (
    <MessageBar intent="error" layout="multiline" role="alert" icon={<WarningRegular />}>
      <MessageBarBody>
        <MessageBarTitle>{message ?? t('form.summary')}</MessageBarTitle>
        {fields.length > 0 && (
          <ul className={styles.summaryList}>
            {fields.map((f) => (
              <li key={`${f.field}:${f.message}`}>
                <Link href={`#${fieldId(f.field)}`} onClick={(e) => { e.preventDefault(); document.getElementById(fieldId(f.field))?.focus(); }}>
                  {f.message}
                </Link>
              </li>
            ))}
          </ul>
        )}
      </MessageBarBody>
    </MessageBar>
  );
}

export interface StudioFormViewProps<T extends FieldValues> {
  studio: StudioForm<T>;
  children: ReactNode;
  /** The primary action, a verb ("Create solution"). */
  submitLabel: string;
  onCancel?: () => void;
  /** The form's accessible name. */
  label: string;
}

export function StudioFormView<T extends FieldValues>({ studio, children, submitLabel, onCancel, label }: StudioFormViewProps<T>) {
  const { t } = useTranslation();
  const styles = useStyles();
  const { blocker } = studio;
  return (
    <FormProvider {...studio.form}>
      <SecretsContext.Provider value={studio.secrets}>
        <form className={styles.form} onSubmit={(e) => void studio.submit(e)} noValidate aria-label={label}>
          <FormSummary studio={studio} />
          {studio.recovered && (
            <MessageBar intent="info">
              <MessageBarBody><Text>{t('form.recovered')}</Text></MessageBarBody>
              <MessageBarActions>
                <Button size="small" onClick={studio.discardRecovered}>{t('form.discard')}</Button>
              </MessageBarActions>
            </MessageBar>
          )}
          {children}
          <div className={styles.actions}>
            {onCancel && <Button onClick={onCancel} disabled={studio.submitting}>{t('common.cancel')}</Button>}
            <Button appearance="primary" type="submit" disabled={!studio.canSubmit}>{submitLabel}</Button>
          </div>
        </form>
        <ConfirmDialog open={blocker.state === 'blocked'} title={t('form.leaveTitle')} confirmLabel={t('form.leave')}
          onConfirm={() => blocker.proceed?.()} onClose={() => { if (blocker.state === 'blocked') blocker.reset?.(); }}>
          <Text>{t('form.leaveBody')}</Text>
        </ConfirmDialog>
      </SecretsContext.Provider>
    </FormProvider>
  );
}
