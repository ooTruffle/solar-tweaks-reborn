// Original account protocol: Minecraft session proof, encrypted Lunar JWT, Badlion exchange.
import { randomBytes, randomUUID, createHash, createPublicKey, publicEncrypt, createDecipheriv, constants } from 'node:crypto';
import { setTimeout as delay } from 'node:timers/promises';
import { status } from './control.js';
const cat = (...parts) => Buffer.concat(parts.map(part => Buffer.from(part)));
function varint(value) {
    const out = []; let n = BigInt(value);
    do { out.push(Number(n & 127n) | (n > 127n ? 128 : 0)); n >>= 7n; } while (n);
    return Uint8Array.from(out);
}
function field(number, value) {
    const bytes = Buffer.from(value);
    return cat(varint((number << 3) | 2), varint(bytes.length), bytes);
}
function decode(value) {
    const bytes = Buffer.from(value); let offset = 0;
    const result = new Map();
    function integer() {
        let value = 0n, shift = 0n;
        for (let i = 0; i < 10 && offset < bytes.length; i++) {
            const next = bytes[offset++]; value |= BigInt(next & 127) << shift;
            if (!(next & 128)) return value;
            shift += 7n;
        }
        throw new Error('Malformed authentication protobuf.');
    }
    while (offset < bytes.length) {
        const tag = Number(integer()); let value;
        switch (tag & 7) {
            case 0: value = integer(); break;
            case 1: value = bytes.subarray(offset, offset += 8); break;
            case 2: { const size = Number(integer()); value = bytes.subarray(offset, offset += size); break; }
            case 5: value = bytes.subarray(offset, offset += 4); break;
            default: throw new Error('Unsupported authentication wire type.');
        }
        if (offset > bytes.length) throw new Error('Truncated authentication protobuf.');
        result.set(tag >>> 3, value);
    }
    return result;
}
function wireUuid(id) {
    const hex = id.replaceAll('-', '');
    const high = Buffer.alloc(8), low = Buffer.alloc(8);
    high.writeBigUInt64LE(BigInt('0x' + hex.slice(0, 16)));
    low.writeBigUInt64LE(BigInt('0x' + hex.slice(16)));
    return cat(Uint8Array.of(9), high, Uint8Array.of(17), low);
}
/** A fresh proof per attempt: Mojang rate-limits session joins made in quick succession, and each needs a new challenge. */
async function lunarJWT(account, launcherVersion) {
    for (let attempt = 0; ; attempt++) {
        try { return await requestLunarJWT(account, launcherVersion); }
        catch (error) {
            if (error.status !== 429 || attempt === 3) throw error;
            const seconds = 10 * 2 ** attempt;
            status('Minecraft is rate limiting sign-ins; retrying in ' + seconds + ' seconds.');
            await delay(seconds * 1000);
        }
    }
}
async function requestLunarJWT(account, launcherVersion) {
    const initiator = 'LAUNCHER_BADLION_AUTHENTICATE';
    return new Promise((resolve, reject) => {
        const socket = new WebSocket('wss://authenticator.lunarclientprod.com/launcher-v3', {
            headers: { 'User-Agent': 'Lunar Client Launcher v' + launcherVersion, Accept: 'application/x-protobuf', 'X-Initiator': initiator }
        });
        socket.binaryType = 'arraybuffer';
        let settled = false, sharedSecret;
        const timer = setTimeout(() => finish(new Error('Lunar authentication timed out.')), 20000);
        function finish(error, jwt) {
            if (settled) return;
            settled = true; clearTimeout(timer); socket.close();
            error ? reject(error) : resolve(jwt);
        }
        socket.onopen = () => socket.send(field(1, cat(field(1, cat(field(1, wireUuid(account.id)), field(2, account.name))), field(2, initiator))));
        socket.onerror = () => finish(new Error('Cannot connect to the Lunar authentication service.'));
        socket.onclose = event => { if (!settled) finish(new Error('Lunar authentication closed (' + event.code + ').')); };
        socket.onmessage = async event => {
            try {
                const message = decode(event.data);
                if (message.has(1)) {
                    const challenge = decode(message.get(1));
                    const der = challenge.get(1), nonce = challenge.get(2);
                    const secret = randomBytes(16);
                    sharedSecret = secret;
                    const hash = createHash('sha1').update(secret).update(der).digest();
                    const raw = BigInt('0x' + hash.toString('hex'));
                    const signed = hash[0] & 128 ? raw - (1n << 160n) : raw;
                    const serverId = signed < 0 ? '-' + (-signed).toString(16) : signed.toString(16);
                    const response = await fetch('https://sessionserver.mojang.com/session/minecraft/join', {
                        method: 'POST', headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({ accessToken: account.accessToken, selectedProfile: account.id.replaceAll('-', ''), serverId }),
                        signal: AbortSignal.timeout(15000)
                    });
                    if (response.status !== 204) throw Object.assign(new Error('Minecraft rejected the Lunar session proof (HTTP ' + response.status + ').'), { status: response.status });
                    const key = createPublicKey({ key: der, type: 'spki', format: 'der' });
                    const encrypt = value => publicEncrypt({ key, padding: constants.RSA_PKCS1_PADDING }, value);
                    socket.send(field(2, cat(field(1, encrypt(secret)), field(2, encrypt(nonce)))));
                } else if (message.has(2)) {
                    const encrypted = decode(message.get(2)).get(2);
                    if (!sharedSecret || !encrypted || encrypted.length < 28) throw new Error('Lunar returned an invalid encrypted account token.');
                    const decipher = createDecipheriv('aes-128-gcm', sharedSecret, encrypted.subarray(0, 12));
                    decipher.setAuthTag(encrypted.subarray(encrypted.length - 16));
                    finish(null, Buffer.concat([decipher.update(encrypted.subarray(12, encrypted.length - 16)), decipher.final()]).toString('utf8'));
                } else throw new Error('Unexpected Lunar authentication response.');
            } catch (error) { finish(error); }
        };
    });
}
export async function badlionJWT(account, launcherVersion) {
    const proof = await lunarJWT(account, launcherVersion);
    return new Promise((resolve, reject) => {
        const socket = new WebSocket('wss://owlmessenger.badlion.net/socket.io/?EIO=3&transport=websocket', {
            headers: { 'User-Agent': 'Lunar Client Launcher v' + launcherVersion }
        });
        const uid = randomUUID(), eventName = 'auth-Auth-moonsworthAuth';
        let settled = false, pingTask;
        const timer = setTimeout(() => finish(new Error('Badlion account exchange timed out.')), 30000);
        function finish(error, jwt) {
            if (settled) return;
            settled = true; clearTimeout(timer); clearInterval(pingTask); socket.close();
            error ? reject(error) : resolve(jwt);
        }
        socket.onerror = () => finish(new Error('Cannot connect to the Badlion account service.'));
        socket.onclose = event => { if (!settled) finish(new Error('Badlion account exchange closed (' + event.code + ').')); };
        socket.onmessage = event => {
            try {
                const packet = String(event.data);
                if (packet.startsWith('0')) {
                    const handshake = JSON.parse(packet.slice(1));
                    pingTask = setInterval(() => socket.send('2'), handshake.pingInterval);
                } else if (packet === '2') socket.send('3');
                else if (packet.startsWith('40')) socket.send('42' + JSON.stringify(['grpc', {
                    event: eventName, payload: { jwt: proof, fill_ip: true }, uid
                }]));
                else if (packet.startsWith('42')) {
                    const [name, result] = JSON.parse(packet.slice(2));
                    if (name !== 'grpc' || result?.event !== eventName || result?.uid !== uid) return;
                    if (!result.payload?.success || !result.payload.jwt) throw new Error('Badlion account exchange rejected the Minecraft session.');
                    finish(null, result.payload.jwt);
                } else if (packet.startsWith('44')) throw new Error('Badlion account service rejected the connection.');
            } catch (error) { finish(error); }
        };
    });
}
