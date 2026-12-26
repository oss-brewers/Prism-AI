// Upload a document, wait for its ingestion, and ask an assistant about it. Run with PRISM_RAG_URL and
// PRISM_RAG_API_KEY set, after npm install @prismrag/client: node quickstart.ts <dataset-id> <assistant-id> <file>
import { readFile } from 'node:fs/promises';
import { basename } from 'node:path';

import { createPrismRag } from '@prismrag/client';

const [dataset = '', assistant = '', file = ''] = process.argv.slice(2);
const prism = createPrismRag({ baseUrl: process.env.PRISM_RAG_URL ?? '', apiKey: process.env.PRISM_RAG_API_KEY ?? '' });

const content = new Blob([await readFile(file)]);
const uploaded = await prism.datasets.upload(dataset, content, basename(file), { autoParse: true });
const document = await prism.documents.waitForIngestion(dataset, uploaded.id);
console.log(`${document.name}: ${document.status}, ${String(document.stats.chunks)} chunks`);

for await (const answer of prism.assistants.ask(assistant, `What does ${document.name} say?`)) {
  if (answer.event === 'content.delta') {
    process.stdout.write(answer.data.text ?? '');
  }
}

console.log();
