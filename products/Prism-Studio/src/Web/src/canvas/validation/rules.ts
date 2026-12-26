// The rule catalogue of passes 1 to 4 (L03, section 3.1), as the client runs them. L03, section 3.3, has the server's RuleCatalogue generate
// this file once it exists (T5.5); until then it is written here and the shared golden documents hold both sides to the same codes.
import type { TextKey } from '@/i18n/i18n';

export type Severity = 'error' | 'warning' | 'info';

export interface Rule {
  code: string;
  pass: 1 | 2 | 3 | 4;
  severity: Severity;
  text: TextKey;
}

const r = (code: string, pass: Rule['pass'], severity: Severity, text: TextKey): Rule => ({ code, pass, severity, text });

export const rules: Readonly<Record<string, Rule>> = Object.fromEntries([
  r('CNV-101', 1, 'error', 'rule.cnv101'),
  r('CNV-102', 1, 'error', 'rule.cnv102'),
  r('CNV-103', 1, 'error', 'rule.cnv103'),
  r('CNV-104', 1, 'error', 'rule.cnv104'),
  r('CNV-105', 1, 'error', 'rule.cnv105'),
  r('CNV-106', 1, 'error', 'rule.cnv106'),
  r('CNV-201', 2, 'error', 'rule.cnv201'),
  r('CNV-202', 2, 'error', 'rule.cnv202'),
  r('CNV-203', 2, 'error', 'rule.cnv203'),
  r('CNV-204', 2, 'error', 'rule.cnv204'),
  r('CNV-205', 2, 'error', 'rule.cnv205'),
  r('CNV-206', 2, 'warning', 'rule.cnv206'),
  r('CNV-207', 2, 'error', 'rule.cnv207'),
  r('CNV-208', 2, 'error', 'rule.cnv208'),
  r('CNV-209', 2, 'warning', 'rule.cnv209'),
  r('CNV-210', 2, 'error', 'rule.cnv210'),
  r('CNV-211', 2, 'error', 'rule.cnv211'),
  r('CNV-212', 2, 'error', 'rule.cnv212'),
  r('CNV-220', 2, 'error', 'rule.cnv220'),
  r('CNV-221', 2, 'error', 'rule.cnv221'),
  r('CNV-230', 2, 'error', 'rule.cnv230'),
  r('CNV-231', 2, 'error', 'rule.cnv231'),
  r('CNV-233', 2, 'error', 'rule.cnv233'),
  r('CNV-301', 3, 'error', 'rule.cnv301'),
  r('CNV-302', 3, 'error', 'rule.cnv302'),
  r('CNV-303', 3, 'error', 'rule.cnv303'),
  r('CNV-305', 3, 'error', 'rule.cnv305'),
  r('CNV-401', 4, 'error', 'rule.cnv401'),
  r('CNV-402', 4, 'warning', 'rule.cnv402'),
  r('CNV-403', 4, 'error', 'rule.cnv403'),
  r('CNV-404', 4, 'error', 'rule.cnv404'),
  r('CNV-405', 4, 'error', 'rule.cnv405'),
  r('CNV-407', 4, 'error', 'rule.cnv407'),
  r('CNV-408', 4, 'error', 'rule.cnv408'),
  r('CNV-409', 4, 'error', 'rule.cnv409'),
  r('CNV-410', 4, 'error', 'rule.cnv410'),
  r('CNV-411', 4, 'error', 'rule.cnv411'),
].map((rule) => [rule.code, rule]));
