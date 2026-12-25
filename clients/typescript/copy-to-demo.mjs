// The demo page of the server uses the same client. It is kept there compiled, so that running the server needs no Node.
import { cpSync } from 'node:fs';
cpSync(new URL('dist', import.meta.url), new URL('../../src/SimFeed.Server/wwwroot/simfeed', import.meta.url), { recursive: true, filter: f => !/\.(d\.ts|map)$/.test(f) });
