using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
namespace Road;

internal sealed class StickClicks {
 internal const int Left=0x40,Right=0x80,DoubleMs=420;
 int held,pending;
 long due;
 bool armed;
 internal void Reset(){
  armed=false;held=0;pending=0;due=0;
 }
 internal void Update(int mask,long now,Action<int> send){
  mask&=Left|Right;
  if(!armed){armed=mask==0;return;}
  int presses=mask & ~held, release=held & ~mask;held=mask;
  // Give the thumb the double-click interval after release, capped for a hold.
  if(pending!=0 && (release&pending)!=0 && now<=due)due=Math.Min(due+150,now+DoubleMs);
  if(pending!=0 && now>due){pending=0;send(2);}
  if(presses==0)return;
  // A chord is one play/pause request. Other buttons never register as sticks.
  if(presses==(Left|Right)){pending=0;send(2);return;}
  if(pending==presses){
   pending=0;send(presses==Left?0:1);return;
  }
  // A near-simultaneous press on opposite sticks must not cause a skip.
  if(pending!=0){pending=0;send(2);return;}
  pending=presses;due=now+DoubleMs;
 }
}
internal sealed class PadReader {
 [DllImport("xinput1_4.dll",ExactSpelling=true)]
 static extern uint XInputGetState(uint index,out State state);
 [StructLayout(LayoutKind.Sequential)]
 struct State {public uint Sequence; public ushort Buttons;public byte LT,RT;public short LX,LY,RX,RY;}
 readonly CancellationTokenSource end=new();
 public volatile bool Enabled;
 public volatile int Connected;
 public volatile bool Available=true;
 public volatile int Generation;
 public void Stop(){end.Cancel();}
 public void Begin(Action<int,int> post){
  // Run the polling loop independently of Chromium, the UI and the thread pool.
  var polling=new Thread(()=>{
   StickClicks[] sticks=[new(),new(),new(),new()];
   long[] retry=[0,0,0,0];
   int lastGeneration=-1;
   try{
    while(!end.IsCancellationRequested){
     int g=Generation;
     if(lastGeneration!=g){foreach(var c in sticks)c.Reset();lastGeneration=g;}
     int live=0;long now=Environment.TickCount64;
     for(int i=0;i<4;i++){
      if(retry[i]>now)continue;
      if(XInputGetState((uint)i,out var st)!=0){
       retry[i]=now+2300;sticks[i].Reset();continue;
      }
      live++;
      if(Enabled)sticks[i].Update(st.Buttons,now,id=>post(g,id));
      else sticks[i].Reset();
     }
     Connected=live;
     end.Token.WaitHandle.WaitOne(live==0?280:Enabled?9:100);
    }
   }catch(OperationCanceledException){}catch(DllNotFoundException){Available=false;}catch(EntryPointNotFoundException){Available=false;}
  }){IsBackground=true,Name="RoadRadio.XInput"};
  polling.Start();
 }
 internal static async Task<string> Verify(){
  var log=new List<int>();
  var c=new StickClicks();
  void Sample(int ms,int state)=>c.Update(state,ms,log.Add);
  void Test(string expected,params (int ms,int state)[] steps){
   c.Reset();log.Clear();
   foreach(var (ms,state) in steps)Sample(ms,state);
   if(string.Join(",",log)!=expected)throw new Exception("stick click expected "+expected+" got "+string.Join(",",log));
  }
  const int l=StickClicks.Left,r=StickClicks.Right;
  Test("2",(0,0),(12,l),(70,0),(490,0),(491,0),(800,0));
  Test("2",(0,0),(10,r),(55,0),(476,0));
  Test("0",(0,0),(50,l),(120,0),(250,l),(355,0),(800,0));
  Test("1",(0,0),(40,r),(100,0),(360,r),(420,0),(780,0));
  Test("2,2",(0,0),(40,l),(120,0),(541,l),(620,0),(1041,0));
  Test("2",(0,0),(40,r),(500,r),(1250,r),(1450,0));
  Test("2",(0,0),(50,l|r),(100,0),(500,0));
  Test("2",(0,0),(50,l),(90,r),(110,0),(700,0));
  Test("1",(0,0),(10,r),(130,0),(525,r),(575,0),(1100,0));
  Test("0",(0,0),(50,l),(180,0),(600,l),(700,0),(1300,0));
  Test("",(0,0),(10,l),(45,0),(465,0));
  Test("",(0,l),(500,l),(520,0),(600,0x1000),(1150,0));
  Test("0,1",(0,0),(15,l),(75,0),(210,l),(255,0),(470,r),(520,0),(620,r),(990,0));
  c.Reset();log.Clear();Sample(0,0);Sample(50,l);c.Reset();Sample(500,0);
  if(log.Count>0)throw new Exception("reset emitted click");
  var reader=new PadReader();reader.Begin((_,_)=>{});
  await Task.Delay(750);reader.Stop();
  return "14 gesture tests, XInput available="+reader.Available+" connected="+reader.Connected;
 }
}
