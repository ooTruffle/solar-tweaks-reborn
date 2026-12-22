// Exact original gRPC wire protocol, used only with a genuine vendor-issued JWT.
import { createCipheriv, createDecipheriv, createHash } from 'node:crypto';
const requestKey = Buffer.from('98083EAE6E5242306536EC1CD400B1B24C49B4D7FA5EBC7DA5D3D798842EDEF0', 'hex');
const responseKey = Buffer.from('CE4DA329622C0FA7CDD2FB6777D8E227F7CAF20ABD911F8FAEE4F5B9AD6F5D3F', 'hex');
function varint(value) {
    const result = []; let n = value;
    do { result.push((n & 127) | (n > 127 ? 128 : 0)); n >>>= 7; } while (n);
    return Buffer.from(result);
}
function encryptedMessage(data) {
    const cipher = createCipheriv('aes-256-ecb', requestKey, null);
    return Buffer.concat([cipher.update(JSON.stringify(data), 'utf8'), cipher.final()]).toString('base64');
}
function payload(bytes) {
    let offset = 0;
    function integer() {
        let value = 0, factor = 1;
        for (let count = 0; count < 8 && offset < bytes.length; count++) {
            const byte = bytes[offset++]; value += (byte & 127) * factor;
            if (!(byte & 128)) return value;
            factor *= 128;
        }
        throw new Error('Malformed patch metadata protobuf.');
    }
    while (offset < bytes.length) {
        const tag = integer();
        if ((tag & 7) === 2) {
            const size = integer(), start = offset; offset += size;
            if (offset > bytes.length) throw new Error('Truncated patch metadata protobuf.');
            if (tag >>> 3 === 1) return bytes.subarray(start, offset);
        } else if ((tag & 7) === 0) integer();
        else if ((tag & 7) === 1) offset += 8;
        else if ((tag & 7) === 5) offset += 4;
        else throw new Error('Unsupported patch metadata protobuf.');
    }
    throw new Error('Vendor patch metadata omitted its encrypted payload.');
}
export async function queryBundleUpdates(account, jwt, versions, backendVersion, launcherVersion) {
    const message = Buffer.from(encryptedMessage({
        uuid: account.dashedId, jwt, launcherVersion: backendVersion, buildType: 'PRODUCTION4',
        versions: versions.map(({ minecraft, jarHash, optifineSuperHash = '' }) => ({
            jarHash, blcJarSuperHash: '', blcOptifineJarSuperHash: '',
            mcVersion: minecraft, optifineSuperHash
        }))
    }));
    const protobuf = Buffer.concat([Buffer.from([10]), varint(message.length), message]);
    const frame = Buffer.alloc(5 + protobuf.length);
    frame.writeUInt32BE(protobuf.length, 1); protobuf.copy(frame, 5);
    const child = Bun.spawn([
        'curl', '--http2', '--fail', '--silent', '--show-error', '--max-time', '60',
        '--header', 'Content-Type: application/grpc', '--header', 'TE: trailers',
        '--user-agent', 'Lunar Client Launcher v' + launcherVersion,
        '--data-binary', '@-',
        'https://launchermessenger.badlion.net/versionservice.MinecraftPatcherService/CheckForBulkBundleUpdateV4'
    ], { stdin: 'pipe', stdout: 'pipe', stderr: 'pipe' });
    child.stdin.write(frame); child.stdin.end();
    const [data, , status] = await Promise.all([new Response(child.stdout).arrayBuffer(), new Response(child.stderr).text(), child.exited]);
    const bytes = Buffer.from(data);
    if (status !== 0) throw Object.assign(new Error('Authenticated Badlion metadata request failed; HTTP/2-capable curl is required.'), { code: 'HTTP2_REQUEST_FAILED' });
    if (bytes.length < 5 || bytes[0] !== 0 || bytes.readUInt32BE(1) !== bytes.length - 5) throw Object.assign(new Error('Invalid vendor patch metadata gRPC frame.'), { code: 'INVALID_GRPC_FRAME' });
    const encrypted = Buffer.from(payload(bytes.subarray(5)).toString('utf8'), 'base64');
    const decipher = createDecipheriv('aes-256-ecb', responseKey, null);
    const response = JSON.parse(Buffer.concat([decipher.update(encrypted), decipher.final()]).toString('utf8'));
    return response;
}
export async function verifiedManifest(response) {
    const urls = [response.jsonDownloadUrl, ...(Array.isArray(response.jsonDownloadUrls) ? response.jsonDownloadUrls : [])].filter(value => typeof value === 'string' && value);
    const hash = response.jsonHash;
    if (!/^[a-fA-F0-9]{40}$/.test(hash)) throw new Error('Unsupported official client-manifest checksum format.');
    for (const url of urls) {
        try {
            if (new URL(url).protocol !== 'https:') continue;
            const result = await fetch(url, { signal: AbortSignal.timeout(60000) });
            if (!result.ok) continue;
            const bytes = Buffer.from(await result.arrayBuffer());
            if (createHash('sha1').update(bytes).digest('hex').toLowerCase() !== hash.toLowerCase()) continue;
            // Validate the content, but never include transient URLs or the native
            // response's account-related fields in the public lock manifest.
            JSON.parse(bytes.toString('utf8'));
            return { jsonHash: hash.toLowerCase(), manifestSha256: createHash('sha256').update(bytes).digest('hex') };
        } catch {}
    }
    throw new Error('No official client manifest matched its authenticated vendor checksum.');
}
