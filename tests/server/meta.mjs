import { writeFileSync } from 'node:fs';
const [, , file, guid, name, version] = process.argv;
writeFileSync(file, JSON.stringify({ category: 'Metadata', changelog: '', description: '', guid, name, overview: '', owner: '', targetAbi: '12.0.0.0', timestamp: '2026-01-01T00:00:00Z', version, status: 'Active', autoUpdate: false, assemblies: [] }));
