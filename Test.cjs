'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { setTimeout: wait } = require('node:timers/promises');
const pageStep = require('./extension/PageStep.js');
const origin = 'https://example.test';
const tab = { active:true, id:1, windowId:2, url:origin+'/about', title:'About' };
const listeners = {};
const on = key => ({ addListener: fn => { listeners[key]=fn; } });
const store = {}, replies = [];
const port = { onMessage:on('message'), onDisconnect:on('disconnect'), disconnect(){}, postMessage:x=>replies.push(x) };
const chrome = {
    action:{onClicked:on('toggle'), setBadgeBackgroundColor(){}, setBadgeText(x){store.badge=x.text;}, setTitle(){}},
    windows:{onFocusChanged:on('focus'),WINDOW_ID_NONE:-1},
    runtime:{getManifest:()=>({version:'0.4.1'}),connectNative:()=>port},
    storage:{local:{get:async x=>({...x,...store}),set:x=>Object.assign(store,x)}},
    tabs:{query:async()=>[tab],get:async()=>tab,onActivated:on('active'),onRemoved:on('remove'),
        onDetached:on('detach'),onReplaced:on('replace'),onUpdated:on('update')},
    scripting:{executeScript:async ({args})=>[{result:pageStep(...args)}]}
};
let count=0,open=false,links=[],heading='About';
global.location = { origin };
global.getComputedStyle = () => ({visibility:'visible'});
class Element {
    constructor(text){ this.innerText=text; }
    getClientRects(){return [1];}
    getAttribute(){return null;}
    matches(css){return css.startsWith('button') && this===button;}
    hasAttribute(){return false;}
}
global.HTMLAnchorElement=class extends Element {
    origin=origin; protocol='https:';
    click(){++count;heading=this.innerText;open=false;}
};
const button=new Element('Solutions');
button.click=()=>{open=true;};
button.parentElement={querySelectorAll:()=>open?links:[]};
global.document={querySelectorAll:s=>s==='button'?[button]:[new Element(heading)],title:'Example'};
function load(){
    vm.runInNewContext(fs.readFileSync(__dirname+'/extension/Worker.js','utf8'),{
        chrome,importScripts(){},pageStep,URL,crypto:require('node:crypto'),navigator:{userAgent:'chrome'},performance,setTimeout
    });
}
async function current(){
    await wait(2);
    await listeners.message({command:'ready'});
    await listeners.message({command:'pages'});
    return replies.at(-1).page;
}
(async()=>{
    load();
    const page=await current();
    assert.ok(page && store.badge==='ON');
    const tour={op:'visit',selector:'button',text:'Solutions',item:'A',verify:'h1',memory:true,timeoutMs:200};
    const batch=(...steps)=>listeners.message({command:'batch',page,origin,steps});
    links=['A','B'].map(x=>new HTMLAnchorElement(x));
    const firstFrame = replies.length;
    await listeners.message({command:'batch',page,origin,steps:[tour,{...tour,item:'B'}],progress:true});
    const frames = replies.slice(firstFrame,-1);
    assert.deepEqual(frames.map(x=>x.swiftProgress),[1,-1,2,-2]);
    assert.ok(frames.every(x=>Object.keys(x).length===1));
    assert.equal(replies.at(-1).completed[1].text,'B');
    assert.equal(replies.at(-1).completed[0].memory.usedBytes,null);
    links[1].origin='https://other.test';
    await batch(tour,{...tour,item:'B'});
    assert.equal(replies.at(-1).completed.length,1);
    assert.match(replies.at(-1).message,/同站/);
    links[1].innerText='A';
    await batch(tour);
    assert.match(replies.at(-1).message,/同名/);
    links.pop();
    links[0].click=()=>{++count;heading='stale';};
    await batch({...tour,timeoutMs:20});
    assert.equal(replies.at(-1).pending.phase,'verify');
    assert.equal(count,4);
    const job=batch(tour,tour);
    await wait(4);await listeners.toggle();await job;
    assert.equal(count,5);
    assert.equal(replies.at(-1).paused,true);
    assert.equal(store.badge,'OFF');
    assert.match(replies.at(-1).message,/停止/);
    load();await wait(4);
    assert.equal(store.badge,'OFF');
    await listeners.toggle();
    assert.notEqual(await current(),page);
    await batch(tour);
    assert.match(replies.at(-1).message,/变化/);
    const prev=await current();
    tab.id=2;listeners.active({windowId:2,tabId:2});
    assert.notEqual(await current(),prev);
    tab.url='chrome://settings';listeners.update(2,{url:tab.url},tab);
    await wait(3);
    assert.equal(store.badge,'');
    console.log('OK: auto, visit, memory unavailable, cross-site, ambiguity, timeout, stop, persistent pause, resume, stale target, switch tab, internal page');
})().catch(e=>{console.error(e);process.exitCode=1;});
