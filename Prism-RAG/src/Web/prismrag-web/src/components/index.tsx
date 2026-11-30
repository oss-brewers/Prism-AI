import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
} from '@fluentui/react-components';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';

// The schema form is not exported here: the shell imports this module, and the form brings the JSON-Schema form
// library and its validator, which belong in the lazily loaded pages. Import it from '@/components/SchemaForm'.
export { ModelSelector, canDo, type SelectableModel } from './ModelSelector';
export { RetrievalOptions, inputsOf, optionProblems, settingsOf, type RetrievalOptionInputs } from './RetrievalOptions';
export { validation } from './validation';

interface ConfirmDialogProps {
  readonly open: boolean;
  readonly title: string;
  readonly message: string;
  readonly confirmLabel: string;
  readonly busy?: boolean;
  readonly onConfirm: () => void;
  readonly onCancel: () => void;
}

/** Asks before something that cannot be undone. */
export function ConfirmDialog({
  open,
  title,
  message,
  confirmLabel,
  busy = false,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  const { t } = useTranslation('common');
  return (
    <Dialog
      open={open}
      onOpenChange={(_, data) => {
        if (!data.open) onCancel();
      }}
    >
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent>{message}</DialogContent>
          <DialogActions>
            <Button appearance="secondary" onClick={onCancel} disabled={busy}>
              {t('cancel')}
            </Button>
            <Button appearance="primary" onClick={onConfirm} disabled={busy}>
              {confirmLabel}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

export interface DataGridColumn<T> {
  readonly key: string;
  readonly header: string;
  readonly render: (item: T) => ReactNode;
}

interface DataGridProps<T> {
  readonly label: string;
  readonly items: readonly T[];
  readonly columns: readonly DataGridColumn<T>[];
  readonly rowKey: (item: T) => string;
}

/** A table of items, with a header per column. */
export function DataGrid<T>({ label, items, columns, rowKey }: DataGridProps<T>) {
  return (
    <Table aria-label={label}>
      <TableHeader>
        <TableRow>
          {columns.map((column) => (
            <TableHeaderCell key={column.key}>{column.header}</TableHeaderCell>
          ))}
        </TableRow>
      </TableHeader>
      <TableBody>
        {items.map((item) => (
          <TableRow key={rowKey(item)}>
            {columns.map((column) => (
              <TableCell key={column.key}>{column.render(item)}</TableCell>
            ))}
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}

/** What a list shows when it has nothing yet, and what to do about it. */
export function EmptyState({ title, children }: { readonly title: string; readonly children?: ReactNode }) {
  return (
    <div role="status">
      <Text weight="semibold">{title}</Text>
      {children}
    </div>
  );
}

/** What a page shows when it could not load, with the message of the error. */
export function ErrorState({ title, message }: { readonly title: string; readonly message: string }) {
  return (
    <MessageBar intent="error">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {message}
      </MessageBarBody>
    </MessageBar>
  );
}

/** A value to copy, such as a key shown once. */
export function CopyField({ label, value }: { readonly label: string; readonly value: string }) {
  const { t } = useTranslation('common');
  const [copied, setCopied] = useState(false);
  return (
    <Field label={label} {...(copied ? { hint: t('copied') } : {})}>
      <Input
        readOnly
        value={value}
        contentAfter={
          <Button
            appearance="transparent"
            onClick={() => {
              void navigator.clipboard.writeText(value).then(() => {
                setCopied(true);
              });
            }}
          >
            {t('copy')}
          </Button>
        }
      />
    </Field>
  );
}
