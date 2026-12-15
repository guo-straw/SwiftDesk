// 只在目标网页的隔离环境内执行本函数。外部参数作为值传递，不拼入代码。
function pageStep(step, origin) {
    if (location.origin !== origin) return { error: '页面来源已变化，请重新选择网页。' };
    const visible = el => el.getClientRects().length && getComputedStyle(el).visibility === 'visible';
    function sample() {
        const heap = performance.memory;
        return {
            scope: 'topFrameJsHeapEstimate', sampledAt: Date.now(),
            usedBytes: heap?.usedJSHeapSize ?? null, allocatedBytes: heap?.totalJSHeapSize ?? null
        };
    }
    if (step.op === 'memory') return { memory: sample() };
    const secret = el => el.matches('input[type=password],input[autocomplete*=password],input[autocomplete=one-time-code]');
    function selector(el) {
        const trail = [];
        while (el && el !== document.documentElement) {
            if (el.id && document.querySelectorAll('#' + CSS.escape(el.id)).length === 1) {
                trail.unshift('#' + CSS.escape(el.id));
                break;
            }
            let n = 1;
            for (let s = el.previousElementSibling; s; s = s.previousElementSibling)
                if (s.localName === el.localName) ++n;
            trail.unshift(CSS.escape(el.localName) + ':nth-of-type(' + n + ')');
            el = el.parentElement;
        }
        return trail.join(' > ');
    }
    if (step.op === 'inspect') {
        const controls = [];
        for (const el of document.querySelectorAll('button,a[href],input,textarea,select,[role=button],[role=combobox]')) {
            if (secret(el) || !visible(el)) continue;
            if (controls.length === 40) return { controls, truncated: true };
            controls.push({ selector: selector(el), tag: el.localName, disabled: el.matches(':disabled,[aria-disabled=true]'),
                label: (el.getAttribute('aria-label') || el.labels?.[0]?.innerText || el.placeholder || el.innerText || '').trim().slice(0, 100) });
        }
        return { controls, truncated: false };
    }
    const caption = el => (el.getAttribute('aria-label') || el.innerText || '').trim();
    let matches;
    try { matches = Array.from(document.querySelectorAll(step.selector)).filter(visible); }
    catch { return { error: '选择器格式不正确，请从 inspect 返回的控件列表中选择。' }; }
    if (step.op === 'visit') matches = matches.filter(el => caption(el) === step.text);
    if (matches.length > 1) return { error: '匹配了多个可见控件，请缩小选择范围。' };
    const el = matches[0];
    if (!el) return { waiting: true };
    if (secret(el)) return { error: '密码和验证码请自行输入。' };
    if (step.op === 'read') {
        const text = el.innerText || '';
        if (step.text && !text.includes(step.text)) return { waiting: true };
        return { text: text.slice(0, step.compact ? 160 : 1500),
            ...(step.compact ? { title: document.title.slice(0, 120) } : {}),
            ...(step.memory ? { memory: sample() } : {}) };
    }
    if (step.op === 'visit') {
        if (!el.matches('button,[role=button]') || el.matches(':disabled,[aria-disabled=true]'))
            return { error: '请指定可展开的菜单按钮。' };
        const links = () => [...el.parentElement.querySelectorAll('a[href]')].filter(visible);
        if (!links().length && !step.opened && el.getAttribute('aria-expanded') !== 'true') {
            el.click();
            return { waiting: true, opened: true };
        }
        const choices = links().filter(a => caption(a) === step.item);
        if (!choices.length) return { waiting: true };
        if (choices.length !== 1) return { error: '菜单有多个同名链接，请细化菜单范围。' };
        const a = choices[0];
        if (!(a instanceof HTMLAnchorElement) || !/^https?:$/.test(a.protocol) || a.origin !== origin ||
            (a.target && a.target !== '_self') || a.hasAttribute('download') || a.matches('[aria-disabled=true]'))
            return { error: '巡览只支持当前标签页内的同站普通链接。' };
        a.click();
        return { clicked: true };
    }
    if (el.matches(':disabled,[aria-disabled=true]')) return { waiting: true };
    if (step.op === 'wait') return step.text && !(el.innerText || '').includes(step.text) ? { waiting: true } : {};
    if (step.op === 'click') {
        if (!(el instanceof HTMLElement) || el.matches('input[type=file]')) return { error: '请改用普通网页按钮。' };
        el.click();
        return {};
    }
    if (step.op === 'select') {
        if (!(el instanceof HTMLSelectElement)) return { error: '请选择原生下拉框。' };
        if (!Array.from(el.options).some(o => o.value === step.text && !o.disabled)) return { waiting: true };
        el.value = step.text;
    } else if (step.op === 'fill') {
        if (!el.matches('textarea,input:not([type]),input:is([type=text],[type=search],[type=number],[type=email],[type=tel],[type=url])') || el.readOnly)
            return { error: '请选择可编辑的普通文本框。' };
        el.focus();
        el.value = step.text;
        if (el.value !== step.text) return { error: '输入框没有接受完整内容，请检查格式。' };
    }
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
    return {};
}

if (typeof module !== 'undefined') module.exports = pageStep;
