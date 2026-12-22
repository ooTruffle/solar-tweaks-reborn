// Pinned Bun hosts the original Node-API backend, including account RPC/JVMTI.
const crypto = require('node:crypto');
const path = require('node:path');
const readline = require('node:readline');
const { constants: osConstants } = require('node:os');
process.umask(0o077);
const log = message => console.log('[OpenBadlion] ' + message);
let api, launched = false, stopping = false, poll;
function callback(method, ...args) {
    return new Promise((resolve, reject) => {
        try { api[method](...args, resolve); } catch (error) { reject(error); }
    });
}
function requireZero(code, stage) {
    if (code !== 0) throw new Error(stage + ' failed with native status ' + code + '.');
}
// The native backend reports its work as a rapid stream of typed events. The view shows one steady line per
// native call, and a percentage only while the backend is reporting one.
let percent;
function phase(text) {
    percent = undefined;
    log(text);
    console.log('OPENCLIENT_PROGRESS busy');
}
function progress(value) {
    let update;
    try { update = JSON.parse(value); } catch { return; }
    const amount = Number.parseInt(update?.percent, 10);
    if (!Number.isFinite(amount) || amount < 0 || amount > 100 || amount === percent) return;
    percent = amount;
    console.log('OPENCLIENT_PROGRESS percent ' + amount);
}
function encryptedOAuth(value) {
    // Vendor newMicrosoftOAuth wire encoding; this does not replace authentication.
    const cipher = crypto.createCipheriv('aes-256-ecb', Buffer.from('CE4DA329622C0FA7CDD2FB6777D8E227F7CAF20ABD911F8FAEE4F5B9AD6F5D3F', 'hex'), null);
    return Buffer.concat([cipher.update(JSON.stringify(value), 'utf8'), cipher.final()]).toString('base64');
}
function stop() {
    stopping = true;
    if (api) {
        try { api.closeClient(() => {}); } catch {}
    }
}
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, stop);
async function launch(config) {
    // Resolve the vendor addon's own symbols before Node's exported globals (Linux only; other systems
    // have no such flag and keep each library's symbols separate anyway).
    const binding = { exports: {} }, { RTLD_NOW, RTLD_DEEPBIND } = osConstants.dlopen ?? {};
    process.dlopen(binding, path.join(config.backend, 'native-modules', 'launcher.node'), RTLD_DEEPBIND ? RTLD_NOW | RTLD_DEEPBIND : RTLD_NOW);
    api = binding.exports;
    api.messageBroker(() => {}, () => {});
    api.setMinecraftDir(config.minecraft + path.sep);
    api.setAdditionalArgs(config.memory, config.width, config.height, false, false, true,
        'forever', 'forever', false, false, false, 102400);
    log('Verifying the official Badlion account token.');
    if (!await callback('setJWT', config.badlionJwt)) throw new Error('Badlion rejected its account token.');
    const oauth = JSON.parse(await callback('newMicrosoftOAuth', encryptedOAuth({
        accessToken: config.account.accessToken, mojangUuid: config.account.id,
        mojangUserId: config.account.xuid, displayName: config.account.name, gamerTag: ''
    })));
    if (oauth.error) throw new Error('Badlion could not register the Microsoft account.');
    // Native Java installation also supplies vendor-supported modern runtimes.
    phase('Checking the Badlion Java runtime');
    requireZero(await callback('checkForJavaVersion', progress), 'Vendor Java installation');
    if (config.javaBin) requireZero(await callback('setJavaDir', config.javaBin), 'Java selection');
    if (config.optifine) {
        const installed = await callback('hasOptifineInstalled', config.version, false, false, 4);
        if (installed !== 0) {
            phase('Installing OptiFine');
            requireZero(await callback('installOptifine', config.version, false, false, 4, progress), 'OptiFine installation');
        }
    }
    if (stopping) throw new Error('Launch interrupted.');
    phase('Checking for Badlion updates');
    requireZero(await callback('checkForJarUpdates', config.account.dashedId, config.version, false, false, 4, config.optifine, progress), 'Stable client update');
    if (stopping) throw new Error('Launch interrupted.');
    phase('Starting Badlion');
    requireZero(await new Promise((resolve, reject) => {
        try { api.launchClient(config.version, config.optifine, false, false, 4, () => {}, resolve, ''); }
        catch (error) { reject(error); }
    }), 'Client launch');
    launched = true;
    // The native account and cosmetic services stay active in this process until the game exits.
    // launchClient's callback indicates startup, not process completion.
    let observedOpen = api.isClientOpen();
    if (observedOpen) console.log('OPENCLIENT_READY');
    poll = setInterval(() => {
        try {
            const open = api.isClientOpen();
            if (open && !observedOpen) {
                observedOpen = true;
                console.log('OPENCLIENT_READY');
            } else if (!open) {
                clearInterval(poll);
                console.log(observedOpen ? 'OPENBADLION_GAME_EXIT' : 'OPENBADLION_LAUNCH_FAILED');
                // Normally the parent ends this process; without one, vendor destructors could hang it.
                if (orphaned) process.kill(process.pid, 'SIGKILL');
            }
        } catch {
            clearInterval(poll); console.log('OPENBADLION_LAUNCH_FAILED');
        }
    }, 1000);
    if (stopping) stop();
}
const reader = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
// The parent keeps this pipe open; it closes only when the parent is gone, however it ended.
let orphaned = false;
reader.once('close', () => {
    orphaned = true;
    stop();
    if (!launched) process.kill(process.pid, 'SIGKILL');
});
reader.once('line', async line => {
    try { await launch(JSON.parse(line)); }
    catch (error) {
        // Native errors may contain authentication payloads: only known integration
        // stage messages are public. Raw vendor output is filtered by the parent.
        const message = String(error.message);
        log(/^(Badlion (rejected|could not)|Launch interrupted|[A-Za-z ]+ failed with native status -?\d+\.)/.test(message) ? message : 'The original native backend failed.');
        if (launched) stop();
        console.log('OPENBADLION_LAUNCH_FAILED');
    }
});
