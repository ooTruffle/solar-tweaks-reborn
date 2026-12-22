// Own-source account bridge. Credentials stay in stdin/private local storage, never release artifacts.
import { readFile, mkdir, writeFile, rename, chmod } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import { randomUUID } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import { control, status as log } from './control.js';
import { openBrowser } from './platform.js';

const LEGACY_ID = '00000000402b5328';
const LEGACY_SCOPE = 'service::user.auth.xboxlive.com::MBI_SSL';
const inflight = new Map();

function jwtClaims(token) {
    try { return JSON.parse(Buffer.from(token.split('.')[1], 'base64url').toString()); }
    catch { return {}; }
}
async function requestJson(url, options = {}) {
    let response;
    for (let attempt = 0; ; attempt++) {
        const signal = options.signal ? AbortSignal.any([options.signal, AbortSignal.timeout(25000)]) : AbortSignal.timeout(25000);
        response = await fetch(url, { ...options, signal });
        if (response.status !== 429 || attempt === 3) break;
        // Microsoft's edge rate-limits bursts and sends no Retry-After; back off 10/20/40 s like the launcher does.
        const stated = Number(response.headers.get('retry-after'));
        const seconds = stated > 0 ? Math.min(stated, 60) : 10 * 2 ** attempt;
        await response.body?.cancel();
        log('The account service is rate limiting sign-ins; retrying in ' + seconds + ' seconds.');
        await delay(seconds * 1000, undefined, { signal: options.signal });
    }
    let body;
    try { body = await response.json(); } catch { body = {}; }
    if (!response.ok) {
        const error = new Error(`Account service rejected the request (HTTP ${response.status}${body.XErr ? ', Xbox ' + body.XErr : ''}${body.error ? ', ' + body.error : ''}).`);
        error.status = response.status;
        error.code = body.error;
        throw error;
    }
    return body;
}
async function form(url, body, signal) {
    return requestJson(url, { method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' }, body: new URLSearchParams(body), signal });
}
async function json(url, body, signal) {
    return requestJson(url, { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: JSON.stringify(body), signal });
}
function authSettings(clientId) {
    return clientId === LEGACY_ID
        ? { clientId, endpoint: 'https://login.live.com/oauth20_token.srf', scope: LEGACY_SCOPE, ticket: 't' }
        : { clientId, endpoint: 'https://login.microsoftonline.com/consumers/oauth2/v2.0/token', scope: 'XboxLive.signin offline_access', ticket: 'd' };
}
async function validate(session, expectedId, signal) {
    const profile = await requestJson('https://api.minecraftservices.com/minecraft/profile', { headers: { Authorization: 'Bearer ' + session.accessToken }, signal });
    if (!profile.id || !profile.name) throw new Error('Microsoft account has no Minecraft Java profile.');
    const id = profile.id.replaceAll('-', '').toLowerCase();
    if (expectedId && id !== expectedId) throw new Error('Microsoft sign-in does not match the Minecraft account selected in the launcher.');
    const claims = jwtClaims(session.accessToken);
    const expiresAt = claims.exp ? new Date(claims.exp * 1000).toISOString() : session.expiresAt;
    if (!expiresAt || Date.parse(expiresAt) <= Date.now()) throw new Error('The Minecraft session has expired.');
    return { ...session, id, name: profile.name, xuid: String(claims.xuid ?? session.xuid ?? ''), expiresAt };
}
async function xboxSession(msa, settings, previousRefresh, signal) {
    const xbox = await json('https://user.auth.xboxlive.com/user/authenticate', {
        Properties: { AuthMethod: 'RPS', SiteName: 'user.auth.xboxlive.com', RpsTicket: settings.ticket + '=' + msa.access_token },
        RelyingParty: 'http://auth.xboxlive.com', TokenType: 'JWT'
    }, signal);
    const xsts = await json('https://xsts.auth.xboxlive.com/xsts/authorize', {
        Properties: { SandboxId: 'RETAIL', UserTokens: [xbox.Token] }, RelyingParty: 'rp://api.minecraftservices.com/', TokenType: 'JWT'
    }, signal);
    const mc = await json('https://api.minecraftservices.com/authentication/login_with_xbox', {
        identityToken: 'XBL3.0 x=' + xsts.DisplayClaims.xui[0].uhs + ';' + xsts.Token
    }, signal);
    return {
        accessToken: mc.access_token, expiresAt: new Date(Date.now() + mc.expires_in * 1000).toISOString(),
        refreshToken: msa.refresh_token || previousRefresh, clientId: settings.clientId,
        tokenEndpoint: settings.endpoint, scope: settings.scope, ticket: settings.ticket
    };
}
async function refresh(session, signal) {
    if (!session.refreshToken || !session.clientId) throw new Error('No Microsoft refresh token is available. Sign in again.');
    const settings = authSettings(session.clientId);
    const msa = await form(settings.endpoint, { client_id: settings.clientId, grant_type: 'refresh_token', refresh_token: session.refreshToken, scope: settings.scope }, signal);
    return xboxSession(msa, settings, session.refreshToken, signal);
}
async function interactive(signal) {
    const settings = authSettings(LEGACY_ID);
    const code = await form('https://login.live.com/oauth20_connect.srf', { client_id: settings.clientId, scope: settings.scope, response_type: 'device_code' }, signal);
    if (!code.device_code || !code.user_code || !code.verification_uri) throw new Error('Microsoft returned an incomplete device sign-in request.');
    const url = new URL(code.verification_uri_complete || code.verification_uri);
    if (!code.verification_uri_complete) url.searchParams.set('otc', code.user_code);
    control('OPENCLIENT_AUTH_CODE ' + url.href + ' ' + code.user_code);
    log('Sign in with Microsoft in your browser. The code grants this local client Minecraft access.');
    openBrowser(url.href);
    const deadline = Date.now() + (code.expires_in || 900) * 1000;
    let interval = (code.interval || 5) * 1000;
    while (Date.now() < deadline) {
        await delay(interval, undefined, { signal });
        try {
            const msa = await form(settings.endpoint, { client_id: settings.clientId, device_code: code.device_code, grant_type: 'urn:ietf:params:oauth:grant-type:device_code' }, signal);
            const session = await xboxSession(msa, settings, undefined, signal);
            control('OPENCLIENT_AUTH_DONE');
            return session;
        } catch (error) {
            if (error.code === 'authorization_pending') continue;
            if (error.code === 'slow_down') { interval += 5000; continue; }
            throw error;
        }
    }
    throw new Error('Microsoft device sign-in expired before authorization.');
}
async function prismSession(gameDirectory, id, token) {
    let directory = resolve(gameDirectory);
    for (let depth = 0; depth < 8; depth++) {
        try {
            const store = JSON.parse(await readFile(join(directory, 'accounts.json'), 'utf8'));
            if (Array.isArray(store.accounts) && store.formatVersion) {
                const account = store.accounts.find(item => item.profile?.id?.replaceAll('-', '').toLowerCase() === id);
                if (account?.msa?.refresh_token && account['msa-client-id']) {
                    return { accessToken: token || account.ygg?.token, refreshToken: account.msa.refresh_token,
                        clientId: account['msa-client-id'], ...authSettings(account['msa-client-id']) };
                }
            }
        } catch (error) { if (!['ENOENT', 'ENOTDIR'].includes(error.code) && !(error instanceof SyntaxError)) throw error; }
        const parent = dirname(directory);
        if (parent === directory) break;
        directory = parent;
    }
    return null;
}
async function resolveInternal(input) {
    process.umask(0o077);
    input.signal?.throwIfAborted();
    const args = input.gameArguments || [];
    const arg = name => { const index = args.indexOf(name); return index < 0 ? undefined : args[index + 1]; };
    const expected = input.forceInteractive ? undefined : (input.accountId || arg('--uuid'))?.replaceAll('-', '').toLowerCase();
    if (expected && !/^[a-f0-9]{32}$/.test(expected)) throw new Error('Invalid selected Minecraft account identity.');
    const providedToken = arg('--accessToken');
    const directory = join(input.workDirectory, 'auth/accounts');
    let session = input.credentials ? { ...input.credentials } : null;
    if (!session && expected && !input.forceInteractive) {
        try { session = JSON.parse(await readFile(join(directory, expected + '.json'), 'utf8')); }
        catch (error) { if (error.code !== 'ENOENT') throw new Error('The private OpenClient account cache cannot be read.'); }
        if (!session) session = await prismSession(input.gameDirectory, expected, providedToken);
    }
    if (session && !input.forceInteractive) {
        const suppliedExpiry = jwtClaims(providedToken || '').exp || 0;
        if (suppliedExpiry > (jwtClaims(session.accessToken || '').exp || 0)) session.accessToken = providedToken;
        if (input.forceRefresh || (jwtClaims(session.accessToken || '').exp || 0) * 1000 < Date.now() + 60000)
            session = await refresh(session, input.signal);
        try { session = await validate(session, expected, input.signal); }
        catch (error) {
            if (error.status !== 401 || input.forceRefresh) throw error;
            session = await validate(await refresh(session, input.signal), expected, input.signal);
        }
    } else {
        session = await validate(await interactive(input.signal), expected, input.signal);
    }
    input.signal?.throwIfAborted();
    if (!session.refreshToken) throw new Error('Microsoft did not provide a renewable account session.');
    await mkdir(directory, { recursive: true, mode: 0o700 });
    await chmod(directory, 0o700);
    const file = join(directory, session.id + '.json');
    const temporary = file + '.' + randomUUID() + '.tmp';
    await writeFile(temporary, JSON.stringify(session), { mode: 0o600 });
    await rename(temporary, file);
    await chmod(file, 0o600);
    console.log('[OpenClient] Microsoft verified Minecraft account ' + session.name + '.');
    return session;
}
export async function resolveSession(input) {
    const key = input.workDirectory + ':' + (input.forceInteractive ? 'interactive' : 'selected');
    if (inflight.has(key)) return inflight.get(key);
    const promise = resolveInternal(input);
    inflight.set(key, promise);
    try { return await promise; } finally { inflight.delete(key); }
}
