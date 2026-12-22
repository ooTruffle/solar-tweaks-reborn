// The operating system differences the runtimes deal with, in one place.
import { spawn } from 'node:child_process';

export const windows = process.platform === 'win32', macos = process.platform === 'darwin';
/** This computer in the names release metadata uses: linux-x64, windows-x64, macos-x64, macos-arm64. */
export const platformKey = (windows ? 'windows' : macos ? 'macos' : process.platform) + '-' + process.arch;
export const executableName = name => windows ? name + '.exe' : name;

const NAMES = { linux: 'Linux', windows: 'Windows', macos: 'macOS', x64: 'x86-64', arm64: 'ARM64' };
export function describePlatform(key = platformKey) {
    return key.split('-').map(part => NAMES[part] ?? part).join(' ');
}

/** The entry of a per-platform table for this computer, or an explanation of which computers it supports. */
export function forPlatform(table, what) {
    const value = table && Object.hasOwn(table, platformKey) ? table[platformKey] : undefined;
    if (value) return value;
    const supported = Object.keys(table ?? {}).map(key => describePlatform(key)).join(', ');
    throw new Error(`${what} is not available for ${describePlatform()}${supported ? `; this release supports ${supported}` : ''}.`);
}

/** Opens a web page in the user's browser; failures are silent because the page is also shown in the progress view. */
export function openBrowser(url) {
    const [command, args] = windows ? ['explorer.exe', [url]] : macos ? ['open', [url]] : ['xdg-open', [url]];
    try {
        const opener = spawn(command, args, { stdio: 'ignore', detached: !windows, windowsHide: true });
        opener.on('error', () => {});
        opener.unref();
    } catch {}
}

/** Spawn options that make a child and everything it starts stoppable together with stopGroup. */
export const groupOptions = windows ? { windowsHide: true } : { detached: true };

/**
 * Asks a child and its descendants to close (as the window's close button does on Windows), or ends them with
 * `force`. On Windows the tree is found through the child's process ID, so it must still be running.
 */
export function stopGroup(child, force = false) {
    if (!child?.pid) return;
    if (windows) {
        const killer = spawn('taskkill', ['/PID', String(child.pid), '/T', ...(force ? ['/F'] : [])], { stdio: 'ignore', windowsHide: true });
        killer.on('error', () => {});
        return;
    }
    try { process.kill(-child.pid, force ? 'SIGKILL' : 'SIGTERM'); }
    catch (error) { if (error.code !== 'ESRCH') throw error; }
}
