'use strict';
importScripts('PageStep.js');

const host = 'com.swiftdesk.bridge';
const browser = navigator.userAgent.includes('Edg/') ? 'edge' : 'chrome';
const batchMs = 20000;
const firstRetryMs = 12, maxRetryMs = 96;
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
let shared = null;
let running = null;

function badge(text, title) {
    chrome.action.setBadgeBackgroundColor({ color: text === 'ON' ? '#007653' : '#B84418' });
    chrome.action.setBadgeText({ text });
    chrome.action.setTitle({ title: 'SwiftDesk · ' + title });
}

let paused = true;
let revision = 0;
let port = null;
let online = false;
const stopTitle = '已暂停共享，点击恢复';
const startup = chrome.storage.local.get({ paused: false }).then(state => {
    paused = state.paused;
});

function invalidate() {
    if (running) running.stop = true;
    shared = null;
}

function disconnect() {
    if (port) port.disconnect();
    port = null;
    online = false;
}

function pauseSharing() {
    ++revision;
    paused = true;
    invalidate();
    badge('OFF', stopTitle);
    void chrome.storage.local.set({ paused: true });
    if (!running) disconnect();
}

function connect() {
    const channel = chrome.runtime.connectNative(host);
    port = channel;
    channel.onMessage.addListener(request => dispatch(channel, request));
    channel.onDisconnect.addListener(() => {
        const error = chrome.runtime.lastError;
        if (port !== channel) return;
        invalidate();
        port = null;
        online = false;
        if (!paused) badge('!', error ? '本机服务连接失败，请检查安装' : '本机服务已断开，请检查版本');
    });
    channel.postMessage({ browser, version: chrome.runtime.getManifest().version });
}

function showSharing() {
    if (paused) badge('OFF', stopTitle);
    else if (!shared) badge('', '此页不共享，点击暂停自动共享');
    else if (online) badge('ON', '正在共享 ' + shared.origin + '，点击立即停止');
    else badge('…', '正在连接 SwiftDesk，点击停止');
}

async function refresh() {
    const ticket = ++revision;
    await startup;
    if (ticket !== revision || paused) return;
    const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true }).catch(() => []);
    if (ticket !== revision || paused) return;
    if (!tab?.id || tab.incognito || !/^https?:\/\//.test(tab.url || '')) {
        invalidate();
        if (!running) disconnect();
    } else {
        const origin = new URL(tab.url).origin;
        if (tab.id !== shared?.id || origin !== shared.origin || tab.windowId !== shared.windowId) {
            invalidate();
            shared = { id: tab.id, windowId: tab.windowId, origin,
                page: 'shared:' + browser + ':' + crypto.randomUUID() };
        }
        shared.title = (tab.title || '').slice(0, 120);
        if (!port) connect();
    }
    showSharing();
}

async function perform(link, request, job, send) {
    const completed = [];
    const start = performance.now();
    let message, pending;
    try {
        for (const step of request.steps) {
            let waiting = false;
            const index = completed.length + 1;
            if (request.progress) send({swiftProgress:index});
            const since = performance.now();
            let delay = firstRetryMs;
            let action = step;
            let clicked;
            const visit = step.op === 'visit';
            if (visit) pending = { item: step.item, phase: 'menu' };
            for (;;) {
                if (job.stop || link !== shared) throw new Error('本批操作已停止，请检查已完成的步骤。');
                if (performance.now() - start >= batchMs) throw new Error('操作已超过 20 秒，请缩短本批任务。');
                const tab = await chrome.tabs.get(link.id).catch(() => null);
                if (link !== shared || !tab?.active || tab.windowId !== link.windowId ||
                    !tab.url || new URL(tab.url).origin !== link.origin)
                    throw new Error('原标签页或网站已变化，本批操作已停止。');
                if (job.stop || link !== shared || performance.now() - start >= batchMs)
                    throw new Error('本批操作已停止，请检查已完成的步骤。');
                const sent = performance.now();
                const [frame] = await chrome.scripting.executeScript({
                    target: { tabId: link.id, frameIds: [0] },
                    world: 'ISOLATED', func: pageStep, args: [action, link.origin]
                }).catch(() => []);
                // 跳转期间只重试读取，点击结果不确定时绝不重发。
                if (!frame?.result && !(visit && clicked))
                    throw new Error('无法确认当前步骤，请检查网页状态后再继续。');
                const value = frame?.result ?? { waiting: true };
                if (value.opened) {
                    action = { ...step, opened: true };
                    continue;
                }
                if (value.clicked) {
                    clicked = sent;
                    pending.phase = 'verify';
                    if (request.progress && !waiting) send({swiftProgress:-index});
                    waiting = true;
                    action = { op: 'read', selector: step.verify, text: step.item, compact: true, memory: step.memory };
                    delay = firstRetryMs;
                    continue;
                }
                if (value.error) throw new Error(value.error);
                if (!value.waiting) {
                    const end = performance.now();
                    completed.push({ step: completed.length + 1, op: step.op,
                        ms: Math.round(end - since),
                        ...(visit ? { item: step.item, headingMs: Math.round(end - clicked) } : {}), ...value });
                    pending = undefined;
                    break;
                }
                if (request.progress && !waiting) send({swiftProgress:-index});
                waiting = true;
                const left = step.timeoutMs - (performance.now() - since);
                if (left <= 0) throw new Error('没有等到目标控件或文字，请检查网页。');
                await pause(Math.min(left, delay));
                delay = Math.min(delay * 2, maxRetryMs);
            }
        }
    } catch (e) { message = e.message; }
    return { completed, ...(job.stop ? {paused:true} : {}), elapsedMs: Math.round(performance.now() - start), ...(message ? {message, pending} : {}) };
}

async function dispatch(channel, request) {
    if (channel !== port) return;
    if (request.command === 'ready') {
        online = true;
        showSharing();
        return;
    }
    if (request.command === 'stop') {
        if (running) running.stop = true;
        return;
    }
    const send = value => { if (channel === port) channel.postMessage(value); };
    const link = shared;
    if (!link || paused || (request.command !== 'pages' &&
        (request.page !== link.page || request.origin !== link.origin))) {
        send({ paused:true, message: '共享已暂停或目标已变化，请重新查看状态。' });
        return;
    }
    if (request.command === 'pages') {
        send({ browser, page: link.page, origin: link.origin, title: link.title,
            extensionVersion: chrome.runtime.getManifest().version, sharing: 'automatic' });
        return;
    }
    if (request.command === 'release') {
        send({ released: true, paused: true });
        pauseSharing();
        return;
    }
    if (request.command !== 'batch' || running) {
        send({ message: '当前标签页正在执行其他任务，请稍后再试。' });
        return;
    }
    const job = { stop: false };
    running = job;
    try { send(await perform(link, request, job, send)); }
    finally {
        running = null;
        if (!shared) disconnect();
    }
}

chrome.action.onClicked.addListener(async () => {
    await startup;
    if (!paused) {
        pauseSharing();
        return;
    }
    paused = false;
    void chrome.storage.local.set({ paused: false });
    await refresh();
});
chrome.tabs.onActivated.addListener(info => {
    if (shared && info.windowId === shared.windowId && info.tabId !== shared.id) invalidate();
    void refresh();
});
chrome.windows.onFocusChanged.addListener(id => {
    if (id === chrome.windows.WINDOW_ID_NONE) return;
    if (shared && id !== shared.windowId) invalidate();
    void refresh();
});
function changed(id) {
    if (id === shared?.id) {
        invalidate();
        void refresh();
    }
}
chrome.tabs.onDetached.addListener(changed);
chrome.tabs.onRemoved.addListener(changed);
chrome.tabs.onReplaced.addListener((added, removed) => changed(removed));
chrome.tabs.onUpdated.addListener((id, change, tab) => {
    if (paused || !tab.active) return;
    if (id === shared?.id) {
        if (!/^https?:\/\//.test(tab.url || '') || new URL(tab.url).origin !== shared.origin)
            invalidate();
        else {
            if (change.title) shared.title = change.title.slice(0, 120);
            return;
        }
    }
    if (change.url || change.status === 'complete') void refresh();
});
startup.then(() => paused ? showSharing() : refresh());
