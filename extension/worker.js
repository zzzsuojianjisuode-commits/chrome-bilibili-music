"use strict";
// No page messaging, remote code, external URLs or generic browser commands.
const limits = new Map([["BV1U14y1K7hy",132],["BV1fx411N7bU",200]]);
const origin = "https://www.bilibili.com";
const patterns = [...limits.keys()].map(bv => origin + "/video/" + bv + "*");
let lastTab, port, queue = Promise.resolve();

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

// Executed in the isolated world of the verified top-level Bilibili tab.
function player(cmd,key) {
  const url = new URL(location.href);
  const [bv,page] = key.split("_P");
  if (url.origin !== "https://www.bilibili.com" ||
      !(bv === "BV1U14y1K7hy" || bv === "BV1fx411N7bU") ||
      url.pathname.replace(/\/$/,"") !== "/video/" + bv ||
      Number(url.searchParams.get("p") ?? 1) !== Number(page)) return {state:"changed"};
  const video = document.querySelector(".bpx-player-video-wrap video, #bilibili-player video, #bofqi video, .bpx-player-video-wrap bwp-video");
  if (!video || typeof video.play !== "function") return {state:"loading",key};
  if (cmd === "pause") video.pause();
  else if (["select","ensure","resume"].includes(cmd) && video.paused) {
    if (video.ended) video.currentTime = 0;
    // Never wait for a hidden-tab play promise to settle. The next poll checks real progress.
    Promise.resolve(video.play()).catch(()=>{});
  }
  if (!Number.isFinite(video.duration) || !video.duration) return {state:"loading",key};
  return {state:"ready", key, playing:!video.paused && !video.ended && video.readyState >= 2,
          total:video.duration, pos:video.currentTime, muted:video.muted || video.volume === 0};
}
async function dispatch({cmd,key}) {
  if (cmd === "ping") return {state:"connected"};
  if (!["select","resume","ensure","state","pause"].includes(cmd)) return {state:"invalid"};
  if ((cmd==="select" || cmd==="resume" || cmd==="ensure") && !urlFor(key)) return {state:"invalid"};
  const tabs=(await chrome.tabs.query({url:patterns})).filter(t=>!t.incognito && keyFor(t.url));
  const tab=tabs.find(t=>t.id===lastTab) || tabs.find(t=>t.audible) ||
            tabs.find(t=>keyFor(t.url)===key) || tabs.find(t=>t.active) || tabs[0];
  if (!tab) {
    if (cmd!=="select" && cmd!=="resume") return {state:"empty"};
    if (lastTab!=null) {
      const old=await chrome.tabs.get(lastTab).catch(()=>null);
      if (old && keyFor(old.pendingUrl)) {
        if (cmd==="select" && key!==keyFor(old.pendingUrl)) {
          await chrome.tabs.update(old.id,{url:urlFor(key)});
          return {state:"loading",key};
        }
        return {state:"loading",key:keyFor(old.pendingUrl)};
      }
    }
    const created=await chrome.tabs.create({url:urlFor(key),active:false});
    lastTab=created.id;
    return {state:"loading",key};
  }
  lastTab=tab.id;
  const current=await chrome.tabs.get(tab.id);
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
  try {
    const [result]=await chrome.scripting.executeScript({target:{tabId:tab.id},func:player,args:[cmd,now]});
    const status=result.result || {state:"loading",key:now};
    if (current.mutedInfo?.muted) status.muted=true;
    return status;
  } catch { return {state:"loading",key:now}; }
}
function connect() {
  if (port) return;
  const link=chrome.runtime.connectNative("com.roadradio.chrome");
  port=link;
  link.onMessage.addListener(message=>{
    const arrived=Date.now();
    queue=queue.then(async()=>{
      if (port!==link) return;
      let reply;
      try {
        reply=Date.now()-arrived>2500 ? {state:"timeout"} : await Promise.race([
          dispatch(message), new Promise(resolve=>setTimeout(()=>resolve({state:"timeout"}),2200))
        ]);
      }
      catch { reply={state:"error"}; }
      if (port===link) link.postMessage({...reply,id:message.id});
    }).catch(()=>{});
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
