// CI-only metadata query. Credentials stay in environment/stdin and private temp state.
import { mkdtemp, rm } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { resolveSession } from './session.js';
import { badlionJWT } from './auth.js';
import { queryBundleUpdates, verifiedManifest } from './patcher.js';
process.umask(0o077);
let temporary;
let stage = 'input';
try {
    const input = await Bun.stdin.json();
    const clientId = process.env.BADLION_MICROSOFT_CLIENT_ID;
    const refreshToken = process.env.BADLION_MICROSOFT_REFRESH_TOKEN;
    if (!clientId || !refreshToken) throw new Error('Protected dedicated Minecraft CI account secrets are required.');
    temporary = await mkdtemp(join(tmpdir(), 'openbadlion-discovery-'));
    stage = 'microsoft-session';
    const account = await resolveSession({
        schemaVersion: 1, gameDirectory: temporary, workDirectory: temporary, gameArguments: [],
        credentials: { clientId, refreshToken }, forceRefresh: true
    });
    const id = account.id.replaceAll('-', '').toLowerCase();
    account.dashedId = id.slice(0, 8) + '-' + id.slice(8, 12) + '-' + id.slice(12, 16) + '-' + id.slice(16, 20) + '-' + id.slice(20);
    stage = 'vendor-authentication';
    const jwt = await badlionJWT(account, input.launcherVersion);
    stage = 'patch-metadata';
    const bundle = await queryBundleUpdates(account, jwt, input.versions, input.backend.version, input.launcherVersion);
    const builds = {};
    for (const version of input.versions) {
        stage = 'patch-metadata-' + version.minecraft;
        const response = bundle.versions?.[version.minecraft];
        if (response?.available !== true || !response.jsonHash) {
            const flags = Object.fromEntries(Object.entries({ launcherVersionSupported: bundle.launcherVersionSupported, ...response })
                .filter(([key, value]) => /^[A-Za-z]{1,50}$/.test(key) && ['boolean', 'number'].includes(typeof value)));
            throw Object.assign(new Error('The authenticated vendor API withheld an available client manifest.'), { code: 'MANIFEST_HASH_WITHHELD', flags });
        }
        stage = 'manifest-verification-' + version.minecraft;
        const manifest = await verifiedManifest(response);
        builds[version.minecraft] = { channel: 'PRODUCTION4', ...manifest };
    }
    console.log('OPENBADLION_BUILD_METADATA ' + JSON.stringify(builds));
} catch (error) {
    // Only controlled stage/code/status values may leave this secret-bearing job.
    const code = typeof error.code === 'string' && /^[A-Za-z_]{1,80}$/.test(error.code) ? error.code : '';
    console.error('OPENBADLION_DISCOVERY_ERROR ' + JSON.stringify({ stage, code, status: Number(error.status) || null, flags: error.flags }));
    process.exitCode = 1;
} finally {
    if (temporary) await rm(temporary, { recursive: true, force: true });
}
