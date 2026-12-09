let active;

export async function request(path, method = 'GET', body = null) {
    const response = await fetch(path, {
        method,
        credentials: 'same-origin',
        ...(body && { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
    });
    const json = response.headers.get('content-type')?.includes('json');
    return { status: response.status, data: json ? await response.json() : null };
}

export function bindComposer(element, receiver) {
    element.addEventListener('keydown', event => {
        if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
            event.preventDefault();
            receiver.invokeMethodAsync('Submit');
        }
    });
}

export async function stream(thread, question, debug, receiver) {
    const controller = new AbortController();
    active = controller;
    try {
        const response = await fetch(`/api/threads/${thread}/messages/stream`, {
            method: 'POST', credentials: 'same-origin', signal: controller.signal,
            headers: { 'Content-Type': 'application/json', 'Accept': 'text/event-stream' },
            body: JSON.stringify({ question, debug })
        });
        if (!response.ok) return response.status;
        let pending = '';
        for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
            pending += chunk;
            let separator;
            while ((separator = /\r?\n\r?\n/.exec(pending))) {
                const frame = pending.slice(0, separator.index);
                pending = pending.slice(separator.index + separator[0].length);
                const data = frame.split(/\r?\n/).filter(line => line.startsWith('data:'));
                if (data.length) {
                    const event = JSON.parse(data.map(line => line.slice(5).replace(/^ /, '')).join('\n'));
                    await receiver.invokeMethodAsync('Receive', event);
                }
            }
        }
        return 200;
    } catch (error) {
        if (error.name === 'AbortError') return 0;
        throw error;
    } finally {
        if (active === controller) active = undefined;
    }
}

export function stop() {
    active?.abort();
}
