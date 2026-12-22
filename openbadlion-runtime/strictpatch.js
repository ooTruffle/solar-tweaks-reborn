// Version-pinned strict-mode patch of the vendor's in-game JVMTI agent (libbadlion_js) and status-report
// sender (launcher.node). The agent decrypts every Badlion client class from BLClient.dat and hands the
// clear bytes to a Java hook — Badlion's own net.badlion.clientcommon.hooks.EncryptionHooks — before the
// JVM defines them. The patch rewrites only the XOR-obfuscated name constants that select that hook, so
// the callback lands in this package's StrictHooks, which strips the pinned telemetry producers while the
// vendor's own hook and every other lookup keep running unchanged; the status sender returns before ever
// composing a report. Pins live in strictpins.json beside this file, one entry per analysed backend and
// client build, derived and written by tools/strictpins.py in CI.
import { createHash, randomUUID } from 'node:crypto';
import { constants, readFileSync } from 'node:fs';
import { mkdir, readdir, readFile, writeFile, stat, rm, rename, copyFile, chmod } from 'node:fs/promises';
import { basename, dirname, join } from 'node:path';

const PINS = JSON.parse(readFileSync(new URL('./strictpins.json', import.meta.url), 'utf8'));

// The fixed per-block XOR scheme the vendor agent decodes its name constants with: the keys rotate
// between builds and are recorded per backend in the pin file; the block pairing is the constant.
const VENDOR_HOOK = 'net/badlion/clientcommon/hooks/EncryptionHooks';
const OPENCLIENT_HOOK = 'org/openclient/bootstrap/StrictHooks';

/** The six immediates that encode a name constant under a key set, as the agent's code builds them. */
function immediates(name, keys) {
    const plain = Buffer.alloc(48);
    Buffer.from(name, 'latin1').copy(plain, 0);
    return keys.map((key, index) => plain.readBigUInt64LE(index * 8) ^ key);
}

const littleEndian = value => Buffer.from(Uint8Array.from({ length: 8 }, (_, index) => Number(value >> BigInt(8 * index) & 0xffn)));

/** Per backend build: the pinned files and their byte replacements, generated from the pin entry. */
function agentEntries(pin) {
    const keys = pin.keys.map(value => BigInt(value));
    const vendor = immediates(VENDOR_HOOK, keys), hook = immediates(OPENCLIENT_HOOK, keys);
    return {
        'libbadlion_js.so': {
            sha256: pin.agentSha256,
            replacements: pin.hookNameOffsets.map((offset, index) => ({ offset,
                original: littleEndian(vendor[index % 6]), replacement: littleEndian(hook[index % 6]) }))
        },
        'launcher.node': {
            sha256: pin.launcherNodeSha256,
            replacements: [{ offset: pin.statusSender.offset + 4,
                original: Buffer.from([pin.statusSender.entryByte]), replacement: Buffer.from([0xc3]) }]
        }
    };
}

/** Applies the pinned replacements to a copy of the bytes, verifying every original byte first. */
export function patchAgent(agent, bytes) {
    const patched = Buffer.from(bytes);
    for (const replacement of agent.replacements) {
        const { offset, original } = replacement;
        if (offset + original.length > bytes.length) throw new Error('The Badlion backend is too small to patch.');
        if (!bytes.subarray(offset, offset + original.length).equals(original))
            throw new Error('The Badlion backend no longer matches its pinned patch at 0x' + offset.toString(16) + '.');
        patched.set(replacement.replacement, offset);
    }
    return patched;
}

/** Matches the backend's agent and launcher.node against a pin entry, or returns null. */
async function pinnedFiles(directory) {
    for (const [agentSha256, pin] of Object.entries(PINS.backends)) {
        const agents = agentEntries({ ...pin, agentSha256 });
        const files = [];
        let mismatch = false;
        for (const [name, agent] of Object.entries(agents)) {
            try {
                const bytes = await readFile(join(directory, 'native-modules', name));
                if (createHash('sha256').update(bytes).digest('hex') !== agent.sha256) { mismatch = true; break; }
                files.push({ name, agent, bytes });
            } catch (error) {
                if (error.code !== 'ENOENT') throw error;
                mismatch = true; break;
            }
        }
        if (!mismatch) return files;
    }
    return null;
}

/**
 * A private copy of the shared vendor backend with the strict patches applied to its in-game agent and its
 * status-report sender: every other file is copied, so the verified originals stay untouched. Unknown
 * backend builds fail instead of launching unpatched.
 */
export async function strictBackend(backend) {
    const files = await pinnedFiles(backend);
    if (!files) throw new Error('telemetry=strict does not support this Badlion backend build.');
    const replaced = new Map(files.map(file => ['native-modules/' + file.name, patchAgent(file.agent, file.bytes)]));
    const fingerprint = createHash('sha256').update([...replaced.values()].map(bytes => createHash('sha256').update(bytes).digest('hex')).join('')).digest('hex');
    const identity = files.map(file => file.agent.sha256).join(':') + ':' + fingerprint;
    const root = dirname(backend), destination = join(root, basename(backend) + '-strict');
    try {
        if (await readFile(join(destination, '.complete'), 'utf8') === identity) return { directory: destination, fingerprint };
    } catch (error) { if (error.code !== 'ENOENT') throw error; }
    const stage = join(root, '.strict-' + randomUUID());
    await mkdir(stage, { mode: 0o700 });
    try {
        await copyTree(backend, stage, '', replaced);
        await writeFile(join(stage, '.complete'), identity, { mode: 0o600 });
        try { await rename(stage, destination); }
        catch (error) {
            if (!['ENOTEMPTY', 'EEXIST', 'EPERM'].includes(error.code) || await readFile(join(destination, '.complete'), 'utf8') !== identity) throw error;
            await rm(stage, { recursive: true, force: true });
        }
        return { directory: destination, fingerprint };
    } finally {
        await rm(stage, { recursive: true, force: true });
    }
}

async function copyTree(source, target, prefix, replaced) {
    await mkdir(target, { mode: 0o700, recursive: true });
    for (const entry of await readdir(source, { withFileTypes: true })) {
        const from = join(source, entry.name), to = join(target, entry.name);
        const path = prefix ? prefix + '/' + entry.name : entry.name;
        if (entry.isDirectory()) await copyTree(from, to, path, replaced);
        else if (replaced.has(path)) await writeFile(to, replaced.get(path), { mode: 0o600 });
        else {
            await copyFile(from, to, constants.COPYFILE_FICLONE);
            await chmod(to, (await stat(from)).mode & 0o777);
        }
    }
}

/** Exposed for tests: the pin file and the first backend's generated replacements and encoded names. */
export const strictPatchTable = (() => {
    const [agentSha256, pin] = Object.entries(PINS.backends)[0];
    const keys = pin.keys.map(value => BigInt(value));
    return { backends: PINS.backends, agents: agentEntries({ ...pin, agentSha256 }),
        vendor: immediates(VENDOR_HOOK, keys), hook: immediates(OPENCLIENT_HOOK, keys) };
})();
