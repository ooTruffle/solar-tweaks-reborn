// The player's choice about the client's optional telemetry, and the local proxy that enforces it.
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { createServer, connect } from 'node:net';

const SETTINGS_FILE = 'openclient.properties';

function template(project, solarTweaks) {
    return `# ${project} settings, read at every launch.
#
# telemetry=on     the client sends the telemetry its vendor built in (the default).
# telemetry=off    refuse telemetry that has a separate host or vendor switch; required and mixed services remain.
# telemetry=strict also strips the pinned telemetry producers out of Badlion's decrypted client classes before
#                  they can put anything on the shared gRPC connection, and stops the backend's own status
#                  reports, by version-pinned patches of the native backend. Unsupported builds refuse to launch.
# See docs/telemetry.md in the ${project} repository for the exact traffic and limits.
telemetry=on
` + (solarTweaks ? `
# solarTweaks=off  do not attach a Solar Tweaks agent (the default).
# solarTweaks=on   attach a Solar Tweaks Java agent to the game JVM before Minecraft loads.
#                  OpenBadlion does not download one: place solar-engine.jar and config.json in
#                  .openclient/solar-tweaks/ under this Minecraft directory, or set solarTweaksJar= and solarTweaksConfig=
#                  to absolute paths or paths relative to this Minecraft directory. A Badlion-compatible
#                  Solar Engine build is included in the repository under solar-tweaks/.
#                  This is a third-party modification of Badlion Client. It is not supported by Badlion, can
#                  trip its integrity checks and can get your account banned on servers that forbid it.
#                  Agent and config paths must not contain spaces, '=' or ',' because the vendor reconstructs
#                  the game JVM environment from these options. See docs/solar-tweaks.md.
solarTweaks=off
` : '');
}

/** Reads <instance>/minecraft/openclient.properties, creating it with the defaults on first launch. */
export async function readSettings(gameDirectory, project, { solarTweaks = false } = {}) {
    const file = join(gameDirectory, SETTINGS_FILE);
    let text;
    try { text = await readFile(file, 'utf8'); }
    catch (error) {
        if (error.code !== 'ENOENT') throw error;
        text = template(project, solarTweaks);
        await writeFile(file, text, { mode: 0o644, flag: 'wx' }).catch(error => { if (error.code !== 'EEXIST') throw error; });
    }
    const values = {};
    for (const line of text.split(/\r?\n/)) {
        const match = line.match(/^\s*([A-Za-z.]+)\s*[=:]\s*(.*?)\s*$/);
        if (match && !line.trimStart().startsWith('#')) values[match[1].toLowerCase()] = match[2];
    }
    const telemetry = (values.telemetry ?? 'on').toLowerCase();
    if (!['on', 'off', 'strict'].includes(telemetry)) throw new Error(`The setting telemetry in ${SETTINGS_FILE} must be on, off or strict.`);
    const settings = { telemetry };
    if (solarTweaks) {
        const enabled = (values.solartweaks ?? 'off').toLowerCase();
        if (!['on', 'off'].includes(enabled)) throw new Error(`The setting solarTweaks in ${SETTINGS_FILE} must be on or off.`);
        settings.solarTweaks = enabled;
        settings.solarTweaksJar = values.solartweaksjar || null;
        settings.solarTweaksConfig = values.solartweaksconfig || null;
    }
    return settings;
}

/**
 * A local HTTPS proxy (HTTP CONNECT) for the client: connections to the refused hosts and their subdomains are
 * answered with 403, everything else is passed through as an untouched TLS tunnel. Only this computer can reach it.
 */
export function telemetryFilter(refusedHosts, onRefused = () => {}) {
    const refused = host => refusedHosts.some(item => host === item || host.endsWith('.' + item));
    const server = createServer(client => {
        let head = Buffer.alloc(0);
        client.on('error', () => {});
        client.setTimeout(30000, () => client.destroy());
        const reply = status => client.end(`HTTP/1.1 ${status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n`);
        function request(chunk) {
            head = Buffer.concat([head, chunk]);
            const end = head.indexOf('\r\n\r\n');
            if (end < 0) { if (head.length > 16384) client.destroy(); return; }
            client.off('data', request);
            client.pause();
            client.setTimeout(0);
            const target = /^CONNECT (\[[0-9A-Fa-f:.]+\]|[^\s:\/]+):(\d{1,5}) HTTP\/1\.[01]\r\n/.exec(head.toString('latin1', 0, end + 2));
            if (!target) return reply('405 Method Not Allowed');
            const host = target[1].replace(/^\[|\]$/g, '').toLowerCase().replace(/\.$/, ''), port = Number(target[2]);
            if (port < 1 || port > 65535) return reply('400 Bad Request');
            if (refused(host)) { onRefused(host); return reply('403 Forbidden'); }
            let established = false;
            const upstream = connect({ host, port }, () => {
                established = true;
                client.write('HTTP/1.1 200 Connection Established\r\n\r\n');
                const early = head.subarray(end + 4);
                if (early.length) upstream.write(early);
                upstream.pipe(client);
                client.pipe(upstream);
                client.resume();
            });
            upstream.on('error', () => { if (established) client.destroy(); else reply('502 Bad Gateway'); });
            upstream.on('close', () => { if (established) client.destroy(); });
            client.on('close', () => upstream.destroy());
        }
        client.on('data', request);
    });
    return new Promise((resolve, reject) => {
        server.once('error', reject);
        server.listen(0, '127.0.0.1', () => {
            server.unref();
            resolve({ port: server.address().port, close: () => new Promise(done => server.close(() => done())) });
        });
    });
}

/** JVM system properties that send the client's Java HTTPS through the filter (Minecraft's own connections set their own proxy). */
export const javaProxyArguments = port => [`-Dhttps.proxyHost=127.0.0.1`, `-Dhttps.proxyPort=${port}`];

/** The same for native code in the client process that follows the usual proxy environment variables (libcurl). */
export const proxyEnvironment = port => ({ https_proxy: `http://127.0.0.1:${port}`, no_proxy: 'localhost,127.0.0.1,::1' });
