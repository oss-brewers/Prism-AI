// The workspace's own templates in the gallery (STU-EXT-3; T12.2), wherever the gallery is shown (Home and From template): marked as the
// workspace's, and removed by an administrator after a confirmation. The deployment's templates are not the workspace's to remove.
import { DeleteRegular } from '@fluentui/react-icons';
import { useTranslation } from 'react-i18next';
import { useRemoveTemplate } from '@/api/hooks/solutions';
import type { GalleryTemplate } from '@/api/pending';
import { ConfirmDialog } from '@/ui/Dialogs';
import { Badge, Button, Text } from '@/ui/primitives';
import { useNotify } from '@/ui/Toaster';

/** Whether a template is the workspace's own, which an administrator may remove. */
export function isWorkspaceTemplate(template: GalleryTemplate): boolean {
  return template.source === 'workspace';
}

export function WorkspaceTemplateBadge({ template }: { template: GalleryTemplate }) {
  const { t } = useTranslation();
  return isWorkspaceTemplate(template) ? <Badge appearance="tint" color="informative">{t('home.gallery.workspaceOwn')}</Badge> : null;
}

export function RemoveTemplateButton({ template, onRemove }: { template: GalleryTemplate; onRemove: (template: GalleryTemplate) => void }) {
  const { t } = useTranslation();
  return (
    <Button appearance="subtle" icon={<DeleteRegular />} onClick={() => onRemove(template)} aria-label={t('home.gallery.removeNamed', { name: template.name })}>
      {t('home.gallery.remove')}
    </Button>
  );
}

export function RemoveTemplateDialog({ workspace, template, onClose, onRemoved }: { workspace: string; template: GalleryTemplate | null; onClose: () => void; onRemoved?: (template: GalleryTemplate) => void }) {
  const { t } = useTranslation();
  const notify = useNotify();
  const remove = useRemoveTemplate(workspace);
  return (
    <ConfirmDialog open={template !== null} danger title={t('home.gallery.removeTitle', { name: template?.name ?? '' })} confirmLabel={t('home.gallery.removeConfirm')}
      onClose={onClose}
      onConfirm={async () => {
        await remove.mutateAsync(template!.id);
        notify.success(t('home.gallery.removed', { name: template!.name }));
        onRemoved?.(template!);
      }}>
      <Text>{t('home.gallery.removeBody')}</Text>
    </ConfirmDialog>
  );
}
