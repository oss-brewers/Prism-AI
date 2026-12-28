// The rule catalogue (L03, section 3.1) as the client uses it: generated from the server's RuleCatalogue into rules.generated.ts (L03,
// section 3.3), so that the two validators have one list of codes, passes, severities and message keys. The client runs the rules marked
// clientSide (passes 1 to 4); for the others (to pass 7) it shows the server's last findings, marked with the document hash they were made for.
import type { TextKey } from '@/i18n/i18n';
import { generatedRules } from './rules.generated';

export type Severity = 'error' | 'warning' | 'info';

export interface Rule {
  code: string;
  pass: 1 | 2 | 3 | 4 | 5 | 6 | 7;
  severity: Severity;
  text: TextKey;
  fix: TextKey;
  clientSide: boolean;
}

export const rules: Readonly<Record<string, Rule>> = Object.fromEntries(generatedRules.map((r) => [r.code, {
  code: r.code, pass: r.pass, severity: r.severity, text: r.messageKey as TextKey, fix: r.fixKey as TextKey, clientSide: r.clientSide,
}]));
