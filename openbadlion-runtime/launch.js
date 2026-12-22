import { readFile, mkdir, rm, rmdir, writeFile } from 'node:fs/promises';
import { dirname, join, isAbsolute } from 'node:path';
import { resolveSession } from './session.js';
import { badlionJWT } from './auth.js';
import { prepareBackend, hostExecutable } from './backend.js';
import { prepareMinecraft } from './minecraft.js';
import { acquireLock, cacheDirectory, createStore, reporter } from './store.js';
import { control, status, ready, failure, launchRequest, finish } from './control.js';
import { windows } from './platform.js';
import { readSettings } from './telemetry.js';
import { strictBackend } from './strictpatch.js';
import { prepareSolarTweaks } from './solar-tweaks.js';

process.umask(0o077);
let phase;
function log(message) { if (message !== phase) status(phase = message); }
function argument(args, key) {
    const index = args.indexOf(key);
    return index >= 0 ? args[index + 1] : undefined;
}

/** The launcher's own Java when it is the major version this Minecraft release needs; otherwise the vendor installs one. */
async function selectedJava(executable, required) {
    if (!executable || !isAbsolute(executable)) return null;
    try {
        const release = await readFile(join(dirname(dirname(executable)), 'release'), 'utf8');
        return Number(release.match(/^JAVA_VERSION="(?:1\.)?(\d+)/m)?.[1]) === required ? dirname(executable) : null;
    } catch { return null; }
}

/**
 * Earlier packages gave the client a home directory inside the instance. Removes what they kept there for the
 * vendor (its account cache and its download cache); anything other programs wrote there is left to the user.
 */
async function retireInstanceHome(home) {
    await Promise.all([
        rm(join(home, '.config', 'Badlion Client'), { recursive: true, force: true }),
        rm(join(home, '.cache', 'Badlion Client'), { recursive: true, force: true }),
        rm(join(cacheDirectory, 'badlion', 'vendor-cache'), { recursive: true, force: true }),
        rm(join(cacheDirectory, 'badlion', 'vendor-cache.lock'), { force: true })]);
    for (const directory of [join(home, '.config'), join(home, '.cache'), home]) {
        try { await rmdir(directory); }
        catch (error) { if (!['ENOENT', 'ENOTEMPTY'].includes(error.code)) throw error; }
    }
}

const SAFE = /^(?:telemetry=strict (?:does not support this Badlion backend build|could not patch)|The setting solarTweaks [^\r\n]+|Solar Tweaks [^\r\n]+|OpenBadlion (?:requires|cannot run)|The (?:Badlion backend|Bun runtime) is not available|Bootstrap |Invalid native bootstrap|Invalid Badlion variant|This Badlion variant|Variant lacks|Artifact |Unsafe artifact|Metadata request|The selected Minecraft|Official Minecraft|Invalid Minecraft|Account service rejected|Microsoft |No Microsoft refresh token|Invalid selected Minecraft account|The private OpenClient account cache|The Minecraft session|The Microsoft session|Lunar authentication|Cannot connect to the|Minecraft rejected the Lunar|Lunar returned an invalid|Malformed authentication|Truncated authentication|Unsupported authentication|Unexpected Lunar authentication|Badlion account|Invalid bootstrap memory|The verified vendor|Vendor backend layout|Invalid vendor ASAR|The native backend requires|The original native backend|Badlion (?:rejected|could not)|Launch interrupted|[A-Za-z ]+ failed with native status -?\d+\.)/;

async function main() {
    if (typeof Bun === 'undefined') throw new Error('OpenBadlion requires its packaged Bun runtime.');
    const { input, parentGone } = await launchRequest();
    if (input.schemaVersion !== 1 || !Array.isArray(input.gameArguments) || !input.gameArguments.every(value => typeof value === 'string') || !isAbsolute(input.gameDirectory || '') || !isAbsolute(input.workDirectory || '')) throw new Error('Invalid native bootstrap input.');
    const variantPath = input.variantPath || join(dirname(import.meta.dir), 'variant.json');
    const variant = JSON.parse(await readFile(variantPath, 'utf8'));
    if (variant.schemaVersion !== 1 || variant.client !== 'badlion' || !variant.vendor?.backend || !variant.launcherVersion || !/^\d+\.\d+(?:\.\d+)?$/.test(variant.minecraft || '') || !['badlion', 'badlion-optifine'].includes(variant.module)) throw new Error('Invalid Badlion variant metadata.');
    if (variant.module === 'badlion-optifine' && variant.family !== '1.8') throw new Error('This Badlion variant does not support OptiFine.');
    const settings = await readSettings(input.gameDirectory, 'OpenBadlion', { solarTweaks: true });
    if (settings.telemetry === 'off')
        console.log('[OpenBadlion] telemetry=off has no separable Badlion channel to refuse; docs/telemetry.md lists the shared native traffic.');
    const memory = Number(input.maxMemoryMiB);
    if (!Number.isInteger(memory) || memory < 256 || memory > 1048576) throw new Error('Invalid bootstrap memory limit.');
    const solarTweaks = await prepareSolarTweaks(settings, { gameDirectory: input.gameDirectory, workDirectory: input.workDirectory });
    const game = join(input.workDirectory, 'game');
    let child, result = null, terminating = false, killTimer;
    const stop = signal => {
        if (terminating) return;
        terminating = true; result = signal === 'SIGINT' ? 130 : 143;
        // Before the native host exists there is nothing to close: end here.
        if (!child) { finish(result); return; }
        // Windows has no termination signal: closing the host's input asks it to close the client, as a signal does elsewhere.
        if (windows) child.stdin.end(); else child.kill(signal);
        killTimer = setTimeout(() => child.kill('SIGKILL'), 10000);
    };
    const onInterrupt = () => stop('SIGINT'), onTerminate = () => stop('SIGTERM');
    process.on('SIGINT', onInterrupt); process.on('SIGTERM', onTerminate);
    // A launcher's "kill" ends the bootstrap JVM without warning; the client must not outlive it.
    parentGone.then(onTerminate);

    await Promise.all([
        mkdir(game, { recursive: true, mode: 0o700 }),
        // Earlier packages kept a private copy of the backend in every instance.
        rm(join(input.workDirectory, 'backends'), { recursive: true, force: true }),
        retireInstanceHome(join(input.workDirectory, 'data'))]);
    const title = variant.name ?? 'Badlion';
    const progress = reporter(control, () => log(`Downloading ${title}`));
    const store = createStore({ userAgent: `Lunar Client Launcher v${variant.launcherVersion}`, progress });
    log('Checking client files');
    async function signIn() {
        const session = await resolveSession(input);
        const id = session.id.replaceAll('-', '').toLowerCase();
        if (!/^[a-f0-9]{32}$/.test(id) || !session.xuid) throw new Error('The Microsoft session is missing a valid Minecraft or Xbox identity.');
        const account = {
            id, name: session.name, accessToken: session.accessToken, xuid: String(session.xuid),
            dashedId: id.slice(0, 8) + '-' + id.slice(8, 12) + '-' + id.slice(12, 16) + '-' + id.slice(16, 20) + '-' + id.slice(20)
        };
        return { session, account, jwt: await badlionJWT(account, variant.launcherVersion) };
    }
    // Downloads and account sign-in do not depend on each other.
    const [backend, javaMajor, { session, account, jwt }] = await Promise.all([
        prepareBackend(variant, store), prepareMinecraft(variant.minecraft, game, store, argument(input.gameArguments, '--assetsDir')),
        signIn()]);
    const javaBin = await selectedJava(input.javaExecutable, javaMajor);
    progress.busy();
    // The vendor's per-user cache was written for one launcher at a time.
    const unlock = await acquireLock(join(cacheDirectory, 'badlion', 'prepare.lock'),
        { wait: true, onWait: () => log('Waiting for another Badlion launch to finish preparing') });
    let locked = true;
    const release = () => { if (locked) { locked = false; return unlock(); } };
    try {
        log(`Preparing ${title}`);
        const dimension = key => {
            const value = Number(argument(input.gameArguments, key));
            return Number.isInteger(value) && value >= 1 && value <= 16384 ? value : (key === '--width' ? 854 : 480);
        };
        // The backend and the game run with the user's own home, as under the vendor's launcher: its settings
        // and Java runtimes live in the usual per-user places, and anything started from the game (a browser,
        // audio, other tools) sees its normal configuration. Only the Minecraft directory is per instance.
        const env = { ...process.env };
                // Never propagate bootstrap agents/coremods into the actual game.
        for (const key of ['JAVA_TOOL_OPTIONS', '_JAVA_OPTIONS', 'JDK_JAVA_OPTIONS', 'NODE_OPTIONS', 'NODE_PATH', 'CLASSPATH']) delete env[key];
        let gameBackend = backend;
        const javaOptions = [];
        if (solarTweaks) {
            log('Attaching the Solar Tweaks agent');
            javaOptions.push(solarTweaks.javaagent);
        }
        if (settings.telemetry === 'strict') {
            if (/\s/.test(input.bootstrapJar)) throw new Error('telemetry=strict could not patch a bootstrap path containing spaces.');
            log('Preparing strict telemetry suppression');
            // The patched agent hands Badlion's decrypted classes to the bootstrap jar's StrictHooks.
            // The game JVM inherits this process's environment (the vendor reads /proc/<parent>/environ),
            // and the -javaagent loads StrictHooks before the first encrypted class is defined; the
            // vendor's own JRE runs the game because its external-Java probe cannot parse the JVM's
            // "Picked up JAVA_TOOL_OPTIONS" banner that this injection necessarily produces.
            const strict = await strictBackend(backend);
            gameBackend = strict.directory;
            // The vendor agent resolves its hook class from a native thread, whose FindClass sees only
            // the bootstrap loader: the hook must ride the boot classpath, with the Gson the pin-file
            // reader needs beside it from the game's own libraries.
            const gson = (await Array.fromAsync(new Bun.Glob('libraries/com/google/code/gson/gson/*/gson-*.jar').scan({ cwd: game, onlyFiles: true })))[0];
            if (!gson) throw new Error('telemetry=strict could not find the game\'s Gson library.');
            javaOptions.push('-Xbootclasspath/a:' + input.bootstrapJar + ':' + join(game, gson),
                '-Dopenclient.telemetryClient=badlion',
                '-Dopenclient.telemetryFingerprint=' + strict.fingerprint,
                '-Dopenclient.telemetryReceipt=' + join(input.workDirectory, 'telemetry-strict.log'));
        }
        // Any injected Java options make the vendor's external-Java probe reject the environment, so the
        // vendor's own JRE runs the game instead of a launcher-supplied one.
        if (javaOptions.length) env.JAVA_TOOL_OPTIONS = javaOptions.join(' ');
        // Every log the session writes also lands in the Prism console, tagged, so one view has
        // the whole picture. Vendor paths resolve per platform and skip silently when absent.
        const mirrors = [];
        const stopMirrors = () => { while (mirrors.length) (mirrors.pop())(); };
        const redactLine = (text) => {
            for (const secret of [session.accessToken, session.refreshToken, jwt].filter(Boolean))
                text = text.replaceAll(secret, '<redacted>');
            return text.replace(/eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+/g, '<redacted>');
        };
        const followFile = (path, tag, fromEnd = false) => {
            let offset = -1;  // -1 = first sighting: skip any pre-existing backlog when fromEnd
            const pump = async () => {
                try {
                    const file = Bun.file(path);
                    if (!await file.exists()) return;
                    if (offset < 0) offset = fromEnd ? file.size : 0;
                    if (file.size < offset) offset = 0;  // rotated/replaced: replay the new file
                    if (file.size <= offset) return;
                    const fresh = await file.slice(offset, file.size).text();
                    offset = file.size;
                    for (const raw of fresh.split('\n')) {
                        const line = raw.replace(/\r$/, '');
                        if (!line || line.includes('[DEBUG2]')) continue; // encrypted per-session blobs: noise only
                        console.log(`[${tag}] ${redactLine(line)}`);
                    }
                } catch (error) { /* rotated or mid-write: retried next tick */ }
            };
            const timer = setInterval(pump, 250);
            timer.unref?.();
            return () => clearInterval(timer);
        };
        const followNewest = (directory, prefix, tag) => {
            let current = null, stop = null;
            const resolve = async () => {
                try {
                    const entries = await Array.fromAsync(new Bun.Glob(prefix + '*.log').scan({ cwd: directory, onlyFiles: true }));
                    if (!entries.length) return;
                    const newest = entries.sort().pop();
                    if (newest === current) return;
                    current = newest;
                    if (stop) stop();
                    stop = followFile(join(directory, newest), tag);
                } catch (error) { /* directory not created yet */ }
            };
            const timer = setInterval(resolve, 1000);
            timer.unref?.();
            const halt = () => { clearInterval(timer); if (stop) stop(); };
            mirrors.push(halt);
        };
        const home = process.env.HOME || process.env.USERPROFILE || '';
        const vendorLogDir = process.platform === 'win32'
            ? join(process.env.APPDATA || join(home, 'AppData', 'Roaming'), 'Badlion Client', 'logs', 'launcher')
            : process.platform === 'darwin'
                ? join(home, 'Library', 'Application Support', 'Badlion Client', 'logs', 'launcher')
                : join(home, '.config', 'Badlion Client', 'logs', 'launcher');
        followNewest(vendorLogDir, 'launcher-', 'blc-host');
        followNewest(join(game, 'logs', 'blclient', 'mcinject'), 'mcinject-', 'mcinject');
        followNewest(join(game, 'logs', 'blclient', 'js'), 'js-', 'blclient-js');
        mirrors.push(followFile(join(game, 'logs', 'blclient', 'minecraft', 'latest.log'), 'minecraft', true));
        mirrors.push(followFile(join(input.workDirectory, 'telemetry-strict.log'), 'strict'));
        mirrors.push(followFile(join(input.workDirectory, 'cosmetic-forgery.log'), 'forgery'));
        child = Bun.spawn([hostExecutable(gameBackend), join(import.meta.dir, 'native-host.cjs')], {
            cwd: gameBackend, env, stdin: 'pipe', stdout: 'pipe', stderr: 'pipe', windowsHide: true
        });
        child.stdin.write(JSON.stringify({
            account, badlionJwt: jwt, backend: gameBackend, minecraft: game, javaBin: javaOptions.length ? undefined : javaBin,
            memory: '-Xmx' + memory + 'm', width: dimension('--width'), height: dimension('--height'),
            version: variant.minecraft, optifine: variant.module === 'badlion-optifine'
        }) + '\n');
        // Stays open: the host treats its closing as this process having been killed.
        child.stdin.flush();
        const secrets = [session.accessToken, session.refreshToken, jwt].filter(Boolean);
        let shown = false, lastMessage;
        async function consume(stream) {
            const decoder = new TextDecoder(); let buffer = '';
            function line(value) {
                if (value === 'OPENCLIENT_READY') { shown = true; ready(); release(); return; }
                if (/^OPENCLIENT_PROGRESS (?:busy|percent \d{1,3})$/.test(value)) { if (!shown) control(value); return; }
                if (value === 'OPENBADLION_GAME_EXIT' || value === 'OPENBADLION_LAUNCH_FAILED') {
                    if (!terminating) result = value === 'OPENBADLION_GAME_EXIT' ? 0 : 1;
                    // Vendor C++ static destructors can block after the client has exited.
                    child.kill('SIGKILL');
                } else if (value.startsWith('[OpenBadlion] ')) {
                    for (const secret of secrets) value = value.replaceAll(secret, '<redacted>');
                    lastMessage = value.slice('[OpenBadlion] '.length).replace(/eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+/g, '<redacted>');
                    if (!shown) log(lastMessage);
                }
                // Raw native diagnostics may include command lines/account payloads.
            }
            for await (const chunk of stream) {
                buffer += decoder.decode(chunk, { stream: true });
                let end;
                while ((end = buffer.indexOf('\n')) >= 0) { line(buffer.slice(0, end).replace(/\r$/, '')); buffer = buffer.slice(end + 1); }
                if (buffer.length > 1024 * 1024) buffer = '';
            }
            if (buffer) line(buffer);
        }
        await Promise.all([consume(child.stdout), consume(child.stderr)]);
        const status = await child.exited;
        // Native-host termination without an explicit lifecycle receipt is failure.
        const code = result ?? (status || 1);
        if (code !== 0 && !shown && !terminating) {
            const message = lastMessage && SAFE.test(lastMessage) ? lastMessage : 'The original native backend failed.';
            console.log('[OpenBadlion] ' + message);
            failure(message);
        }
        return code;
    } finally {
        clearTimeout(killTimer);
        process.off('SIGINT', onInterrupt); process.off('SIGTERM', onTerminate);
        await release();
    }
}

let code;
try { code = await main(); }
catch (error) {
    // Never print arbitrary parser/network errors: they may quote credential input.
    const message = SAFE.test(String(error.message)) ? String(error.message) : 'Launch preparation failed; no credentials were logged.';
    console.log('[OpenBadlion] ' + message);
    failure(message);
    code = 1;
}
finish(code);
