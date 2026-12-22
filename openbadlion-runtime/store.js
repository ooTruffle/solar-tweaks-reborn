// Checksum-verified downloads shared by every instance, and cheap re-checks of what is already installed.
import { createHash, randomUUID } from 'node:crypto';
import { constants, createReadStream, createWriteStream } from 'node:fs';
import { mkdir, readFile, writeFile, rename, rm, copyFile, chmod, stat, open } from 'node:fs/promises';
import { dirname, join, resolve, relative, isAbsolute } from 'node:path';
import { homedir } from 'node:os';
import { Readable, Transform } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { setTimeout as delay } from 'node:timers/promises';

/** The per-user cache each OS expects: XDG on Linux, ~/Library/Caches on macOS, %LOCALAPPDATA% on Windows. */
function userCache() {
    if (process.platform === 'win32') return process.env.LOCALAPPDATA || join(homedir(), 'AppData', 'Local');
    if (process.platform === 'darwin') return join(homedir(), 'Library', 'Caches');
    return process.env.XDG_CACHE_HOME || join(homedir(), '.cache');
}
export const cacheDirectory = join(userCache(), 'openclients');
const HEX_LENGTH = { sha1: 40, sha256: 64, sha512: 128 };

export function inside(root, name) {
    if (typeof name !== 'string' || !name || name.includes('\0') || name.includes('\\') || isAbsolute(name) || name.split('/').includes('..'))
        throw new Error('Unsafe artifact path.');
    const result = resolve(root, name);
    if (relative(resolve(root), result).startsWith('..') || result === resolve(root)) throw new Error('Artifact path escapes its destination.');
    return result;
}

export async function digest(file, algorithm = 'sha1') {
    const hash = createHash(algorithm);
    for await (const chunk of createReadStream(file)) hash.update(chunk);
    return hash.digest('hex');
}

export async function atomicJSON(file, value, mode = 0o600) {
    await mkdir(dirname(file), { recursive: true, mode: 0o700 });
    const temporary = `${file}.${randomUUID()}.tmp`;
    try {
        await writeFile(temporary, JSON.stringify(value), { mode, flag: 'wx' });
        await rename(temporary, file);
    } finally { await rm(temporary, { force: true }); }
}

export async function concurrent(items, fn, count = 12) {
    let next = 0;
    await Promise.all(Array.from({ length: Math.min(count, items.length) }, async () => {
        while (next < items.length) { const index = next++; await fn(items[index], index); }
    }));
}

export async function fetchJSON(url, signal) {
    if (new URL(url).protocol !== 'https:') throw new Error('Metadata requests must use HTTPS.');
    const timeout = AbortSignal.timeout(30000);
    const response = await fetch(url, { signal: signal ? AbortSignal.any([signal, timeout]) : timeout });
    if (!response.ok || new URL(response.url).protocol !== 'https:') throw new Error(`Metadata request failed (HTTP ${response.status}).`);
    return response.json();
}

/**
 * A lock file holding its owner's process ID; one left behind by a process that no longer exists is taken over.
 * Returns the release function, or null when another live process holds it and `wait` is not set.
 */
export async function acquireLock(path, { wait = false, signal, onWait } = {}) {
    await mkdir(dirname(path), { recursive: true, mode: 0o700 });
    for (let waited = false; ; ) {
        let handle;
        try { handle = await open(path, 'wx', 0o600); }
        catch (error) { if (error.code !== 'EEXIST') throw error; }
        if (handle) {
            try { await handle.writeFile(String(process.pid)); } finally { await handle.close(); }
            return () => rm(path, { force: true });
        }
        let alive = true;
        try {
            const owner = Number((await readFile(path, 'utf8')).trim());
            // An empty file belongs to a process that is between creating and writing it.
            if (Number.isSafeInteger(owner) && owner > 0) {
                try { process.kill(owner, 0); } catch (probe) { alive = probe.code !== 'ESRCH'; }
            } else alive = Date.now() - (await stat(path)).mtimeMs < 10000;
        } catch (error) { if (error.code !== 'ENOENT') throw error; alive = false; }
        if (!alive) { await rm(path, { force: true }); continue; }
        if (!wait) return null;
        if (!waited) { waited = true; onWait?.(); }
        await delay(500, undefined, signal ? { signal } : undefined);
    }
}

/**
 * Download progress for the bootstrap's progress view. Only bytes that actually have to be fetched are counted,
 * so the bar describes the remaining wait rather than files that are already present.
 */
export function reporter(write = line => console.log(line), onStart) {
    let done = 0, total = 0, timer = null, sent = '';
    function emit() {
        timer = null;
        const line = total > 0 ? `OPENCLIENT_PROGRESS bytes ${Math.max(0, Math.min(done, total))} ${total}` : 'OPENCLIENT_PROGRESS busy';
        if (line !== sent) write(sent = line);
    }
    function schedule() {
        if (timer) return;
        timer = setTimeout(emit, 100);
        timer.unref?.();
    }
    return {
        /** Announces bytes that will be downloaded; a negative amount takes back a failed attempt's. */
        expect(bytes) {
            if (!bytes) return;
            if (total === 0 && bytes > 0) onStart?.();
            total = Math.max(0, total + bytes);
            schedule();
        },
        advance(bytes) { done += bytes; schedule(); },
        /** The remaining work has no measurable size. */
        busy() { done = total = 0; clearTimeout(timer); emit(); }
    };
}

export function createStore({ signal, userAgent = 'OpenClients/1.0', progress = reporter(() => {}), cache = cacheDirectory } = {}) {
    const inflight = new Map();
    const check = () => signal?.throwIfAborted();

    function normalize(spec) {
        const algorithm = spec.algorithm ?? 'sha1', hash = String(spec.hash ?? '').toLowerCase();
        if (!HEX_LENGTH[algorithm] || !new RegExp(`^[a-f0-9]{${HEX_LENGTH[algorithm]}}$`).test(hash)) throw new Error('Artifact has no valid checksum.');
        return { ...spec, algorithm, hash };
    }
    const objectPath = spec => join(cache, 'objects', spec.algorithm, spec.hash);
    async function isFile(path) {
        try { return (await stat(path)).isFile(); }
        catch (error) { if (!['ENOENT', 'ENOTDIR'].includes(error.code)) throw error; return false; }
    }

    async function download(spec, file) {
        await mkdir(dirname(file), { recursive: true, mode: 0o700 });
        const temporary = `${file}.${randomUUID()}.tmp`;
        let failure = 'Artifact download failed.';
        try {
            for (const source of [spec.url, spec.fallbackUrl].filter(Boolean)) {
                if (new URL(source).protocol !== 'https:') throw new Error('Artifact downloads must use HTTPS.');
                let received = 0, announced = 0;
                try {
                    const timeout = AbortSignal.timeout(600000);
                    const response = await fetch(source, { headers: { 'User-Agent': userAgent }, signal: signal ? AbortSignal.any([signal, timeout]) : timeout });
                    if (!response.ok || !response.body || new URL(response.url).protocol !== 'https:') {
                        await response.body?.cancel();
                        failure = `Artifact download failed (HTTP ${response.status}).`;
                        continue;
                    }
                    if (!spec.expected) progress.expect(announced = Number(response.headers.get('content-length')) || 0);
                    const actual = createHash(spec.algorithm);
                    const meter = new Transform({ transform(chunk, encoding, done) { actual.update(chunk); received += chunk.length; progress.advance(chunk.length); done(null, chunk); } });
                    await pipeline(Readable.fromWeb(response.body), meter, createWriteStream(temporary, { mode: 0o600 }), signal ? { signal } : {});
                    if (actual.digest('hex') !== spec.hash) throw new Error('Artifact checksum mismatch.');
                    await rename(temporary, file);
                    return file;
                } catch (error) {
                    if (signal?.aborted) throw error;
                    // Give back what this attempt reported so a retry does not overshoot the bar.
                    progress.advance(-received);
                    progress.expect(-announced);
                    failure = /^Artifact /.test(error.message) ? error.message : 'Artifact download failed.';
                }
            }
            throw new Error(failure);
        } finally { await rm(temporary, { force: true }); }
    }

    /** A verified copy of the file: one the launcher already has, the shared cache, or a fresh download. */
    async function object(input) {
        const spec = normalize(input), key = `${spec.algorithm}/${spec.hash}`;
        if (inflight.has(key)) return inflight.get(key);
        const promise = (async () => {
            const file = objectPath(spec);
            for (const candidate of [file, spec.local].filter(Boolean)) {
                if (await isFile(candidate) && await digest(candidate, spec.algorithm) === spec.hash) return candidate;
            }
            check();
            return download(spec, file);
        })();
        inflight.set(key, promise);
        try { return await promise; } finally { inflight.delete(key); }
    }

    /**
     * The files this software installs below one directory. Each is stamped with its checksum, size and
     * modification time, so an unchanged file is accepted with one stat instead of being hashed again.
     */
    async function tree(root) {
        const stampFile = join(root, '.openclient-files.json');
        let state = { files: {}, notes: {} }, dirty = false;
        try {
            const saved = JSON.parse(await readFile(stampFile, 'utf8'));
            if (saved && typeof saved.files === 'object' && typeof saved.notes === 'object') state = saved;
        } catch (error) { if (error.code !== 'ENOENT' && !(error instanceof SyntaxError)) throw error; }
        const wanted = new Set();

        async function current(spec) {
            const path = inside(root, spec.name), id = `${spec.algorithm}:${spec.hash}`;
            let info;
            try { info = await stat(path); }
            catch (error) { if (!['ENOENT', 'ENOTDIR'].includes(error.code)) throw error; return false; }
            if (!info.isFile()) return false;
            const stamp = state.files[spec.name];
            if (stamp && stamp[0] === id && stamp[1] === info.size && stamp[2] === Math.trunc(info.mtimeMs)) return true;
            if (await digest(path, spec.algorithm) !== spec.hash) return false;
            state.files[spec.name] = [id, info.size, Math.trunc(info.mtimeMs)];
            dirty = true;
            return true;
        }

        /** Installs every item ({ name, url, hash, algorithm?, size?, local?, fallbackUrl?, mode? }); returns how many changed. */
        async function installAll(items, count = 12) {
            const missing = [];
            await concurrent(items.map(normalize), async spec => { wanted.add(spec.name); if (!await current(spec)) missing.push(spec); }, 32);
            for (const spec of missing) {
                if (!(spec.size > 0) || await isFile(objectPath(spec)) || (spec.local && await isFile(spec.local))) continue;
                progress.expect(spec.size);
                spec.expected = true;
            }
            await concurrent(missing, async spec => {
                check();
                const source = await object(spec), destination = inside(root, spec.name);
                await mkdir(dirname(destination), { recursive: true });
                const temporary = `${destination}.${randomUUID()}.tmp`;
                try {
                    // A reflink where the filesystem supports it: no second copy on disk, and no shared writable data.
                    await copyFile(source, temporary, constants.COPYFILE_FICLONE);
                    await chmod(temporary, spec.mode ?? 0o644);
                    await rename(temporary, destination);
                } finally { await rm(temporary, { force: true }); }
                const info = await stat(destination);
                state.files[spec.name] = [`${spec.algorithm}:${spec.hash}`, info.size, Math.trunc(info.mtimeMs)];
                dirty = true;
            }, count);
            return missing.length;
        }

        return {
            root,
            path: name => inside(root, name),
            installAll,
            async install(item) { await installAll([item]); return inside(root, item.name); },
            /** Removes previously installed files below the given prefixes that this launch no longer asked for. */
            async prune(prefixes) {
                for (const name of Object.keys(state.files)) {
                    if (wanted.has(name) || !prefixes.some(prefix => name.startsWith(prefix))) continue;
                    await rm(inside(root, name), { force: true });
                    delete state.files[name];
                    dirty = true;
                }
            },
            note: key => state.notes[key],
            setNote(key, value) { if (state.notes[key] !== value) { state.notes[key] = value; dirty = true; } },
            async save() { if (dirty) { await atomicJSON(stampFile, state); dirty = false; } }
        };
    }

    return { object, tree };
}
