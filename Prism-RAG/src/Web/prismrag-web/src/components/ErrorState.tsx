import { MessageBar, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';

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
