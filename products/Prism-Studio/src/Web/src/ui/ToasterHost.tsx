// The toaster itself, loaded just after the shell so that the shell's chunk keeps to its budget (L10, section 13). Toasts asked for before
// it mounted are shown once it does.
import { Toaster } from '@fluentui/react-components';
import { useEffect } from 'react';
import { setToasterMounted, toasterId } from './toasterId';

export default function ToasterHost() {
  // The Toaster subscribes in its own effect, which runs before this one.
  useEffect(() => {
    setToasterMounted(true);
    return () => setToasterMounted(false);
  }, []);
  return <Toaster toasterId={toasterId} position="bottom-end" limit={1} pauseOnHover pauseOnWindowBlur />;
}
