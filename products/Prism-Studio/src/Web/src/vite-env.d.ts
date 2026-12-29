/// <reference types="vite/client" />

/** True in a development or test build; false in a production build, which then carries no development credential (L10, section 12). */
declare const __STUDIO_DEV_CREDENTIAL__: boolean;

interface ImportMetaEnv {
  readonly VITE_STUDIO_HOST?: string;
  readonly VITE_STUDIO_DEV_KEY?: string;
}
