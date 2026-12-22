// Optional attachment of a user-supplied Solar Tweaks Java agent to the Badlion game JVM.
import { open, readFile, stat } from 'node:fs/promises';
import { isAbsolute, join, resolve } from 'node:path';

const AGENT_NAME = 'solar-engine.jar';
const CONFIG_NAME = 'config.json';
// JAVA_TOOL_OPTIONS is parsed on whitespace, and the vendor reconstructs the game JVM environment from it.
// Keep paths out of the shell-like syntax and out of the '=' / ',' forms that reconstruction mangles.
const UNSAFE_OPTION_PATH = /[\s=,]/;

function resolveSetting(value, gameDirectory, fallback) {
    if (!value) return fallback;
    return isAbsolute(value) ? value : resolve(gameDirectory, value);
}

async function requiredFile(path, description) {
    let info;
    try { info = await stat(path); }
    catch (error) {
        if (error.code === 'ENOENT') throw new Error(`Solar Tweaks ${description} was not found at ${path}.`);
        throw error;
    }
    if (!info.isFile()) throw new Error(`Solar Tweaks ${description} is not a file at ${path}.`);
}

async function isJar(path) {
    let file;
    try {
        file = await open(path, 'r');
        const header = Buffer.alloc(4);
        const { bytesRead } = await file.read(header, 0, 4, 0);
        return bytesRead === 4 && header[0] === 0x50 && header[1] === 0x4b && header[2] === 0x03 && header[3] === 0x04;
    } catch { throw new Error(`Solar Tweaks agent could not be read at ${path}.`); }
    finally { if (file) await file.close(); }
}

/**
 * Resolves and validates the Solar Tweaks files when solarTweaks=on. Returns null when the option is off.
 * The agent and its configuration are always supplied by the player; nothing is downloaded or bundled here.
 */
export async function prepareSolarTweaks(settings, { gameDirectory, workDirectory }) {
    if (settings.solarTweaks !== 'on') return null;
    const directory = join(workDirectory, 'solar-tweaks');
    const agent = resolveSetting(settings.solarTweaksJar, gameDirectory, join(directory, AGENT_NAME));
    const config = resolveSetting(settings.solarTweaksConfig, gameDirectory, join(directory, CONFIG_NAME));
    for (const [description, path] of [['agent', agent], ['config', config]]) {
        if (UNSAFE_OPTION_PATH.test(path))
            throw new Error(`Solar Tweaks ${description} path must not contain spaces, '=' or ',': ${path}`);
        await requiredFile(path, description);
    }
    if (!await isJar(agent)) throw new Error('Solar Tweaks agent is not a JAR file.');
    let parsed;
    let text;
    try { text = await readFile(config, 'utf8'); }
    catch { throw new Error(`Solar Tweaks config could not be read at ${config}.`); }
    try { parsed = JSON.parse(text); }
    catch { throw new Error('Solar Tweaks config is not valid JSON.'); }
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed))
        throw new Error('Solar Tweaks config must be a JSON object.');
    return { agent, config, javaagent: `-javaagent:${agent}=${config}` };
}
