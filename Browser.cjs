'use strict';
const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { performance } = require('node:perf_hooks');
const { setTimeout: sleep } = require('node:timers/promises');
const budget = 20000;
const profiles = path.resolve(os.tmpdir(), 'SwiftDesk-');
const pending = new Map();
const lines = createInterface({ input: process.stdin, crlfDelay: Infinity });
let child, engine, current, sequence = 0;
class Notice extends Error {}

function browserPath(choice) {
    const roots = [process.env.ProgramFiles, process.env['ProgramFiles(x86)'], process.env.LOCALAPPDATA].filter(Boolean);
    const files = { chrome: 'Google/Chrome/Application/chrome.exe', edge: 'Microsoft/Edge/Application/msedge.exe' };
    for (const name of choice ? [choice] : Object.keys(files)) {
        const file = roots.map(root => path.join(root, files[name])).find(file => fs.existsSync(file));
        if (file) return { name, file };
    }
    throw new Notice('没有找到指定浏览器，请选择已安装的 Chrome 或 Edge。');
}

function disconnected() {
    for (const { reject } of pending.values()) reject(new Notice('独立浏览器已关闭，请重新打开。'));
    pending.clear();
}

function launch(choice) {
    const app = browserPath(choice);
    const profile = fs.mkdtempSync(profiles);
    engine = app.name;
    // Chrome 的调试管道固定使用文件描述符 3 和 4，消息由零字节分隔。
    child = spawn(app.file, ['--remote-debugging-pipe', '--user-data-dir=' + profile,
        '--no-first-run', '--no-default-browser-check', 'about:blank'],
        { stdio: ['ignore', 'ignore', 'ignore', 'pipe', 'pipe'] });
    child.on('error', disconnected);
    child.stdio[3].on('error', disconnected);
    const input = child.stdio[4];
    input.setEncoding('utf8');
    let buffer = '';
    input.on('data', chunk => {
        buffer += chunk;
        let end;
        while ((end = buffer.indexOf('\0')) >= 0) {
            const packet = JSON.parse(buffer.slice(0, end));
            buffer = buffer.slice(end + 1);
            const task = pending.get(packet.id);
            if (!task) continue;
            pending.delete(packet.id);
            if (packet.error) task.reject(new Notice('页面已变化或不支持该操作，请重新查看页面。'));
            else task.resolve(packet.result);
        }
    });
    input.on('error', disconnected);
    input.on('end', disconnected);
    child.once('close', () => {
        child = null;
        disconnected();
        if (path.dirname(profile) === path.dirname(profiles) && path.basename(profile).startsWith('SwiftDesk-'))
            fs.rm(profile, { recursive: true, force: true, maxRetries: 3 }, () => {});
        if (!current) lines.close();
    });
}

function cdp(method, params = {}, sessionId) {
    if (!child) throw new Notice('请先打开独立浏览器。');
    const id = ++sequence;
    return new Promise((resolve, reject) => {
        const timeout = setTimeout(() => {
            pending.delete(id);
            reject(new Notice('浏览器没有及时响应，请检查当前页面后再操作。'));
        }, Math.min(8000, Math.max(1, current.until - performance.now())));
        pending.set(id, {
            resolve: value => { clearTimeout(timeout); resolve(value); },
            reject: error => { clearTimeout(timeout); reject(error); }
        });
        child.stdio[3].write(JSON.stringify({ id, method, params, sessionId }) + '\0');
    });
}

function check() {
    if (current.stop) throw new Notice('已停止本批操作，请检查已完成的步骤。');
    if (performance.now() >= current.until) throw new Notice('操作已超过 20 秒，请缩短下一批任务。');
}

async function pages() {
    const { targetInfos } = await cdp('Target.getTargets');
    return targetInfos.filter(t => t.type === 'page' && /^https?:\/\//.test(t.url))
        .map(t => ({ page: t.targetId, origin: new URL(t.url).origin, title: t.title.slice(0, 120) }));
}

const pageStep = require('./extension/PageStep.js');

async function batch(request, completed) {
    const targets = await pages();
    if (!targets.some(t => t.page === request.page && t.origin === request.origin))
        throw new Notice('页面或来源已变化，请用 pages 重新选择。');
    check();
    const { sessionId } = await cdp('Target.attachToTarget', { targetId: request.page, flatten: true });
    try {
        const { frameTree } = await cdp('Page.getFrameTree', {}, sessionId);
        const { executionContextId } = await cdp('Page.createIsolatedWorld',
            { frameId: frameTree.frame.id, worldName: 'SwiftDesk' }, sessionId);
        for (const step of request.steps) {
            const index = completed.length + 1;
            let waiting = false;
            if (request.progress) process.stdout.write(JSON.stringify({swiftProgress:index}) + '\n');
            const start = performance.now();
            const deadline = start + (step.timeoutMs || 0);
            let delay = 12;
            for (;;) {
                check();
                const { result, exceptionDetails } = await cdp('Runtime.callFunctionOn', {
                    executionContextId, functionDeclaration: pageStep.toString(), returnByValue: true,
                    arguments: [{ value: step }, { value: request.origin }]
                }, sessionId);
                if (exceptionDetails || !result.value) throw new Notice('网页没有完成此步骤，请检查是否已跳转。');
                const value = result.value;
                if (value.error) throw new Notice(value.error);
                if (!value.waiting) {
                    completed.push({ step: completed.length + 1, op: step.op, ms: Math.round(performance.now() - start), ...value });
                    break;
                }
                if (request.progress && !waiting) process.stdout.write(JSON.stringify({swiftProgress:-index}) + '\n');
                waiting = true;
                const left = deadline - performance.now();
                if (left <= 0) throw new Notice('没有等到目标控件或内容，请检查网页状态。');
                await sleep(Math.min(delay, left));
                delay = Math.min(delay * 2, 96);
            }
        }
    } finally {
        if (child) await cdp('Target.detachFromTarget', { sessionId }).catch(() => {});
    }
}

async function execute(request, response) {
    switch (request.command) {
        case 'open': {
            if (child && request.browser && request.browser !== engine) throw new Notice('如需切换浏览器，请先关闭本次独立窗口。');
            if (!child) launch(request.browser);
            const { targetId } = await cdp('Target.createTarget', { url: request.url });
            // 新标签页刚创建时可能还停留在空白页，等待首次提交后再返回实际来源。
            const until = performance.now() + 5000;
            const { sessionId } = await cdp('Target.attachToTarget', { targetId, flatten: true });
            let target;
            try {
                do {
                    check();
                    const { frameTree: { frame } } = await cdp('Page.getFrameTree', {}, sessionId);
                    if (frame.unreachableUrl) throw new Notice('网页未能载入，请核对地址和网络。');
                    if (/^https?:/.test(frame.url)) {
                        target = (await pages()).find(page => page.page === targetId && page.origin === new URL(frame.url).origin);
                        if (target) break;
                    }
                    await sleep(50);
                } while (performance.now() < until);
            } finally {
                if (child) await cdp('Target.detachFromTarget', { sessionId }).catch(() => {});
            }
            if (!target) throw new Notice('已创建标签页，尚未取得网页内容。请稍后用 pages 查看。');
            Object.assign(response, target);
            response.browser = engine;
            break;
        }
        case 'pages': response.pages = await pages(); break;
        case 'batch': await batch(request, response.completed); break;
        case 'close': await cdp('Browser.close'); response.ended = true; break;
    }
}

lines.on('line', async line => {
    const request = JSON.parse(line);
    if (request.command === 'stop') {
        if (current) current.stop = true;
        return;
    }
    const start = performance.now();
    current = { stop: false, until: start + budget };
    const response = { completed: [] };
    try { await execute(request, response); }
    catch (err) {
        response.message = err instanceof Notice ? err.message : '浏览器操作未完成，请检查独立窗口状态。';
    }
    response.elapsedMs = Math.round(performance.now() - start);
    if (!child) response.ended = true;
    current = null;
    process.stdout.write(JSON.stringify(response) + '\n');
});
lines.on('close', () => {
    if (current) current.stop = true;
    if (child && child.stdio[3].writable)
        child.stdio[3].end(JSON.stringify({ id: ++sequence, method: 'Browser.close' }) + '\0');
    process.stdin.unref();
});
