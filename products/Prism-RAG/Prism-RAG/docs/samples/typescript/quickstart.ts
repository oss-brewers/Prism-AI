// Upload a document, wait for its ingestion, retrieve passages and ask for a cited answer. Run with PRISM_RAG_URL and
// PRISM_RAG_API_KEY set, after npm install @prismrag/client: node quickstart.ts <dataset-id> <file>
import { readFile } from 'node:fs/promises';
import { basename } from 'node:path';

import { createPrismRag } from '@prismrag/client';

const [dataset = '', file = ''] = process.argv.slice(2);
const prism = createPrismRag({ baseUrl: process.env.PRISM_RAG_URL ?? '', apiKey: process.env.PRISM_RAG_API_KEY ?? '' });

const content = new Blob([await readFile(file)]);
const uploaded = await prism.datasets.upload(dataset, content, basename(file), { autoParse: true });
const document = await prism.documents.waitForIngestion(dataset, uploaded.id);
console.log(`${document.name}: ${document.status}, ${String(document.stats.chunks)} chunks`);

const question = `What does ${document.name} say?`;
const { data: found } = await prism.api.POST('/rag/v1/retrieval', { body: { question, datasets: [dataset] } });
for (const chunk of found?.chunks ?? []) {
  console.log(`${Number(chunk.relevance).toFixed(2)} ${chunk.documentName} p.${chunk.pages.join(',')}`);
}

for await (const answer of prism.answers.ask({ question, datasets: [dataset] })) {
  if (answer.event === 'content.delta') {
    process.stdout.write(answer.data.text);
  }
}

console.log();
