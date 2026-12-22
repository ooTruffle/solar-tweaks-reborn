// Messages for the bootstrap's progress view travel on stderr. Stdout is inherited by the launcher and
// carries only what belongs in its console, so game output never passes through the waiting bootstrap JVM.
export function control(line) { process.stderr.write(line.replace(/[\r\n]+/g, ' ') + '\n'); }
export const status = message => control('OPENCLIENT_STATUS ' + message);
export const ready = () => control('OPENCLIENT_READY');
export const failure = message => control('OPENCLIENT_ERROR ' + message);

/**
 * The bootstrap's launch request: one JSON line on stdin. The bootstrap then keeps stdin open for as long as it
 * lives, so `parentGone` settles when it has ended in any way, including being killed by the launcher.
 */
export async function launchRequest() {
    const reader = Bun.stdin.stream().getReader(), decoder = new TextDecoder();
    let text = '';
    for (;;) {
        const { value, done } = await reader.read();
        if (done) throw new Error('Bootstrap input ended before the launch request.');
        text += decoder.decode(value, { stream: true });
        if (text.length > 4 * 1024 * 1024) throw new Error('Bootstrap input exceeds its size limit.');
        const end = text.indexOf('\n');
        if (end < 0) continue;
        const parentGone = (async () => { try { while (!(await reader.read()).done); } catch {} })();
        return { input: JSON.parse(text.slice(0, end)), parentGone };
    }
}

/** Ends the process once its console output is written; the stdin watch would otherwise keep it alive. */
export function finish(code) { process.stdout.write('', () => process.exit(code)); }
