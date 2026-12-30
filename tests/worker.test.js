const { test }=require("node:test");
const assert=require("node:assert/strict");
const vm=require("node:vm");
const fs=require("node:fs");
const source=fs.readFileSync(require.resolve("../extension/worker.js"),"utf8");
const jay="BV1fx411N7bU_P065", lee="BV1U14y1K7hy_P132";
function setup(){
  const event={addListener(){}};
  const tabs=[], calls=[];
  const video={paused:true,ended:false,volume:1,duration:245,currentTime:8,readyState:4,
    play(){this.paused=false;return Promise.resolve();},pause(){this.paused=true;}};
  const win={id:7,type:"normal",focused:false};
  const callbacks={},replies=[],timers=[];
  let clock=100;
  const context={URL,Date:{now:()=>clock},setTimeout:(fn,ms)=>{
    const t={fn,ms};timers.push(t);return t;
  },clearTimeout:t=>{t.cancelled=true;},chrome:{
    windows:{get:async()=>win,onFocusChanged:{addListener:f=>{callbacks.focus=f;}}},
    runtime:{onInstalled:event,onStartup:event,connectNative:()=>({
      onMessage:{addListener:f=>{callbacks.message=f;}},onDisconnect:event,postMessage:m=>replies.push(m)
    })},
    action:{setBadgeText(){},onClicked:event},alarms:{onAlarm:event},
    tabs:{
      onActivated:{addListener:f=>{callbacks.active=f;}},
      query:async q=>tabs.filter(t=>q.active?t.active&&(q.lastFocusedWindow||t.windowId===q.windowId):t.url),
      get:async id=>tabs.find(t=>t.id===id),
      update:async(id,props)=>{
        calls.push(["update",id,{...props}]);
        if (props.active) for(const t of tabs) t.active=t.id===id;
        Object.assign(tabs.find(t=>t.id===id),props);
      },
      create:async props=>{
        calls.push(["create",{...props}]);
        if(props.active) for(const t of tabs) t.active=false;
        const tab={id:19,...props};tabs.push(tab);return tab;
      },
    },
    scripting:{executeScript:async({target,func,args,injectImmediately})=>{
      assert.equal(injectImmediately,true);
      context.location={href:tabs.find(t=>t.id===target.tabId).url};
      return [{result:func(...args)}];
    }}
  },document:{querySelector:()=>video}};
  vm.runInNewContext(source,context);
  return {tabs,video,calls,url:context.urlFor,send:(cmd,key)=>context.dispatch({cmd,key}),
    win,callbacks,replies,timers,context,advance:ms=>clock+=ms};
}
test("hidden MV is reused across albums with no activation or focus change",async()=>{
  const {tabs,calls,url,send}=setup();
  tabs.push({id:1,active:true,url:"https://www.bilibili.com/video/BV1111111111/"},
            {id:2,active:false,url:url(jay)});
  await send("select",lee);
  assert.deepEqual(calls,[["update",2,{url:url(lee)}]]);
  assert.equal(tabs[1].active,false);
  assert.equal((await send("state")).key,lee);
});
test("same track, paused player, pause and delayed ensure",async()=>{
  const {tabs,calls,url,send,video}=setup();
  tabs.push({id:3,url:url(jay),active:false});
  assert.equal((await send("select",jay)).playing,true);
  assert.equal((await send("pause",jay)).playing,false);
  assert.equal((await send("ensure",lee)).state,"changed");
  assert.equal(video.paused,true);
  assert.equal((await send("resume",lee)).playing,true);
  video.paused=true;video.play=()=>new Promise(()=>{});
  assert.equal((await send("ensure",jay)).playing,false);
  assert.deepEqual(calls,[]);
});
test("create once in background, retain unrelated and incognito tabs",async()=>{
  const {tabs,calls,url,send}=setup();
  tabs.push({id:4,url:url(lee),incognito:true},{id:5,url:"https://example.org"});
  await send("resume",jay);
  await send("select",jay);
  assert.deepEqual(calls,[["create",{url:url(jay),active:false}]]);
});
test("reject unsupported pages, stale commands and unrelated pending URLs",async()=>{
  const {tabs,calls,url,send}=setup();
  assert.equal((await send("ensure",jay)).state,"empty");
  for(const key of ["BV1U14y1K7hy_P133","BV1fx411N7bU_P000","https://example.org"])
    assert.equal((await send("select",key)).state,"invalid");
  tabs.push({id:7,url:url(lee),pendingUrl:"https://example.org"});
  assert.equal((await send("select",jay)).state,"changed");
  assert.deepEqual(calls,[]);
});
test("pending page is reused for rapid selections",async()=>{
  const {tabs,calls,url,send}=setup();
  await send("select",jay);
  tabs[0].pendingUrl=tabs[0].url;tabs[0].url="";
  await send("select",lee);
  assert.deepEqual(calls[1],["update",19,{url:url(lee)}]);
  assert.equal(tabs.length,1);
});
function stalled(){
  const s=setup();
  s.tabs.push({id:1,windowId:7,active:true,url:"https://example.org/"},
              {id:2,windowId:7,active:false,url:s.url(jay)});
  s.context.document.querySelector=()=>s.tabs[1].active?s.video:null;
  return s;
}
test("wake only on repeated requests, then restore the previous tab",async()=>{
  const s=stalled();
  await s.send("select",jay);
  await s.send("ensure",jay);
  s.advance(1300);
  assert.equal((await s.send("state")).reason,"background");
  assert.deepEqual(s.calls,[]);
  assert.equal((await s.send("ensure",jay)).playing,true);
  await s.timers.find(t=>t.ms===900).fn();
  await s.timers.find(t=>t.ms===6000).fn();
  await s.send("ensure",jay);
  assert.deepEqual(s.calls,[["update",2,{active:true}],["update",1,{active:true}]]);
});
test("leave visible windows, changed pages and passive polls alone",async()=>{
  const s=stalled();
  s.win.focused=true;
  await s.send("ensure",jay);s.advance(1500);await s.send("ensure",jay);
  s.win.focused=false;
  await s.send("state");s.advance(1500);await s.send("state");
  s.tabs[1].url=s.url(lee);
  await s.send("ensure",jay);
  assert.deepEqual(s.calls,[]);
});
test("frozen tab skips script wait and respects user intervention",async()=>{
  for (const action of ["focus","active"]) {
    const s=stalled();
    s.tabs[1].frozen=true;
    assert.equal((await s.send("state")).reason,"frozen");
    await s.send("ensure",jay);
    if (action==="focus") s.callbacks.focus(7);
    else s.callbacks.active({windowId:7,tabId:3});
    await s.timers.find(t=>t.ms===6000).fn();
    assert.deepEqual(s.calls,[["update",2,{active:true}]]);
  }
});
test("hung state read never blocks ping or navigation and returns a retryable key",async()=>{
  const s=stalled();
  s.context.chrome.scripting.executeScript=()=>new Promise(()=>{});
  s.callbacks.message({id:"poll",cmd:"state"});
  await new Promise(setImmediate);
  s.callbacks.message({id:"ping",cmd:"ping"});
  s.callbacks.message({id:"next",cmd:"select",key:lee});
  await new Promise(setImmediate);
  assert.equal(s.replies.find(m=>m.id==="ping").state,"connected");
  assert.equal(s.replies.find(m=>m.id==="next").key,lee);
  s.timers.find(t=>t.ms===550).fn();
  await new Promise(setImmediate);
  assert.equal(s.replies.find(m=>m.id==="poll").reason,"slow");
  assert.equal(s.replies.find(m=>m.id==="poll").key,jay);
});
test("a late script cannot start playback after its deadline",async()=>{
  const s=setup();
  s.tabs.push({id:2,url:s.url(jay)});
  const execute=s.context.chrome.scripting.executeScript;
  s.context.chrome.scripting.executeScript=options=>{
    s.advance(3000);
    return execute(options);
  };
  assert.equal((await s.send("resume",jay)).state,"timeout");
  assert.equal(s.video.paused,true);
});
test("slow player restores on deadline, and never wakes again on the same request",async()=>{
  const s=stalled();
  s.context.document.querySelector=()=>null;
  await s.send("ensure",jay);
  s.advance(1500);
  assert.equal((await s.send("ensure",jay)).reason,"waking");
  s.advance(6000);
  await s.timers.find(t=>t.ms===6000).fn();
  await s.send("ensure",jay);
  assert.deepEqual(s.calls,[["update",2,{active:true}],["update",1,{active:true}]]);
});
test("minimized page initializes on a retry and restores its actual visibility",async()=>{
  const s=stalled();
  const doc=Object.assign(new EventTarget(),{
    querySelector:selector=>selector.startsWith("#bilibili-player")?
      {querySelector:()=>null}:initialized?s.video:null
  });
  const proto=Object.create(EventTarget.prototype);
  Object.defineProperties(proto,{hidden:{get:()=>true},visibilityState:{get:()=>"hidden"}});
  Object.setPrototypeOf(doc,proto);
  Object.assign(s.context,{document:doc,window:new EventTarget(),Event});
  let initialized=false;
  doc.addEventListener("visibilitychange",()=>{
    initialized=!doc.hidden && doc.visibilityState==="visible";
  });
  assert.equal((await s.send("state")).stage,"missing");
  assert.equal(initialized,false);
  assert.equal((await s.send("ensure",jay)).playing,true);
  assert.equal(initialized,true);
  assert.equal((await s.send("ping")).nudges,1);
  s.timers.find(t=>t.ms===2500).fn();
  assert.equal(doc.hidden,true);
  assert.equal(doc.visibilityState,"hidden");
  assert.equal(Object.hasOwn(doc,"hidden"),false);
  assert.deepEqual(s.calls,[]);
});
test("no notification after navigation or on an unrelated site",()=>{
  const s=setup();
  for (const href of [s.url(lee),"https://example.org/video/BV1fx411N7bU/?p=65"]) {
    s.context.location={href};
    assert.equal(s.context.startHiddenPlayer(jay,5000),false);
  }
});
test("first load in minimized Chrome starts selected, restores and reuses the tab",async()=>{
  const s=setup();
  s.win.state="minimized";
  s.tabs.push({id:1,active:true,windowId:7,url:"https://example.org/"});
  await s.send("resume",jay);
  assert.deepEqual(s.calls,[["create",{url:s.url(jay),active:true,windowId:7}]]);
  await s.send("ensure",jay);
  await s.timers.find(t=>t.ms===900).fn();
  assert.equal(s.tabs[0].active,true);
  await s.send("select",lee);
  assert.equal(s.tabs.length,2);
  assert.equal(s.tabs[0].active,true);
});
test("first load leaves focused, private and non-minimized windows alone",async()=>{
  for (const options of [{focused:true},{incognito:true},{state:"normal"}]) {
    const s=setup();
    Object.assign(s.win,{state:"minimized"},options);
    s.tabs.push({id:1,active:true,windowId:7,url:"https://example.org/"});
    await s.send("select",lee);
    assert.deepEqual(s.calls,[["create",{url:s.url(lee),active:false}]]);
  }
});
test("no forced tab restoration after user returns during first load",async()=>{
  const s=setup();
  s.win.state="minimized";
  s.tabs.push({id:1,active:true,windowId:7,url:"https://example.org/"});
  await s.send("select",jay);
  s.callbacks.focus(7);
  await s.timers.find(t=>t.ms===15000).fn();
  assert.equal(s.calls.length,1);
});
