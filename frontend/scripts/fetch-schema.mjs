import { writeFile } from 'node:fs/promises';
import { get } from 'node:https';
import { resolve } from 'node:path';

const schemaUrl = new URL(process.env.GRAPHQL_SCHEMA_URL ?? 'https://localhost/graphql?sdl');
const outputLocation = resolve(import.meta.dirname, '..', 'schema.graphql');
const header =
  '# Generated from the WeakApp WebApi GraphQL SDL.\n' +
  '# Do not edit by hand. Refresh with `npm run schema:pull`.\n\n';
const rejectUnauthorized = !['localhost', '127.0.0.1'].includes(schemaUrl.hostname);

const schema = await new Promise((resolveSchema, reject) => {
  get(schemaUrl, { rejectUnauthorized }, (response) => {
    if (response.statusCode !== 200) {
      response.resume();
      reject(new Error(`Schema request failed with HTTP ${response.statusCode}.`));
      return;
    }

    let body = '';
    response.setEncoding('utf8');
    response.on('data', (chunk) => {
      body += chunk;
    });
    response.on('end', () => resolveSchema(body));
    response.on('error', reject);
  }).on('error', reject);
});

await writeFile(outputLocation, `${header}${schema}`);
console.log(`Wrote ${outputLocation}`);
