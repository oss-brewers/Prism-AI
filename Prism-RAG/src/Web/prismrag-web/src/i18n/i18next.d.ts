import 'i18next';

import type { defaultNamespace, resources } from './i18n';

// Makes translation keys type-checked: t('app.nmae') is a compile error.
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: typeof defaultNamespace;
    resources: (typeof resources)['en'];
  }
}
