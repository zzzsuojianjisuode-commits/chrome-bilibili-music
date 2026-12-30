"use strict";
// No page messaging, remote code, external URLs or generic browser commands.
const limits = new Map([["BV1U14y1K7hy",132],["BV1fx411N7bU",200]]);
const origin = "https://www.bilibili.com";
const patterns = [...limits.keys()].map(bv => origin + "/video/" + bv + "*");
let lastTab, port, queue = Promise.resolve(), reading, retry, wake;
let wakes=0, nudges=0;

// Never raise a window or change the tab the user is interacting with.
async function restore(ticket) {
  if (wake!==ticket) return;
  try {
    const [mv,prior,win]=await Promise.all([chrome.tabs.get(ticket.id),
      chrome.tabs.get(ticket.previous),chrome.windows.get(ticket.windowId)]);
    if (wake!==ticket || win.focused || !mv.active || mv.windowId!==win.id ||
        prior.windowId!==win.id || prior.discarded || prior.frozen ||
        !keyFor(mv.url) || (mv.pendingUrl && !keyFor(mv.pendingUrl))) return;
    await chrome.tabs.update(prior.id,{active:true});
  } catch { /* Tabs can be closed or detached during startup. */ }
  finally { if (wake===ticket) wake=null; }
}
chrome.tabs.onActivated.addListener(({tabId,windowId})=>{
  if (wake?.windowId===windowId && wake.id!==tabId) wake=null;
});
chrome.windows.onFocusChanged.addListener(id=>{
  if (wake?.windowId===id) wake=null;
});
// A tab created inactive can stall before its first script even runs.
// Select it at creation only inside an already minimized, unfocused window.
async function createPlayer(key,expires) {
  const url=urlFor(key);
  let previous;
  try {
    const [candidate]=await chrome.tabs.query({lastFocusedWindow:true,active:true});
    if (!wake && candidate && !candidate.incognito && !candidate.discarded && !candidate.frozen) {
      const [win,prior]=await Promise.all([chrome.windows.get(candidate.windowId),chrome.tabs.get(candidate.id)]);
      if (win.type==="normal" && win.state==="minimized" && !win.focused && !win.incognito &&
          prior.active && prior.windowId===win.id) previous=prior;
    }
  } catch { /* Default to the inactive path if the window cannot be checked. */ }
  if (Date.now()>=expires) return {state:"timeout"};
  const created=await chrome.tabs.create(previous?
    {url,windowId:previous.windowId,active:true}:{url,active:false});
  lastTab=created.id;
  if (previous && created.active && created.windowId===previous.windowId) {
    const ticket=wake={id:created.id,previous:previous.id,windowId:previous.windowId};
    retry={id:created.id,key,since:Date.now(),used:true};
    setTimeout(()=>restore(ticket),15000);
  }
  return {state:"loading",key};
}
async function wakeIfNeeded(tab,key,expires) {
  if (wake || tab.active) return;
  if (retry?.id!==tab.id || retry.key!==key) {
    retry={id:tab.id,key,since:Date.now(),used:false};
    if (!tab.frozen) return;
  }
  if (retry.used || (!tab.frozen && Date.now()-retry.since<1000)) return;
  const windowId=tab.windowId;
  const [prior]=await chrome.tabs.query({active:true,windowId});
  if (!prior || prior.id===tab.id || prior.discarded || prior.frozen) return;
  const [current,previous,win]=await Promise.all([chrome.tabs.get(tab.id),
    chrome.tabs.get(prior.id),chrome.windows.get(windowId)]);
  if (!previous.active || previous.windowId!==windowId || win.focused ||
      win.type!=="normal" || current.active || current.incognito ||
      current.windowId!==windowId || keyFor(current.url)!==key || current.pendingUrl ||
      Date.now()>=expires || wake) return;
  retry.used=true;
  const ticket=wake={id:tab.id,previous:prior.id,windowId};
  try {
    await chrome.tabs.update(tab.id,{active:true});
    wakes++;
    setTimeout(()=>restore(ticket),6000);
  } catch { if (wake===ticket) wake=null; }
}

function urlFor(key) {
  const match = /^(BV[a-zA-Z0-9]{10})_P(\d{3})$/.exec(key || "");
  if (!match || !(+match[2] > 0 && +match[2] <= limits.get(match[1]))) return null;
  return origin + "/video/" + match[1] + "/?p=" + Number(match[2]) + "&autoplay=1";
}
function keyFor(value) {
  try {
    const url = new URL(value);
    const bv = /^\/video\/(BV[a-zA-Z0-9]{10})\/?$/.exec(url.pathname)?.[1];
    const p = url.searchParams.get("p") ?? "1";
    if (url.origin !== origin || !limits.has(bv) || !/^\d{1,3}$/.test(p)) return null;
    const key = bv + "_P" + p.padStart(3,"0");
    return urlFor(key) ? key : null;
  } catch { return null; }
}

// A selected tab in a minimized window can still be hidden. Let the page's
// own visibility listeners initialize the player during a playback retry.
// No extension APIs, pipe messages or account data enter the page.
function startHiddenPlayer(key,expires) {
  const [bv,page]=key.split("_P");
  const url=new URL(location.href);
  if (Date.now()>=expires || url.origin!=="https://www.bilibili.com" ||
      !["BV1U14y1K7hy","BV1fx411N7bU"].includes(bv) ||
      url.pathname.replace(/\/$/,"")!=="/video/"+bv ||
      Number(url.searchParams.get("p")??1)!==Number(page) || !document.hidden) return false;
  const root=document.querySelector("#bilibili-player, #bofqi, .bpx-player-container");
  const video=root?.querySelector("video, bwp-video");
  if (video && !video.paused && video.readyState>=2) return false;
  // Don't overwrite page-owned visibility properties. Drop the temporary
  // getters as soon as the player starts or a real lifecycle event occurs.
  const props={hidden:false,visibilityState:"visible",webkitHidden:false,webkitVisibilityState:"visible"};
  if (Object.keys(props).some(p=>Object.hasOwn(document,p))) return false;
  const getters=new Map();
  function cleanup(event) {
    if (event?.type==="visibilitychange" && !event.isTrusted) return;
    for (const [prop,get] of getters)
      if (Object.getOwnPropertyDescriptor(document,prop)?.get===get) delete document[prop];
    document.removeEventListener("visibilitychange",cleanup,true);
    document.removeEventListener("playing",cleanup,true);
    document.removeEventListener("pause",cleanup,true);
    window.removeEventListener("pagehide",cleanup,true);
  }
  try {
    for (const [prop,value] of Object.entries(props)) {
      const get=()=>value;
      Object.defineProperty(document,prop,{get,configurable:true});
      getters.set(prop,get);
    }
    document.addEventListener("visibilitychange",cleanup,true);
    document.addEventListener("playing",cleanup,true);
    document.addEventListener("pause",cleanup,true);
    window.addEventListener("pagehide",cleanup,true);
    setTimeout(cleanup,2500);
    document.dispatchEvent(new Event("visibilitychange"));
    if (video?.paused && typeof video.play==="function")
      Promise.resolve(video.play()).catch(()=>{});
    return true;
  } catch { cleanup();return false; }
}

// Executed in the isolated world of the verified top-level Bilibili tab.
function player(cmd,key,expires) {
  if (Date.now()>=expires) return {state:"timeout",key};
  const url = new URL(location.href);
  const [bv,page] = key.split("_P");
  if (url.origin !== "https://www.bilibili.com" ||
      !(bv === "BV1U14y1K7hy" || bv === "BV1fx411N7bU") ||
      url.pathname.replace(/\/$/,"") !== "/video/" + bv ||
      Number(url.searchParams.get("p") ?? 1) !== Number(page)) return {state:"changed"};
  const video = document.querySelector(".bpx-player-video-wrap video, #bilibili-player video, #bofqi video, .bpx-player-video-wrap bwp-video");
  const hidden=!!document.hidden;
  if (!video || typeof video.play !== "function")
    return {state:"loading",key,hidden,stage:video?"custom":"missing"};
  if (cmd === "pause") video.pause();
  else if (["select","ensure","resume"].includes(cmd) && video.paused) {
    if (video.ended) video.currentTime = 0;
    if (!video.readyState && video.preload==="none") video.preload="auto";
    // Never wait for a hidden-tab play promise to settle. The next poll checks real progress.
    Promise.resolve(video.play()).catch(()=>{});
  }
  if (!Number.isFinite(video.duration) || !video.duration)
    return {state:"loading",key,hidden,stage:video.error?"error":video.currentSrc?"metadata":"source"};
  return {state:"ready", key, playing:!video.paused && !video.ended && video.readyState >= 2,
          total:video.duration, pos:video.currentTime, muted:video.muted || video.volume === 0};
}
async function dispatch({cmd,key},expires=Date.now()+2000) {
  if (cmd === "ping") return {state:"connected",version:"1.1.2",wakes,nudges};
  if (!["select","resume","ensure","state","pause"].includes(cmd)) return {state:"invalid"};
  if ((cmd==="select" || cmd==="resume" || cmd==="ensure") && !urlFor(key)) return {state:"invalid"};
  const tabs=(await chrome.tabs.query({url:patterns})).filter(t=>!t.incognito && keyFor(t.url));
  if (Date.now()>=expires) return {state:"timeout"};
  if (cmd==="select" || cmd==="resume" || cmd==="pause") retry=null;
  const tab=tabs.find(t=>t.id===lastTab) || tabs.find(t=>t.audible) ||
            tabs.find(t=>keyFor(t.url)===key) || tabs.find(t=>t.active) || tabs[0];
  if (!tab) {
    if (cmd!=="select" && cmd!=="resume") return {state:"empty"};
    if (lastTab!=null) {
      const old=await chrome.tabs.get(lastTab).catch(()=>null);
      if (Date.now()>=expires) return {state:"timeout"};
      if (old && keyFor(old.pendingUrl)) {
        if (cmd==="select" && key!==keyFor(old.pendingUrl)) {
          await chrome.tabs.update(old.id,{url:urlFor(key)});
          return {state:"loading",key};
        }
        return {state:"loading",key:keyFor(old.pendingUrl)};
      }
    }
    return createPlayer(key,expires);
  }
  if (cmd!=="state") lastTab=tab.id;
  const current=await chrome.tabs.get(tab.id);
  if (Date.now()>=expires) return {state:"timeout"};
  const now=keyFor(current.url);
  if (!now || (current.pendingUrl && !keyFor(current.pendingUrl))) return {state:"changed"};
  if (cmd==="select" && (keyFor(current.pendingUrl) || now)!==key) {
    await chrome.tabs.update(tab.id,{url:urlFor(key)});
    return {state:"loading",key};
  }
  if (current.pendingUrl && keyFor(current.pendingUrl)!==now)
    return {state:"loading",key:keyFor(current.pendingUrl)};
  if ((cmd==="ensure" || cmd==="select" || cmd==="pause" && key) && key!==now)
    return {state:"changed",key:now};
  if (current.discarded) {
    if (cmd==="select" || cmd==="resume") await chrome.tabs.reload(tab.id);
    return {state:"loading",key:now};
  }
  if (cmd==="ensure" && !current.audible) {
    await wakeIfNeeded(current,now,expires).catch(()=>{});
  }
  if (current.frozen && wake?.id!==tab.id) return {state:"loading",key:now,reason:"frozen"};
  try {
    if (cmd==="ensure" && !current.audible && !current.pendingUrl && Date.now()<expires) {
      const pulse=await bounded(chrome.scripting.executeScript({
        target:{tabId:tab.id},injectImmediately:true,world:"MAIN",
        func:startHiddenPlayer,args:[now,expires]
      }).catch(()=>null),400,null);
      if (pulse?.[0]?.result===true) nudges++;
    }
    const result=await bounded(chrome.scripting.executeScript({
      target:{tabId:tab.id},injectImmediately:true,func:player,args:[cmd,now,expires]
    }),cmd==="state"?550:1100,null);
    if (!result) return {state:"loading",key:now,reason:"slow"};
    const status=result[0]?.result || {state:"loading",key:now};
    if (status.state==="loading") status.reason=wake?.id===tab.id?"waking":current.active?"player":"background";
    if (status.playing && wake?.id===tab.id && !wake.started) {
      const ticket=wake;
      ticket.started=true;
      setTimeout(()=>restore(ticket),900);
    }
    if (current.mutedInfo?.muted) status.muted=true;
    return status;
  } catch { return {state:"loading",key:now,reason:"player"}; }
}
async function bounded(task,ms,fallback) {
  let timer;
  try {
    return await Promise.race([task,new Promise(resolve=>{timer=setTimeout(()=>resolve(fallback),ms);})]);
  } finally { clearTimeout(timer); }
}
function connect() {
  if (port) return;
  const link=chrome.runtime.connectNative("com.roadradio.chrome");
  port=link;
  link.onMessage.addListener(message=>{
    const expires=Date.now()+(message.cmd==="state"?800:2400);
    const send=async()=>{
      if (port!==link) return;
      let reply;
      try {
        const left=expires-Date.now();
        reply=left<=0?{state:"timeout"}:await bounded(dispatch(message,expires),left,{state:"timeout"});
      }
      catch { reply={state:"error"}; }
      if (port===link) link.postMessage({...reply,id:message.id});
    };
    // Polls are read-only. A stalled page must not queue up polls ahead of controls.
    if (message.cmd==="ping") void send().catch(()=>{});
    else if (message.cmd==="state") {
      if (reading) { link.postMessage({state:"timeout",id:message.id}); return; }
      reading=send().catch(()=>{}).finally(()=>{reading=null;});
    } else queue=queue.then(send).catch(()=>{});
  });
  link.onDisconnect.addListener(()=>{
    void chrome.runtime.lastError;
    if (port!==link) return;
    port=null;
    chrome.action.setBadgeText({text:"!"});
    chrome.alarms.create("reconnect",{delayInMinutes:0.5});
  });
  chrome.action.setBadgeText({text:""});
}
chrome.runtime.onInstalled.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.alarms.onAlarm.addListener(connect);
chrome.action.onClicked.addListener(connect);
connect();
