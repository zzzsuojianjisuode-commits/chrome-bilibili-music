using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Road;
record Song(string Bv,int Page,string Part,string Name,string Artist,int Seconds,string Key,bool Check=false,string Reason="",string Cover=""){
 public string FileName=>Path.Combine(AppContext.BaseDirectory,"歌词",Key+".lrc");
 public string Number=>"P"+Page.ToString("000");
 public string Duration=>Radio.Clock(Seconds);
 public string Badge=>File.Exists(FileName)? (Check?"需校时":"LRC"):Reason.Length>0?Reason:"无时间轴";
 public string Url=>"https://www.bilibili.com/video/"+Bv+"/?p="+Page;
}

class Lyrics {
 public record Line(double Time,string Words);
 public Line[] Lines=[];
 public void Load(string path){
  Lines=[];
  if (!File.Exists(path))return;
  var text=File.ReadAllText(path);
  var offset=Regex.Match(text,@"(?i)\[offset:\s*([+-]?\d+)\]");
  double.TryParse(offset.Groups[1].Value,out double ms);
  var result=new List<Line>();
  foreach(var line in text.Split('\n')){
   var times=Regex.Matches(line,@"\[(\d{1,3}):(\d\d(?:[.:]\d{1,3})?)\]");
   if(times.Count==0)continue;
   var words=Regex.Replace(line,@"\[[\d:.]+\]|<[\d:.]+>","").Trim();
   foreach(Match m in times){
    var time=int.Parse(m.Groups[1].Value)*60+double.Parse(m.Groups[2].Value.Replace(':','.'),CultureInfo.InvariantCulture);
    result.Add(new Line(time-ms/1000,words));
   }
  }
  Lines=result.GroupBy(x=>x.Time).OrderBy(g=>g.Key).Select(g=>new Line(g.Key,string.Join("  /  ",g.Select(x=>x.Words).Where(x=>x.Length>0).Distinct()))).ToArray();
 }
 public (string,string) Get(double pos){
  var i=Array.FindLastIndex(Lines,l=>l.Time<=pos);
  var next=Array.FindIndex(Lines,i+1,l=>l.Words.Length>0);
  return (i<0?"":Lines[i].Words,next<0?"":Lines[next].Words);
 }
}
record RadioState(Song? Song,double Position,double Total,bool Playing);
class Radio {
 public static string Clock(double d)=>TimeSpan.FromSeconds(Math.Max(0,d)).ToString(d>=3600?@"h\:mm\:ss":@"mm\:ss");
 public static readonly Song[] Library=JsonSerializer.Deserialize<Song[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"tracks.json")))!;
 GlobalSystemMediaTransportControlsSessionManager? manager;
 public string DebugInfo=""; public Session? Current;
 public Song? Last,Manual,Anchor;
 public volatile int Hint;
 public long change;
 public double lastPos,lastTotal;
 long lastSeen;
 Song[] possible=[];
 public static Song[] Candidates(double seconds,string bv,Song[] before,int dir){
  var fit=Library.Where(s=>s.Bv==bv&&Math.Abs(s.Seconds-seconds)<=3.2).ToArray();
  var sequence=before.Select(s=>Step(s,dir)).Where(fit.Contains).ToArray();
  return sequence.Length==0?fit:sequence;
 }
 string? lastBv;
 long titleAt;
 string window="";
 public static string? Identify(string title) =>title switch {
  "【经典】周杰伦全MV 【200P】"=>"BV1fx411N7bU",
  "【音乐MV】王力宏歌曲音乐合集"=>"BV1U14y1K7hy",
  _=>null};
 public static Song Step(Song now,int dir)=>Library[(Array.IndexOf(Library,now)+dir+Library.Length)%Library.Length];
 public static string BrowserTitle(){
  string title="";
  foreach(var p in Process.GetProcessesByName("chrome")){
   using(p){try{
    var name=p.MainWindowTitle;
    if(name.Contains("哔哩哔哩")&&name.Contains("bilibili"))title=name;
   }catch{}}
  }
  return title;
 }
 // Keep slow UI Automation calls off the media session polling path.
 Task<Song?>? tabProbe;
 long probeAt;
 string? probeBv;
 async Task<Song?> CheckPage(string bv,bool refresh){
  var now=Environment.TickCount64;
  if(tabProbe==null){
   if(!refresh && now-probeAt<1800)return null;
   probeAt=now;probeBv=bv;
   tabProbe=Task.Run(()=>{
    try{var scan=new ChromeTabs();scan.Scan();return scan.SingleMatch(bv);}catch{return null;}
   });
  }
  if(!tabProbe.IsCompleted && await Task.WhenAny(tabProbe,Task.Delay(180))!=tabProbe)return null;
  var result=await tabProbe;tabProbe=null;
  return bv==probeBv?result:null;
 }
 public async Task<RadioState?> Read(){
  manager??=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
  if(Environment.TickCount64-lastSeen>60000){possible=[];Last=Manual=null;lastBv=null;}
  DebugInfo="";foreach(var s in manager.GetSessions().Where(s=>s.SourceAppUserModelId.StartsWith("Chrome",StringComparison.OrdinalIgnoreCase))){
   var props=await s.TryGetMediaPropertiesAsync();
   string? bv=Identify(props.Title);
   if(bv==null){DebugInfo=props.Title.Contains("周杰伦")||props.Title.Contains("王力宏")?props.Title:"other";continue;}
   var time=s.GetTimelineProperties();var state=s.GetPlaybackInfo();
   double total=time.EndTime.TotalSeconds;
   bool playing=state.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
   double pos=time.Position.TotalSeconds; DebugInfo=$"{time.Position} {time.LastUpdatedTime} rate {state.PlaybackRate} {DateTimeOffset.Now}";
   if(playing)pos+=Math.Max(0,(DateTimeOffset.Now-time.LastUpdatedTime).TotalSeconds)*(state.PlaybackRate??1);
   DebugInfo+=$" duration={total} pos={pos}"; if(total<=0 || total>7200)continue;
   pos=Math.Clamp(pos,0,total);
   bool reset=bv!=lastBv || Math.Abs(total-lastTotal)>.25 || (pos<3 && (lastPos>total-5||Hint!=0&&lastPos>4&&Environment.TickCount64-change<30000));
   bool switching=Hint!=0&&Environment.TickCount64-change<23000;
   if(reset || Environment.TickCount64-titleAt>(switching?500:2200)){
    titleAt=Environment.TickCount64;window=await Task.Run(BrowserTitle);
   }
   bool Fits(Song t)=>t.Bv==bv&&Math.Abs(total-t.Seconds)<=3.2;
   var set=Library.Where(Fits).ToArray();
   var found=set.FirstOrDefault(t=>window.StartsWith(t.Part+"_",StringComparison.Ordinal));

   if(reset){
    Manual=null;
    bool hint=Hint!=0 && Environment.TickCount64-change<30000;
    var previous=(hint||lastPos>lastTotal-8)?possible:[];
    possible=Candidates(total,bv,previous,hint?Hint:1);
    if(possible.Length==1)found=possible[0];
    else if(found!=null&&!possible.Contains(found))found=null;
    Last=null; Hint=0;
   }
   if(found!=null && !possible.Contains(found))found=null;
   found=Manual??Last??found??(possible.Length==1?possible[0]:null);
   // Equal-length neighbours can change while paused at zero, with identical timelines.
   bool verifyMove=!reset && (switching || (Anchor!=null && Anchor!=Last && Fits(Anchor)));
   if(found==null||verifyMove){
    var precise=await CheckPage(bv,reset||verifyMove&&probeAt<change);
    if(precise!=null&&Fits(precise)){
     found=precise;
     if(verifyMove&&precise!=Last){Hint=0;Manual=null;}
    }
   }
   if(found==null&&Anchor!=null&&possible.Contains(Anchor))found=Anchor;
   Anchor=null;
   if(found!=null)possible=[found];
   lastSeen=Environment.TickCount64;
   lastPos=pos;lastTotal=total;lastBv=bv;
   Current=s;Last=found;
   return new(found,pos,total,playing);
  }
  Current=null;return null;
 }
 public async Task<bool> Resume(){
  var s=Current;
  if(s==null||Identify((await s.TryGetMediaPropertiesAsync()).Title)==null)return false;
  return await s.TryPlayAsync();
 }
 public async Task<bool> Control(int dir,System.Threading.CancellationToken cancel){
  var s=Current;
  if(s==null || Identify((await s.TryGetMediaPropertiesAsync()).Title)==null)return false;
  cancel.ThrowIfCancellationRequested();
  if(Current==null)return false;
  change=Environment.TickCount64;Hint=dir;
  return dir<0?await s.TrySkipPreviousAsync():dir>0?await s.TrySkipNextAsync():await s.TryTogglePlayPauseAsync();
 }
 public static int? Volume(int delta){
  using var dev=new MMDeviceEnumerator();
  using var endpoint=dev.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
  var sessions=endpoint.AudioSessionManager.Sessions;
  int? result=null;
  for(int i=0;i<sessions.Count;i++){
   using var session=sessions[i];
   try{
    using var p=Process.GetProcessById((int)session.GetProcessID);
    if(p.ProcessName!="chrome")continue;
    var v=session.SimpleAudioVolume;
    var n=Math.Clamp((int)Math.Round(v.Volume*100)+delta,0,100);
    if(delta!=0)v.Volume=n/100f;
    result=n;
   }catch(ArgumentException){}
  }
  return result;
 }
}
