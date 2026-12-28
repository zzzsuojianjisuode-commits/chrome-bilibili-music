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
  const context={URL,chrome:{
    runtime:{onInstalled:event,onStartup:event,connectNative:()=>({onMessage:event,onDisconnect:event})},
    action:{setBadgeText(){},onClicked:event},alarms:{onAlarm:event},
    tabs:{
      query:async()=>tabs.filter(t=>t.url),
      get:async id=>tabs.find(t=>t.id===id),
      update:async(id,props)=>{
        calls.push(["update",id,{...props}]);
        Object.assign(tabs.find(t=>t.id===id),props);
      },
      create:async props=>{
        calls.push(["create",{...props}]);
        const tab={id:19,...props};tabs.push(tab);return tab;
      },
    },
    scripting:{executeScript:async({target,func,args})=>{
      context.location={href:tabs.find(t=>t.id===target.tabId).url};
      return [{result:func(...args)}];
    }}
  },document:{querySelector:()=>video}};
  vm.runInNewContext(source,context);
  return {tabs,video,calls,url:context.urlFor,send:(cmd,key)=>context.dispatch({cmd,key})};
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
