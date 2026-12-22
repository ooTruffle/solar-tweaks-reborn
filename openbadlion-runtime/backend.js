import { createHash, randomUUID } from 'node:crypto';
import { constants, createReadStream, createWriteStream } from 'node:fs';
import { mkdir, readdir, readFile, writeFile, open, stat, chmod, rm, rename, copyFile } from 'node:fs/promises';
import { pipeline } from 'node:stream/promises';
import { join, dirname, basename } from 'node:path';
import { cacheDirectory, inside } from './store.js';
import { zipEntries } from './io.js';
import { forPlatform, macos, windows } from './platform.js';

async function installFile(source, target, mode = 0o600) {
    await mkdir(dirname(target), { recursive: true, mode: 0o700 });
    await copyFile(source, target, constants.COPYFILE_FICLONE);
    await chmod(target, mode);
}
export function wanted(name) {
    const pieces = name.split('/');
    const leaf = pieces.at(-1);
    // The current Badlion backend refuses to initialize unless the vendor application executable sits
    // beside its native modules, even though that executable is never run. Copy it (and the macOS
    // Contents/MacOS equivalent) without taking the rest of the Electron application tree.
    if (/^(?:Badlion[ -]?Client(?:\.exe)?|badlion-client)$/i.test(leaf)) {
        if (pieces.length === 1) return leaf;
        const macos = pieces.lastIndexOf('MacOS');
        if (macos >= 0 && macos === pieces.length - 2) return 'MacOS/' + leaf;
    }
    for (const directory of ['native-modules', 'libs']) {
        const index = pieces.lastIndexOf(directory);
        if (index >= 0 && index < pieces.length - 1) return pieces.slice(index).join('/');
    }
    // macOS bundles call the directory "Resources"; the vendor looks for it with that name there.
    const resources = pieces.findIndex(piece => piece.toLowerCase() === 'resources');
    if (resources >= 0 && ['roots.pem', 'debug-log4j2.xml'].includes(pieces.at(-1))) return pieces[resources] + '/' + pieces.at(-1);
    return null;
}

/**
 * The vendor's files are found relative to its executable, so the host runs from where the vendor's own
 * executable would be: beside native-modules on Linux and Windows, in MacOS/ beside them in a macOS bundle.
 */
export const hostExecutable = backend => join(backend, ...(macos ? ['MacOS', 'bun'] : [windows ? 'bun.exe' : 'bun']));
const REQUIRED = {
    appimage: ['native-modules/launcher.node', 'native-modules/libbadlion_js.so', 'libs/optifineinstallwrapper.jar', 'resources/roots.pem'],
    nsis: ['native-modules/launcher.node', 'native-modules/badlion_js.dll', 'libs/optifineinstallwrapper.jar', 'resources/roots.pem', 'Badlion Client.exe'],
    zip: ['native-modules/launcher.node', 'native-modules/libbadlion_js.dylib', 'libs/optifineinstallwrapper.jar', 'Resources/roots.pem']
};

/** Linux: the AppImage unpacks itself. */
async function fromAppImage(image, stage, installed) {
    await chmod(image, 0o700);
    const extract = Bun.spawn([image, '--appimage-extract'], { cwd: stage, stdin: 'ignore', stdout: 'ignore', stderr: 'ignore' });
    if (await extract.exited !== 0) throw new Error('The verified vendor AppImage could not extract its native backend.');
    await collect(join(stage, 'squashfs-root'), installed);
}

/**
 * Windows: the installer is an NSIS program that stores the application as one 7-Zip archive. The archive is
 * located by its signature and header checksum and unpacked with checksum-pinned 7-Zip; the installer never runs.
 */
async function fromInstaller(image, stage, installed, sevenZip) {
    const bytes = await readFile(image), signature = Buffer.from([0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c]);
    let archive;
    for (let at = bytes.indexOf(signature); at >= 0 && !archive; at = bytes.indexOf(signature, at + 1)) {
        if (at + 32 > bytes.length || Bun.hash.crc32(bytes.subarray(at + 12, at + 32)) !== bytes.readUInt32LE(at + 8)) continue;
        const end = at + 32 + Number(bytes.readBigUInt64LE(at + 12)) + Number(bytes.readBigUInt64LE(at + 20));
        if (Number.isSafeInteger(end) && end <= bytes.length) archive = bytes.subarray(at, end);
    }
    if (!archive) throw new Error('The verified vendor installer does not contain its application archive.');
    const archiveFile = join(stage, 'application.7z'), tool = join(stage, '7zr.exe'), unpacked = join(stage, 'application');
    await Promise.all([writeFile(archiveFile, archive), copyFile(sevenZip, tool)]);
    const extract = Bun.spawn([tool, 'x', '-y', '-bso0', '-bsp0', '-o' + unpacked, archiveFile,
        'native-modules', 'libs', 'resources\\roots.pem', 'resources\\debug-log4j2.xml', 'Badlion Client.exe'], { cwd: stage, stdin: 'ignore', stdout: 'ignore', stderr: 'ignore', windowsHide: true });
    if (await extract.exited !== 0) throw new Error('The verified vendor installer could not be unpacked.');
    await rm(archiveFile, { force: true });
    await collect(unpacked, installed);
}

/** macOS: the application bundle is a ZIP archive; only the backend's files are taken from it. */
async function fromBundle(image, installed) {
    for (const entry of await zipEntries(image)) {
        if (entry.directory || entry.link) continue;
        const output = wanted(entry.name);
        if (!output) continue;
        const target = inside(installed, output);
        await mkdir(dirname(target), { recursive: true, mode: 0o700 });
        await writeFile(target, entry.data(), { mode: entry.mode & 0o111 ? 0o700 : 0o600 });
    }
}
async function unpackAsar(file, destination) {
    const handle = await open(file, 'r');
    try {
        const prefix = Buffer.alloc(16);
        await handle.read(prefix, 0, prefix.length, 0);
        const headerSize = prefix.readUInt32LE(4), jsonSize = prefix.readUInt32LE(12);
        if (headerSize > 64 * 1024 * 1024 || jsonSize > headerSize - 8) throw new Error('Invalid vendor ASAR header.');
        const bytes = Buffer.alloc(jsonSize);
        await handle.read(bytes, 0, bytes.length, 16);
        const header = JSON.parse(bytes.toString('utf8'));
        async function visit(entries, prefix = '') {
            for (const [name, item] of Object.entries(entries)) {
                const relative = prefix + name;
                if (item.files) { await visit(item.files, relative + '/'); continue; }
                const output = wanted(relative);
                if (!output || item.link) continue;
                const target = inside(destination, output);
                await mkdir(dirname(target), { recursive: true, mode: 0o700 });
                if (item.unpacked) await installFile(inside(file + '.unpacked', relative), target);
                else {
                    const start = 8 + headerSize + Number(item.offset), size = Number(item.size);
                    if (!Number.isSafeInteger(start) || !Number.isSafeInteger(size) || size < 0 || start < 8 + headerSize || start + size > (await handle.stat()).size) throw new Error('Invalid vendor ASAR file range.');
                    if (size) await pipeline(createReadStream(file, { start, end: start + size - 1 }), createWriteStream(target, { mode: 0o600 }));
                    else await writeFile(target, '', { mode: 0o600 });
                }
            }
        }
        await visit(header.files);
    } finally { await handle.close(); }
}
async function collect(directory, destination, prefix = '') {
    for (const item of await readdir(directory, { withFileTypes: true })) {
        const file = join(directory, item.name), relative = prefix + item.name;
        if (item.isDirectory()) await collect(file, destination, relative + '/');
        else if (item.isFile()) {
            if (item.name === 'app.asar') await unpackAsar(file, destination);
            const output = wanted(relative);
            if (output) await installFile(file, inside(destination, output));
        }
    }
}
/**
 * The vendor's native backend, extracted once per backend release and shared by every instance. The vendor
 * runs it from a read-only application image, so nothing writes here after installation.
 */
export async function prepareBackend(variant, store) {
    const backend = forPlatform(variant.vendor?.backend, 'The Badlion backend'), host = forPlatform(variant.tools?.bun, 'The Bun runtime');
    if (!backend.url || !backend.sha512 || !REQUIRED[backend.format] || !host.sha256) throw new Error('Variant lacks checksum-pinned backend or Bun metadata.');
    if (typeof Bun === 'undefined' || host.version !== 'bun-v' + Bun.version) throw new Error('The native backend requires its pinned bootstrap Bun runtime.');
    // The layout marker forces a re-extract for caches made before the vendor executable was included.
    const identity = createHash('sha256').update(backend.sha512 + ':' + host.sha256 + ':vendor-executable-v1').digest('hex');
    const root = join(cacheDirectory, 'badlion', 'backends'), destination = join(root, identity);
    try {
        if (await readFile(join(destination, '.complete'), 'utf8') === identity && (await stat(hostExecutable(destination))).isFile() && (await stat(join(destination, 'native-modules', 'launcher.node'))).isFile()) return destination;
    } catch (error) { if (error.code !== 'ENOENT') throw error; }
    const [image, sevenZip] = await Promise.all([
        store.object({ url: backend.url, hash: Buffer.from(backend.sha512, 'base64').toString('hex'), algorithm: 'sha512' }),
        backend.format === 'nsis' ? store.object({ ...variant.tools?.sevenZip, algorithm: 'sha256', hash: variant.tools?.sevenZip?.sha256 }) : null]);
    await mkdir(root, { recursive: true, mode: 0o700 });
    const stage = join(root, '.install-' + randomUUID());
    await mkdir(stage, { mode: 0o700 });
    try {
        const installed = join(stage, 'backend');
        await mkdir(installed, { mode: 0o700 });
        if (backend.format === 'appimage') await fromAppImage(image, stage, installed);
        else if (backend.format === 'nsis') await fromInstaller(image, stage, installed, sevenZip);
        else await fromBundle(image, installed);
        for (const path of REQUIRED[backend.format]) {
            if (!(await stat(inside(installed, path))).isFile()) throw new Error('Vendor backend layout is missing ' + basename(path) + '.');
        }
        // Reuse the verified bootstrap runtime as a real copy where the vendor's executable would be.
        await installFile(process.execPath, hostExecutable(installed), 0o700);
        await writeFile(join(installed, '.complete'), identity, { mode: 0o600 });
        try { await rename(installed, destination); }
        catch (error) {
            if (!['ENOTEMPTY', 'EEXIST', 'EPERM'].includes(error.code) || await readFile(join(destination, '.complete'), 'utf8') !== identity) throw error;
        }
        return destination;
    } finally { await rm(stage, { recursive: true, force: true }); }
}
