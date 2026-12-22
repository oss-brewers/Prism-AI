import { Dropdown, Field, MessageBar, MessageBarBody, Option } from '@fluentui/react-components';
import { useTranslation } from 'react-i18next';
import { Link as RouterLink } from 'react-router';

import { useSessionStore } from '@/api/client';
import { useWorkspaces } from '@/api/hooks';
import { useMfaStatus } from '@/api/mfa';

// The switcher is in the shell on every page, so it lives apart from the settings pages: importing it does not pull
// them out of their lazily loaded chunk.

/** The workspace the session acts in: the one switched to, else the personal one, else the first listed. */
export function useCurrentWorkspace() {
  const selected = useSessionStore((state) => state.workspace);
  const workspaces = useWorkspaces();
  const current =
    workspaces.data?.find((workspace) => workspace.id === selected) ??
    workspaces.data?.find((workspace) => workspace.isPersonal) ??
    workspaces.data?.[0];
  return { current, workspaces };
}

/** Switches the workspace every request acts in (FR-ID-013). */
export function WorkspaceSwitcher() {
  const { t } = useTranslation('settings');
  const setWorkspace = useSessionStore((state) => state.setWorkspace);
  const { current, workspaces } = useCurrentWorkspace();
  if (!workspaces.data) {
    return null;
  }

  return (
    <>
      <Field label={t('workspace.label')}>
        <Dropdown
          value={current?.name ?? ''}
          selectedOptions={current ? [current.id] : []}
          onOptionSelect={(_, data) => {
            setWorkspace(data.optionValue);
          }}
        >
          {workspaces.data.map((workspace) => (
            <Option key={workspace.id} value={workspace.id} text={workspace.name}>
              {workspace.isPersonal ? t('workspace.personal', { name: workspace.name }) : workspace.name}
            </Option>
          ))}
        </Dropdown>
      </Field>
      {current?.requireMfa ? <MfaRequiredNotice /> : null}
    </>
  );
}

/**
 * The workspace requires a second factor (FR-ID-005), and the user has none: everything in it is refused until they
 * set one up in their profile, which the notice links to.
 */
function MfaRequiredNotice() {
  const { t } = useTranslation('settings');
  const status = useMfaStatus();
  if (status.data?.hasSecondFactor !== false) {
    return null;
  }

  return (
    <MessageBar intent="warning">
      <MessageBarBody>
        {t('workspace.mfaRequired')} <RouterLink to="/profile">{t('workspace.mfaSetUp')}</RouterLink>
      </MessageBarBody>
    </MessageBar>
  );
}
