import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { release } from 'node:os';
import { fetchJSON } from './store.js';

// Mojang's names for this system in version metadata rules and native classifiers.
const OS = { linux: 'linux', win32: 'windows', darwin: 'osx' }[process.platform];
const ARCH = process.arch === 'arm64' ? 'arm64' : 'x86_64';

function allowed(library) {
    if (!library.rules) return true;
    let result = false;
    for (const rule of library.rules) {
        if (rule.features && Object.entries(rule.features).some(([, value]) => value !== false)) continue;
        if (rule.os?.name && rule.os.name !== OS) continue;
        // "x86" in these rules means a 32-bit system, which no supported platform is.
        if (rule.os?.arch && (rule.os.arch === 'x86' || !new RegExp(rule.os.arch).test(ARCH))) continue;
        if (rule.os?.version && !new RegExp(rule.os.version).test(release())) continue;
        result = rule.action === 'allow';
    }
    return result;
}

/**
 * Supplies an isolated, complete vanilla installation; the genuine native patcher owns its modified client,
 * extracted natives, OptiFine and Badlion asset installation. Assets the launcher already holds are copied
 * from it instead of being downloaded again. Returns the Java major version this Minecraft release needs.
 */
export async function prepareMinecraft(version, directory, store, launcherAssets) {
    const manifest = await fetchJSON('https://piston-meta.mojang.com/mc/game/version_manifest_v2.json');
    const entry = manifest.versions.find(item => item.id === version && item.type === 'release');
    if (!entry) throw new Error('The selected Minecraft release is not in Mojang metadata.');
    const game = await store.tree(directory);
    const official = record => {
        if (!record?.url || !record.sha1) throw new Error('Official Minecraft artifact has no checksum.');
        return { url: record.url, hash: record.sha1, size: record.size, mode: 0o600 };
    };
    const metadataFile = await game.install({ ...official(entry), name: `versions/${version}/${version}.json` });
    const metadata = JSON.parse(await readFile(metadataFile, 'utf8'));
    const index = metadata.assetIndex;
    const indexFile = await game.install({ ...official(index), name: `assets/indexes/${index.id}.json` });
    const assets = JSON.parse(await readFile(indexFile, 'utf8'));
    // Every Minecraft version the vendor ships (1.8.9 and newer) uses the hashed object layout.
    if (assets.virtual || assets.map_to_resources) throw new Error('Invalid Minecraft asset layout for this release.');
    const items = new Map([[`versions/${version}/${version}.jar`, official(metadata.downloads.client)]]);
    for (const library of metadata.libraries.filter(allowed)) {
        const downloads = library.downloads;
        if (downloads?.artifact) items.set(`libraries/${downloads.artifact.path}`, official(downloads.artifact));
        const classifier = library.natives?.[OS]?.replace('${arch}', '64');
        if (classifier && downloads?.classifiers?.[classifier]) items.set(`libraries/${downloads.classifiers[classifier].path}`, official(downloads.classifiers[classifier]));
    }
    for (const record of Object.values(assets.objects)) {
        if (!/^[a-f0-9]{40}$/.test(record.hash)) throw new Error('Invalid Minecraft asset checksum.');
        const path = `${record.hash.slice(0, 2)}/${record.hash}`;
        items.set(`assets/objects/${path}`, { url: `https://resources.download.minecraft.net/${path}`, hash: record.hash, size: record.size, mode: 0o600,
            local: launcherAssets ? join(launcherAssets, 'objects', path) : undefined });
    }
    const logging = metadata.logging?.client?.file;
    if (logging) items.set(`assets/log_configs/${logging.id}`, official(logging));
    await game.installAll([...items].map(([name, item]) => ({ ...item, name })));
    await game.save();
    return metadata.javaVersion?.majorVersion || 8;
}
