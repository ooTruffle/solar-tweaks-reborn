// Archive handling for vendor payloads. Downloads and installation live in store.js.
import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { mkdir, readFile, writeFile, chmod, lstat, readdir, symlink, link } from 'node:fs/promises';
import { dirname, basename, resolve, relative, isAbsolute, join } from 'node:path';
import { inflateRawSync, gunzipSync } from 'node:zlib';
import { inside } from './store.js';

// ZIP central-directory sizes also handle archives whose local headers use data descriptors. Symbolic links
// (macOS application bundles contain them) are listed with `link` set and never produce data.
export async function zipEntries(file) {
    const bytes = await readFile(file);
    let end = bytes.length - 22;
    for (; end >= Math.max(0, bytes.length - 65557); end--) {
        if (bytes.readUInt32LE(end) === 0x06054b50 && end + 22 + bytes.readUInt16LE(end + 20) === bytes.length) break;
    }
    if (end < Math.max(0, bytes.length - 65557)) throw new Error('Invalid ZIP directory');
    if (bytes.readUInt16LE(end + 4) || bytes.readUInt16LE(end + 6)) throw new Error('Multi-volume ZIP unsupported');
    const count = bytes.readUInt16LE(end + 10);
    let offset = bytes.readUInt32LE(end + 16);
    const entries = [];
    for (let i = 0; i < count; i++) {
        if (offset + 46 > bytes.length || bytes.readUInt32LE(offset) !== 0x02014b50) throw new Error('Invalid ZIP entry');
        const flags = bytes.readUInt16LE(offset + 8), method = bytes.readUInt16LE(offset + 10);
        const compressed = bytes.readUInt32LE(offset + 20), size = bytes.readUInt32LE(offset + 24);
        const nameLength = bytes.readUInt16LE(offset + 28), extra = bytes.readUInt16LE(offset + 30), comment = bytes.readUInt16LE(offset + 32);
        const mode = bytes.readUInt32LE(offset + 38) >>> 16;
        const start = bytes.readUInt32LE(offset + 42);
        const name = bytes.toString('utf8', offset + 46, offset + 46 + nameLength);
        inside('/archive', name.replace(/\/$/, '') || '.');
        if (flags & 1 || size === 0xffffffff || compressed === 0xffffffff) throw new Error('Unsupported encrypted or ZIP64 archive');
        const link = (mode & 0xf000) === 0xa000;
        if (start + 30 > bytes.length || bytes.readUInt32LE(start) !== 0x04034b50) throw new Error('Invalid ZIP local header');
        const dataStart = start + 30 + bytes.readUInt16LE(start + 26) + bytes.readUInt16LE(start + 28);
        if (dataStart + compressed > bytes.length) throw new Error('Truncated ZIP data');
        entries.push({ name, mode, link, directory: name.endsWith('/'), data() {
            if (link) throw new Error('Unsupported linked archive entry');
            const source = bytes.subarray(dataStart, dataStart + compressed);
            const output = method === 0 ? source : method === 8 ? inflateRawSync(source, { maxOutputLength: Math.max(size, 1) }) : null;
            if (!output || output.length !== size) throw new Error('Unsupported or corrupt ZIP compression');
            return output;
        } });
        offset += 46 + nameLength + extra + comment;
    }
    return entries;
}

export async function extractZip(file, destination) {
    await mkdir(destination, { recursive: true });
    for (const entry of await zipEntries(file)) {
        const target = inside(destination, entry.name.replace(/\/$/, ''));
        if (entry.directory) await mkdir(target, { recursive: true });
        else { await mkdir(dirname(target), { recursive: true }); await writeFile(target, entry.data(), { mode: entry.mode & 0o111 ? 0o755 : 0o644 }); }
    }
}

// Parse TAR ourselves: never let an archive redirect extraction through an earlier symlink.
export async function extractTarGz(file, destination) {
    const bytes = gunzipSync(await readFile(file));
    const delayedLinks = [];
    let offset = 0, longName, pax = {};
    const text = (block, start, size) => block.toString('utf8', start, start + size).replace(/\0.*$/s, '');
    while (offset + 512 <= bytes.length) {
        const block = bytes.subarray(offset, offset + 512);
        if (block.every(value => value === 0)) break;
        const size = Number.parseInt(text(block, 124, 12).trim() || '0', 8);
        const storedChecksum = Number.parseInt(text(block, 148, 8).trim(), 8);
        const actualChecksum = block.reduce((sum, value, index) => sum + (index >= 148 && index < 156 ? 32 : value), 0);
        if (!Number.isSafeInteger(size) || size < 0 || storedChecksum !== actualChecksum || offset + 512 + size > bytes.length) throw new Error('Invalid TAR header');
        const data = bytes.subarray(offset + 512, offset + 512 + size);
        offset += 512 + Math.ceil(size / 512) * 512;
        const type = text(block, 156, 1);
        if (type === 'L') { longName = data.toString().replace(/\0.*$/s, ''); continue; }
        if (type === 'x' || type === 'g') {
            let p = 0;
            while (p < data.length) {
                const space = data.indexOf(32, p), length = Number(data.toString('ascii', p, space));
                if (!Number.isSafeInteger(length) || length <= 0 || p + length > data.length) throw new Error('Invalid TAR extended header');
                const record = data.toString('utf8', space + 1, p + length - 1), equals = record.indexOf('=');
                pax[record.slice(0, equals)] = record.slice(equals + 1); p += length;
            }
            continue;
        }
        const prefix = text(block, 345, 155);
        const name = (pax.path || longName || (prefix ? `${prefix}/` : '') + text(block, 0, 100)).replace(/^\.\//, '').replace(/\/$/, '');
        longName = undefined;
        if (!name || name === '.') { pax = {}; continue; }
        const target = inside(destination, name);
        if (type === '5') await mkdir(target, { recursive: true });
        else if (type === '' || type === '0') {
            await mkdir(dirname(target), { recursive: true });
            const mode = Number.parseInt(text(block, 100, 8).trim() || '644', 8) & 0o777;
            await writeFile(target, data, { mode }); await chmod(target, mode);
        } else if (type === '1' || type === '2') delayedLinks.push({ target, name: pax.linkpath || text(block, 157, 100), type });
        else throw new Error('Unsupported TAR member type');
        pax = {};
    }
    for (const item of delayedLinks) {
        const resolved = item.type === '1' ? inside(destination, item.name) : resolve(dirname(item.target), item.name);
        if (isAbsolute(item.name) || relative(resolve(destination), resolved).startsWith('..')) throw new Error('TAR link escapes destination');
        await mkdir(dirname(item.target), { recursive: true });
        if (item.type === '1') await link(resolved, item.target);
        else await symlink(item.name, item.target);
    }
}

// Matches the launcher's folder-hash options: root name ignored, dotfiles and symlinks excluded.
export async function lunarFolderHash(directory, root = true) {
    const hash = createHash('sha1');
    if (!root) hash.update(basename(directory));
    const names = (await readdir(directory)).sort((a, b) => a.localeCompare(b));
    for (const name of names) {
        const path = join(directory, name), stat = await lstat(path);
        if (stat.isSymbolicLink()) continue;
        if (stat.isDirectory()) hash.update(await lunarFolderHash(path, false));
        else if (stat.isFile() && !name.startsWith('.')) {
            const child = createHash('sha1').update(name);
            for await (const bytes of createReadStream(path)) child.update(bytes);
            hash.update(child.digest('hex'));
        }
    }
    return hash.digest('hex');
}
