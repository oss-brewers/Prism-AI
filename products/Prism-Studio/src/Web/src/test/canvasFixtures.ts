// The shared canvas fixtures (tests/fixtures/canvas): the node catalogue by kind and the golden documents with their findings, which the
// server's ValidatorParityTests read as well (L03, section 3.3).
import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import type { NodeDescriptor } from '@/api/pending';
import type { CanvasDocument } from '@/canvas/document';

export const canvasFixtures = resolve(__dirname, '../../../../tests/fixtures/canvas');

export interface CatalogueFixture {
  categories: { id: string; name: string }[];
  kinds: Record<'agent' | 'team' | 'flow' | 'context', NodeDescriptor[]>;
}

export function catalogueFixture(): CatalogueFixture {
  return JSON.parse(readFileSync(join(canvasFixtures, 'catalogue.json'), 'utf8')) as CatalogueFixture;
}

export interface GoldenDocument {
  name: string;
  description: string;
  capabilities: string[];
  document: CanvasDocument;
  expected: { code: string; nodeId?: string; pointer?: string }[];
}

export function goldenDocuments(): GoldenDocument[] {
  const dir = join(canvasFixtures, 'golden');
  return readdirSync(dir).filter((f) => f.endsWith('.json')).sort().map((f) => JSON.parse(readFileSync(join(dir, f), 'utf8')) as GoldenDocument);
}
