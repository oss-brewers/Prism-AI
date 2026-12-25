// A banner under the top bar (design 12, sections 4.1 and 5.5): what is degraded, a workspace that is not active, being offline. A module of
// its own, loaded only when there is something to say.
import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';

export interface BannerProps {
  intent: 'info' | 'warning' | 'error';
  title: string;
  body?: string;
  /** Present when the banner does not block work and may be dismissed. */
  onDismiss?: () => void;
  dismissLabel?: string;
}

export default function Banner({ intent, title, body, onDismiss, dismissLabel }: BannerProps) {
  return (
    <MessageBar intent={intent} layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {body}
      </MessageBarBody>
      {onDismiss && (
        <MessageBarActions containerAction={
          <Button appearance="transparent" icon={<DismissRegular />} aria-label={dismissLabel} onClick={onDismiss} />
        } />
      )}
    </MessageBar>
  );
}
