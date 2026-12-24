import { Avatar } from '@fluentui/react-components';
import { useEffect, useState } from 'react';

import { useAssistantAvatar, type Assistant } from '@/api/assistants';

/** The address of an image in memory for as long as it is shown. */
export function useObjectUrl(image: Blob | undefined): string | undefined {
  const [address, setAddress] = useState<string | undefined>(undefined);
  useEffect(() => {
    if (!image) {
      setAddress(undefined);
      return;
    }

    const created = URL.createObjectURL(image);
    setAddress(created);
    return () => {
      URL.revokeObjectURL(created);
    };
  }, [image]);
  return address;
}

/** An assistant's avatar: its image when it has one, else the initials of its name. */
export function AssistantAvatar({
  assistant,
  size,
}: {
  readonly assistant: Assistant;
  readonly size: 24 | 32 | 40 | 64;
}) {
  const image = useAssistantAvatar(assistant);
  const address = useObjectUrl(image.data);
  return (
    <Avatar
      name={assistant.name}
      size={size}
      color="colorful"
      aria-hidden="true"
      {...(address ? { image: { src: address, alt: '' } } : {})}
    />
  );
}
