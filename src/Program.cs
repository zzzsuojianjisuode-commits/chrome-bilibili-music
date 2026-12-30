using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System.Diagnostics;
using Forms=System.Windows.Forms;
namespace Road;

class Program {
 [STAThread] public static void Main(string[] args){
  bool test=args.Contains("--test");
  using var mutex=new Mutex(true,"Local\\RoadRadio_ChromeMV"+(test?"_test":""),out bool created);
  using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,"Local\\RoadRadio_Show_ChromeMV"+(test?"_test":""));
  if(!created){signal.Set();return;}
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  app.DispatcherUnhandledException+=(_,e)=>{
   try{File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"error.log"),DateTime.Now+" "+e.Exception+Environment.NewLine);}catch{}
   e.Handled=true;
  };
  try{
   if(!File.Exists(Path.Combine(AppContext.BaseDirectory,"tracks.json"))||Radio.Library.Length==0){
    if(!test)MessageBox.Show("请先按照 README 导入曲库，将 tracks.json 放在 RoadRadio.exe 旁。","弯道电台");
    Environment.ExitCode=2;return;
   }
   var w=new Main();app.MainWindow=w;
   app.Startup+=async(_,_)=>{
    if(test){await w.Test();app.Shutdown();return;}
    w.Init(signal,args.Contains("--tray"));
   };
   app.Run();
  }catch(Exception e){File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"error.log"),e.ToString());}
 }
}
class Preferences{
 public Dictionary<string,double> Offsets{get;set;}=new();
 public int Position{get;set;}
 public double? X{get;set;}
 public double? Y{get;set;}
 public bool Controller{get;set;}=true;
 public bool Locked{get;set;}
 public string? Recent{get;set;}
 public long Seen{get;set;}
 public bool Show{get;set;}=true;
 public bool AutoStart{get;set;}=true;
}
public partial class Main :Window{
 [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint vk);
 [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
 readonly Key[] keys=[Key.Left,Key.Right,Key.Space,Key.Up,Key.Down,Key.L,Key.OemOpenBrackets,Key.OemCloseBrackets,Key.P,Key.M,Key.C,Key.K];
 readonly Hud hud=new();
 Radio chrome=new();
 readonly PadReader pad=new();
 readonly System.Windows.Media.Imaging.BitmapImage fallback;
 string showing="";
 readonly Dictionary<string,string> coverMap=new();
 DateTime indexedAt;
 long indexCheck;
 string CoverFor(Song? t){
  if(t==null)return "";
  var tick=Environment.TickCount64;
  if(tick>=indexCheck){
   indexCheck=tick+5000;
   try{
    string path=Path.Combine(AppContext.BaseDirectory,"tracks.json");
    var stamp=File.GetLastWriteTimeUtc(path);
    if(stamp!=indexedAt){
     var fresh=JsonSerializer.Deserialize<Song[]>(File.ReadAllText(path));
     if(fresh!=null){
      foreach(var s in fresh)coverMap[s.Key]=s.Cover;
      indexedAt=stamp;
     }
    }
   }catch(IOException){}catch(JsonException){}
  }
  return coverMap.GetValueOrDefault(t.Key,t.Cover);
 }
 static System.Windows.Media.Imaging.BitmapImage ReadCover(string path){
  var pic=new System.Windows.Media.Imaging.BitmapImage();
  using var f=File.OpenRead(path);
  pic.BeginInit();pic.CreateOptions=System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;pic.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;pic.DecodePixelWidth=540;pic.StreamSource=f;pic.EndInit();pic.Freeze();return pic;
 }
 void Artwork(string name){
  if(name==showing)return;
  showing=name;var image=fallback;
  if(!string.IsNullOrWhiteSpace(name)&&Path.GetFileName(name)==name){
   try{image=ReadCover(Path.Combine(AppContext.BaseDirectory,"封面",name));}catch{image=fallback;}
  }
  Art.ImageSource=image;hud.Art.ImageSource=image;
 }
 void EnablePad(bool enable,bool changed=false){
  if(enable!=pad.Enabled||changed){
   pad.Enabled=false;
   System.Threading.Interlocked.Increment(ref pad.Generation);pad.Enabled=enable;
  }
 }
 void StartPad(){
  pad.Begin((gen,id)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
   if(!exiting&&gen==pad.Generation&&pad.Enabled&&prefs.Controller&&status!=null)_=Handle(id,true);
  })));
 }
 readonly Lyrics lyrics=new();
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(290)};
 readonly string config=Path.Combine(AppContext.BaseDirectory,"偏好.json");
 Preferences prefs=new();
 readonly Forms.NotifyIcon tray=new();
 bool exiting,busy,opening,sending;
 long movingUntil,movingSince,playUntil;
 Song? playExpected,queued;
 bool linked;
 long nextRetry;
 double? playSample;
 string startupHint="";
 int requestVersion;
 Song? moveFrom,moveTarget;
 double fromTime,fromTotal;
 bool loading=>Environment.TickCount64<movingUntil;
 string transition="";
 string checkPath="";
 long probeUntil;
 void Probe(string note){
  if(checkPath.Length==0||Environment.TickCount64>probeUntil)return;
  try{File.AppendAllText(checkPath,DateTime.Now.ToString("HH:mm:ss.fff")+" "+note+Environment.NewLine);}catch{}
 }
 RadioState? status;
 Song? song;
 string artist="",note="",conflicts="";
 long noteUntil,readAt,raised,lastRefresh,lastProbe;int bootCount;
 double offset;
 public Main(){
  InitializeComponent();
  fallback=ReadCover(Path.Combine(AppContext.BaseDirectory,"cover.png"));Art.ImageSource=fallback;hud.Art.ImageSource=fallback;
  PadSwitch.Click+=(_,_)=>{prefs.Controller=!prefs.Controller;EnablePad(status!=null&&prefs.Controller,true);Save();Draw();};
  Header.MouseLeftButtonDown+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)DragMove();};
  CloseBtn.Click+=(_,_)=>Hide();
  QueueBtn.Click+=(_,_)=>Panel(1);
  MenuBtn.Click+=(_,_)=>Panel(2);
  VolumeBtn.Click+=(_,_)=>{try{Level.Text=Radio.Volume(0)?.ToString()+"%";VolumePanel.IsOpen=true;}catch{Notify("没有可调节的浏览器音量");}};
  try{if(File.Exists(config))prefs=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(config))??new();}catch{}
  hud.Place(prefs.Position);hud.SetLock(prefs.Locked);
  if(prefs.X is double x && prefs.Y is double y && x>=SystemParameters.VirtualScreenLeft && y>=SystemParameters.VirtualScreenTop &&
   x+hud.Width<=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth+1 &&
   y+hud.Height<=SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight+1){hud.Left=x;hud.Top=y;}
  var recent=Environment.GetEnvironmentVariable("ROADRADIO_RESUME")??(DateTimeOffset.UtcNow.ToUnixTimeSeconds()-prefs.Seen<600?prefs.Recent:null);
  chrome.Anchor=Radio.Library.FirstOrDefault(t=>t.Key==recent);
  hud.Command=async id=>await Handle(id);
  hud.Moved=()=>{prefs.X=hud.Left;prefs.Y=hud.Top;Save();};
  LockHud.Click+=async(_,_)=>await Handle(11);
  SetList();
  All.Click+=(_,_)=>Choose("");Lee.Click+=(_,_)=>Choose("王力宏");Jay.Click+=(_,_)=>Choose("周杰伦");
  Filter.TextChanged+=(_,_)=>SetList();
  Play.Click+=async(_,_)=>await Selected();Songs.MouseDoubleClick+=async(_,e)=>{if(ItemsControlFrom(e.OriginalSource)!=null)await Selected();};
  Songs.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter)await Selected();};
  Prev.Click+=async(_,_)=>await Handle(0);Next.Click+=async(_,_)=>await Handle(1);Pause.Click+=async(_,_)=>await Handle(2);
  Up.Click+=async(_,_)=>await Handle(3);Down.Click+=async(_,_)=>await Handle(4);
  ShowHud.Click+=async(_,_)=>await Handle(5);Early.Click+=async(_,_)=>await Handle(6);Late.Click+=async(_,_)=>await Handle(7);
  Position.Click+=async(_,_)=>await Handle(8);Reset.Click+=(_,_)=>Shift(0);
  ChromeMode.Click+=async(_,_)=>await OpenChrome(null,true);
  AutoPlay.Click+=(_,_)=>{prefs.AutoStart=!prefs.AutoStart;Save();Draw();};
  Bind.Click+=(_,_)=>{
   if(Songs.SelectedItem is Song t && status!=null && Math.Abs(t.Seconds-status.Total)<4){
    chrome.Manual=t;readAt=0;Notify("已绑定 "+t.Part);
   }else Notify("请选中与 Chrome 当前播放时长相符的分 P");};
  OpenFolder.Click+=(_,_)=>Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"歌词")){UseShellExecute=true});
  ToTray.Click+=(_,_)=>Hide();Quit.Click+=(_,_)=>QuitApp();
  Closing+=(_,e)=>{if(!exiting){e.Cancel=true;Hide();}};
  StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)Hide();};
  Activated+=(_,_)=>{SetList();if(song!=null)lyrics.Load(song.FileName);};
 }
 object? ItemsControlFrom(object o)=>o is DependencyObject d?System.Windows.Controls.ItemsControl.ContainerFromElement(Songs,d):null;
 void Panel(int which){
  bool q=which==1&&Queue.Visibility!=Visibility.Visible;
  bool s=which==2&&Settings.Visibility!=Visibility.Visible;
  Queue.Visibility=q?Visibility.Visible:Visibility.Collapsed;Settings.Visibility=s?Visibility.Visible:Visibility.Collapsed;
  Height=264+(q?338:s?312:0);
  if(!double.IsNaN(Top))Top=Math.Max(SystemParameters.WorkArea.Top, Math.Min(Top,SystemParameters.WorkArea.Bottom-Height));
  if(q){SetList();if(song!=null && Songs.Items.Contains(song)){Songs.SelectedItem=song;Songs.ScrollIntoView(song);}}
 }
 static readonly System.Windows.Media.Geometry playingIcon=System.Windows.Media.Geometry.Parse("M0 0 H6 V18 H0 Z M10 0 H16 V18 H10 Z");
 static readonly System.Windows.Media.Geometry stoppedIcon=System.Windows.Media.Geometry.Parse("M0,0 L16,10 L0,20 Z");
 static readonly System.Windows.Media.Brush peach=(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#F5B398")!;
 void Save(){
  try{File.WriteAllText(config,JsonSerializer.Serialize(prefs));}
  catch{Notify("未能保存偏好，请检查目录写入权限");}
 }
 void Choose(string a){artist=a;Filter.Clear();SetList();}
 void SetList(){
  var last=Songs.SelectedItem as Song;
  var set=Radio.Library.Where(t=>(artist==""||artist==t.Artist)&&(t.Artist+" "+t.Number+" "+t.Name+" "+t.Part).Contains(Filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
  Songs.ItemsSource=set;Songs.SelectedItem=last!=null&&set.Contains(last)?last:set.FirstOrDefault();
  CountLabel.Text=$"{set.Length} 首   /   {set.Count(t=>File.Exists(t.FileName))} 份歌词";
 }
 void Notify(string text){note=text;noteUntil=Environment.TickCount64+3200;Notice.Text=text;}
 void FocusMain(){Show();WindowState=WindowState.Normal;Activate();}
 void QuitApp(){
  exiting=true;timer.Stop();pad.Stop();Save();tray.Visible=false;tray.Dispose();
  var h=new WindowInteropHelper(this).Handle;
  for(int i=0;i<keys.Length;i++)UnregisterHotKey(h,i+1);
  hud.Close();Application.Current.Shutdown();
 }
 void Hotkeys(){
  var h=new WindowInteropHelper(this).EnsureHandle();
  HwndSource.FromHwnd(h).AddHook((IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool used)=>{
   if(msg==0x312){used=true;_=Handle((int)wp-1);}return IntPtr.Zero;});
  for(int i=0;i<keys.Length;i++)
   if(!RegisterHotKey(h,i+1,0x4003,(uint)KeyInterop.VirtualKeyFromKey(keys[i])))conflicts+=" "+keys[i];
 }
 public void Init(EventWaitHandle signal,bool silent){
  Hotkeys();
  tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??System.Drawing.SystemIcons.Application;
  tray.Text="弯道电台  ·  Ctrl + Alt + M";
  var menu=new Forms.ContextMenuStrip();
  menu.Items.Add("打开控制台",null,(_,_)=>FocusMain());
  menu.Items.Add("显示 / 隐藏歌词",null,async(_,_)=>await Handle(5));
  menu.Items.Add("退出弯道电台",null,(_,_)=>QuitApp());
  tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>FocusMain();tray.Visible=true;
  if(Environment.GetEnvironmentVariable("ROADRADIO_BOOT_TEST")=="1"){
   checkPath=Path.Combine(Environment.CurrentDirectory,"controller-check.txt");probeUntil=Environment.TickCount64+900000;
  }
  StartPad();if(!silent)FocusMain();
  timer.Tick+=async(_,_)=>{if(signal.WaitOne(0)){FocusMain();if(prefs.AutoStart)_=OpenChrome(null);}await Tick();};timer.Start();
  if(!silent&&prefs.AutoStart)_=OpenChrome(null);

 }
 async Task Selected(){if(Songs.SelectedItem is Song s)await OpenChrome(s);}
 void CancelStart(){
  requestVersion++;playUntil=0;playExpected=null;playSample=null;startupHint="";
 }
 void ExpectStart(Song target){
  chrome.Anchor=playExpected=target;
  var now=Environment.TickCount64;
  playUntil=now+20000;nextRetry=now+600;readAt=0;
  if(status?.Song!=target)BeginChange(target,"正在加载  ·  "+target.Name);
  else {movingUntil=0;Notify("正在确认播放  ·  "+target.Name);}
 }
 async Task OpenChrome(Song? requested,bool reveal=false){
  if(exiting)return;
  if(opening){if(requested!=null)queued=requested;return;}
  opening=true;
  try{
   if(!reveal){CancelStart();movingUntil=0;}
   if(status==null&&!busy)await Tick();
   var current=status?.Song;
   var track=requested??current??Radio.Library.FirstOrDefault(t=>t.Key==prefs.Recent)??Radio.Library[0];
   if(reveal){
    var (message,_)=await ChromeTabs.Go(track,true,status!=null);
    Notify(message);return;
   }
   var answer=await ChromeLink.Send(requested==null?"resume":"select",track);
   if(exiting)return;
   if(answer!=null){
    linked=true;Probe("extension "+answer.state+" "+answer.key);
    if(answer.state is "loading" or "ready" or "timeout"){
     ExpectStart(requested??answer.Track??track);
    }else Notify("Chrome 播放页已变化，请重试");
    return;
   }
   if(linked){Notify("Chrome 扩展正在重连，请稍后再试");return;}
   if(status!=null){
    if(requested!=null&&requested!=current){
     Notify("后台选曲需要连接 Chrome 扩展");return;
    }
    if(status.Playing)return;
    if(current!=null)ExpectStart(current);
    var radio=chrome;
    await Task.Run(()=>radio.Resume()).WaitAsync(TimeSpan.FromSeconds(3));
    readAt=0;return;
   }
   var (text,mv)=await ChromeTabs.Go(track,false,false);
   Notify(text);Probe(text);
   if(mv!=null)ExpectStart(mv);
  }catch(Exception e){Notify("Chrome   "+e.Message);}
  finally{
   opening=false;
   if(queued is Song pending){queued=null;_=OpenChrome(pending);}
  }
 }
 async Task CheckStart(LinkReply? page){
  if(playExpected is not Song target)return;
  var now=Environment.TickCount64;
  startupHint=page?.StartupHint??"正在连接 Chrome";
  if(now>=playUntil){
   var failure=page?.state is "timeout" or "error"?"Chrome 扩展响应超时，请重新加载扩展":
    page?.reason is "background" or "frozen" or "waking"?"后台启动未确认，请检查 MV 标签页":
    "播放未确认，请检查 Chrome 的自动播放或网络";
   CancelStart();movingUntil=0;
   Notify(failure);return;
  }
  bool matched=status?.Song==target && (page==null||page.state=="ready");
  if(matched&&status!.Playing){
   if(playSample is double before&&status.Position>before+.05){
    Probe("playing "+target.Key);CancelStart();
    if(page?.muted==true)Notify("Chrome 播放页已静音");
    else noteUntil=0;
    return;
   }
   if(playSample==null){playSample=status.Position;return;}
   playSample=status.Position;
   if(page==null)return;
  }else playSample=null;
  if(now<nextRetry)return;
  nextRetry=now+1250;
  if(page!=null){
   if(page.state=="timeout" || (page.Track==target&&page.state is "loading" or "ready"))
    await ChromeLink.Send("ensure",target);
  }else if(matched){
   var radio=chrome;
   try{await Task.Run(()=>radio.Resume()).WaitAsync(TimeSpan.FromSeconds(2));}
   catch(TimeoutException){Probe("resume timeout");}
  }else chrome.Anchor=target;
 }
 void BeginChange(Song? target,string text){
  movingSince=Environment.TickCount64;movingUntil=movingSince+23000;
  moveFrom=status?.Song;moveTarget=target;transition=text;
  fromTime=status?.Position??0;fromTotal=status?.Total??0;
  Notify(text);Probe("switch "+moveFrom?.Key+" -> "+target?.Key);
  Draw();
 }
 void FinishChange(){
  if(movingUntil==0)return;
  var elapsed=Environment.TickCount64-movingSince;
  if(status!=null && (playExpected==null||status.Song==playExpected) && (status.Song!=moveFrom&&status.Song!=null||Math.Abs(status.Total-fromTotal)>.25||status.Position+2<fromTime)){
   Probe("arrived "+status.Song?.Key+" after="+elapsed);movingUntil=0;noteUntil=0;return;
  }
  if(!loading){
   movingUntil=0;chrome.Hint=0;Probe("switch timeout");Notify("切歌未确认，请检查 Chrome 播放页");
  }
 }
 void Shift(double d){
  if(song==null)return;
  offset=d==0?0:Math.Clamp(offset+d,-600,600);prefs.Offsets[song.Key]=offset;Save();
  Notify("歌词"+(offset<0?"提前 ":"延后 ")+Math.Abs(offset).ToString("0.0")+" 秒");
 }
 async Task Handle(int id,bool fromPad=false){
  try{
   if(id<=2){
    int dir=id==0?-1:id==1?1:0;
    if(sending||opening)return;
    if((!linked&&chrome.Current==null)||status==null){
     if(loading){Notify("正在等待 Chrome 加载");return;}
     if(!fromPad&&id==2)await OpenChrome(null);
     else Notify("请先打开播放列表");return;
    }
    if(dir!=0&&loading&&Environment.TickCount64-movingSince<1500)return;
    CancelStart();
    sending=true;
    try{
     var r=chrome;
     var action=(fromPad?(id==0?"L3 双击  ·  ":id==1?"R3 双击  ·  ":"手柄  ·  "):"")+(dir==0?(status.Playing?"暂停":"继续"):dir<0?"上一首":"下一首");
     Probe(action);
     if(dir==0&&!status.Playing){await OpenChrome(null);return;}
     if(linked&&status.Song is Song selected){
      if(dir!=0){await OpenChrome(Radio.Step(selected,dir));return;}
      var reply=await ChromeLink.Send("pause",selected);
      Notify(reply?.state=="ready"&&!reply.playing?action:"暂停未确认，请重试");
      readAt=0;return;
     }
     if(dir!=0)BeginChange(status.Song is Song previous?Radio.Step(previous,dir):null,action);
     else {Notify(action);Draw();}
     using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
     var ok=await Task.Run(()=>r.Control(dir,timeout.Token)).WaitAsync(timeout.Token);
     Probe("command accepted="+ok);
     if(!ok){movingUntil=0;r.Hint=0;Notify("Chrome 未接受指令，请检查播放页");}
     readAt=0;
    }catch(Exception e){
     movingUntil=0;chrome.Hint=0;readAt=0;
     Probe("command "+e.GetType().Name);
     Notify(e is OperationCanceledException?"Chrome 响应超时，可再试一次":"Chrome 未响应，请检查播放页");
     Draw();
    }
    finally{sending=false;}
   }else if(id==3||id==4){
    var d=id==3?5:-5;
    if(status!=null){
     int? v=Radio.Volume(d);Level.Text=v+"%";Notify(v==null?"找不到 Chrome 音频会话":$"Chrome 音量  {v}%");
    }else Notify("请先播放收藏夹中的 MV");
   }else if(id==5){prefs.Show=!prefs.Show;Save();Notify(prefs.Show?"歌词已开启":"歌词已隐藏");}
   else if(id==6||id==7)Shift(id==6?-.5:.5);
   else if(id==8){prefs.Position=(prefs.Position+1)%3;prefs.X=prefs.Y=null;hud.Place(prefs.Position);Save();}
   else if(id==9){if(IsActive)Hide();else FocusMain();}
   else if(id==10){prefs.Show=true;hud.Controls(!hud.Expanded);Save();}
   else if(id==11){prefs.Locked=!prefs.Locked;hud.SetLock(prefs.Locked);Save();Notify(prefs.Locked?"已锁定   ·   Ctrl + Alt + K 解锁":"可以拖动   ·   右键展开控制");}
  }catch(Exception e){Notify(e.Message);}
 }
 async Task Tick(){
  if(busy||exiting)return;busy=true;
  try{
   var now=Environment.TickCount64;
   if(now-readAt>480||readAt==0){
    var version=requestVersion;
    var page=await ChromeLink.Send("state");
    if(exiting||version!=requestVersion)return;
    if(linked!=(page!=null))Probe(page==null?"extension disconnected":"extension connected");
    linked=page!=null;
    if(page!=null){
     if(page.state is not ("timeout" or "error" or "changed")){
      status=page.Playback;
      if(status?.Song!=null)chrome.Anchor=status.Song;
      readAt=Environment.TickCount64;
     }else if(playExpected!=null){
      // The previous track is not proof of a successful switch.
      status=null;readAt=Environment.TickCount64;
     }
    }else{
     var activeRadio=chrome;
     try{
      var media=await Task.Run(()=>activeRadio.Read()).WaitAsync(TimeSpan.FromSeconds(2.4));
      if(version!=requestVersion)return;
      status=media;readAt=Environment.TickCount64;
     }catch(Exception e){
      Probe("session reset "+e.GetType().Name);chrome=new Radio{Anchor=status?.Song};readAt=now;
      if(!loading)Notify("重新连接 Chrome");
     }
    }
    FinishChange();
    await CheckStart(page);
   }
   if(exiting)return;
   if(IsVisible&&now-lastRefresh>20000){lastRefresh=now;Songs.Items.Refresh();}
   Draw();
  }catch(Exception e){if(!exiting){EnablePad(false);Notice.Text=e.Message;hud.Hide();}}
  finally{busy=false;}
 }
 void Draw(){
  long now=Environment.TickCount64;
  var t=status?.Song;
  EnablePad(prefs.Controller&&status!=null,song!=t);
  PadSwitch.Content=prefs.Controller?"已开启":"已关闭";
  PadSwitch.Foreground=prefs.Controller?peach:System.Windows.Media.Brushes.LightGray;
  PadState.Text=!pad.Available?"XInput 不可用":pad.Connected==0?"未检测到 XInput 手柄":"已连接   ·   按 L3 / R3 暂停，双击切上一首 / 下一首";
  bool pending=loading&&status!=null&&now-movingSince>2600;
  if(!loading||pending)Artwork(CoverFor(t));
  if(song!=t){
   song=t;
   if(t!=null){
    prefs.Offsets.TryGetValue(t.Key,out offset);
    lyrics.Load(t.FileName);
    if(timer.IsEnabled){prefs.Recent=t.Key;prefs.Seen=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Save();}
   }
  }
  var active=now<noteUntil;
  string info=linked?"Chrome · 已连接":"Chrome";
  AutoPlay.Content=prefs.AutoStart?"启动自动播放  ·  开":"启动自动播放  ·  关";
  Notice.Text=active?note:conflicts.Length>0?"快捷键被占用   Ctrl + Alt +"+conflicts:
    linked?"Chrome 扩展已连接  ·  双击歌曲后台播放":"Chrome 扩展未连接  ·  后台选曲需要启用扩展";
  Mode.Text=status==null?"":info+(status.Playing?"":"   ·   已暂停");
  ShowHud.Foreground=prefs.Show?peach:System.Windows.Media.Brushes.Gray;
  LockHud.Content=prefs.Locked?"解锁拖动":"锁定穿透";
  PauseIcon.Data=status?.Playing==true?playingIcon:stoppedIcon;
  PauseIcon.Margin=status?.Playing==true?new Thickness(0):new Thickness(3,0,0,0);
  ShiftInfo.Text=t==null?"歌词校时":"歌词校时   "+offset.ToString("+0.0;-0.0;0.0")+" s";
  if(loading&&!pending){
   bool slow=now-movingSince>3800;
   var name=moveTarget?.Name??"正在切换";
   var hint=slow?(startupHint.Length>0?startupHint:"等待 Chrome 切歌")+"   ·   "+(now-movingSince)/1000+" s":transition;
   Now.Text=name;Artist.Text=moveTarget?.Artist??"Chrome";Lyric.Text=hint;
   Progress.Value=0;TimeLabel.Text="00:00";EndLabel.Text="--:--";
   Artwork(CoverFor(moveTarget));
   if(prefs.Show){hud.Draw(hint,name,"");if(!hud.IsVisible)hud.Show();}else hud.Hide();
   return;
  }
  if(status==null){
   Progress.Value=0;TimeLabel.Text="00:00";EndLabel.Text="--:--";Artist.Text="王力宏  ·  周杰伦";
   Now.Text="我的收藏";
   Lyric.Text=active?note:"点播放打开 Chrome，或从右下角列表选歌";
   hud.Hide();return;
  }
  double pos=Math.Min(status.Total,status.Position+(status.Playing?Math.Max(0,now-readAt)/1000d:0));
  TimeLabel.Text=Radio.Clock(pos);EndLabel.Text=Radio.Clock(status.Total);
  Progress.Value=pos/Math.Max(status.Total,1);
  Now.Text=t==null?"等待识别分 P":t.Name;
  Artist.Text=t==null?"哔哩哔哩":t.Artist+"   ·   "+t.Number;
  var (line,next)=t!=null?lyrics.Get(pos-offset):("","");
  var msg=t==null?"将 Chrome 切回 MV 标签页，或在控制台手动绑定":lyrics.Lines.Length==0?"暂无逐行歌词":next==""?"尾奏":"♪";
  Lyric.Text=active?note:line.Length>0?line:next.Length>0&&lyrics.Lines.Length>0&&pos-offset<lyrics.Lines[0].Time?next:msg;
  if(!prefs.Show){hud.Hide();return;}

  if(pending){
   note="等待 Chrome 切歌   ·   "+(now-movingSince)/1000+" s";active=true;
   Notice.Text=note;
  }
  var label=t==null?"弯道电台   ·   Chrome":line.Length>0?t.Name+"   ·   "+t.Artist:t.Artist+"   ·   "+t.Number;
  hud.Draw(active?note:(status.Playing?"":"已暂停   ·   ")+label,line.Length>0?line:t?.Name??"等待识别分 P",TimeLabel.Text+"  /  "+EndLabel.Text,Progress.Value,status.Playing);
  if(!hud.IsVisible)hud.Show();
  if(bootCount<32 && now-lastProbe>5000 && Environment.GetEnvironmentVariable("ROADRADIO_BOOT_TEST")=="1"){
   lastProbe=now;bootCount++;
   try{File.WriteAllText(Path.Combine(Environment.CurrentDirectory,"bootcheck.txt"),$"{t?.Key} {TimeLabel.Text} lines={lyrics.Lines.Length} visible={hud.IsVisible} position={hud.Left},{hud.Top} size={hud.Width},{hud.Height} drag={hud.IsHitTestVisible} gamepads={pad.Connected} cover={showing} conflicts={conflicts}");}catch{}
  }
  if(now-raised>3000){hud.Raise();raised=now;}
 }
 public async Task Test(){
  var log=Path.Combine(Environment.CurrentDirectory,"result.txt");
  void Check(bool b,string text){File.AppendAllText(log,(b?"OK ":"FAIL ")+text+"\n");if(!b)throw new Exception(text);}
  File.WriteAllText(log,"");
  try{
   var possible=Radio.Candidates(249,"BV1fx411N7bU",[],1);
   possible=Radio.Candidates(276,"BV1fx411N7bU",possible,1);
   possible=Radio.Candidates(136,"BV1fx411N7bU",possible,1);
   Check(possible.Length==1&&possible[0].Page==61,"Chrome sequence");
   Check(Radio.Library.Length>188&&Radio.Library.DistinctBy(x=>x.Key).Count()==Radio.Library.Length,"unique track keys");
   var s=Radio.Library.Last(t=>t.Bv==Radio.Library[0].Bv);
   Check(Radio.Step(s,1).Page==1&&Radio.Step(Radio.Step(s,1),-1)==s&&Radio.Step(Radio.Library[0],-1)==Radio.Library[^1],"boundary");
   int count=0;
   foreach(var item in Radio.Library.Where(t=>File.Exists(t.FileName))){
    lyrics.Load(item.FileName);if(lyrics.Lines.Length<4)throw new Exception(item.Key);
    count++;
   }
   Check(count==Radio.Library.Count(t=>File.Exists(t.FileName)),"LRC "+count);
   var gaps=Path.Combine(Environment.CurrentDirectory,"demo-gaps.lrc");
   File.WriteAllText(gaps,"[00:52.00]A\n[01:03.00]\n[01:42.00]B");
   lyrics.Load(gaps);
   Check(lyrics.Get(48).Item1==""&&lyrics.Get(53).Item1.Length>0&&lyrics.Get(91).Item1==""&&lyrics.Get(102).Item1.Length>0,"partial lyrics and intentional gaps");
   var demo=Path.Combine(Environment.CurrentDirectory,"demo.lrc");File.WriteAllText(demo,"[offset:100]\n[00:01.20][00:04.20]A\n[00:03.20]B");
   lyrics.Load(demo);Check(lyrics.Get(1)==("","A")&&lyrics.Get(1.2)==("A","B")&&lyrics.Get(4.2)==("A",""),"timestamps");
   Check(true,await PadReader.Verify());
   Check(true,await Task.Run(ChromeTabs.Verify).WaitAsync(TimeSpan.FromSeconds(8)));
   if(!System.Diagnostics.Process.GetProcessesByName("RoadRadio").Any(p=>p.Id!=Environment.ProcessId)){
    Hotkeys();Check(conflicts.Length==0,"hotkey conflicts "+conflicts);
   }
   var images=Radio.Library.Where(t=>t.Cover!="").Select(t=>t.Cover).Distinct().ToArray();
   foreach(var name in images){Artwork(name);if(Art.ImageSource==fallback||hud.Art.ImageSource!=Art.ImageSource){ReadCover(Path.Combine(AppContext.BaseDirectory,"封面",name));throw new Exception("Cover "+name);}}
   Artwork("bad-file-test.jpg");Check(Art.ImageSource==fallback&&hud.Art.ImageSource==fallback,"covers "+images.Length+" fallback");
   status=await chrome.Read();readAt=Environment.TickCount64;prefs.Show=false;Draw();Check(true,"Chrome "+status?.Song?.Key+" "+TimeLabel.Text+" "+Mode.Text+" "+chrome.DebugInfo);
   Check(true,"Volume read only "+Radio.Volume(0));
   Artwork(CoverFor(Radio.Library[187]));
   hud.Draw("周杰伦   ·   七里香","搁浅","01:35  /  04:24",95.0/264);
   Render(hud,"hud.png");hud.Controls(true);Render(hud,"expanded.png");hud.Controls(false);
   hud.Place(0);Check(Math.Abs(hud.Top+hud.Height+76-SystemParameters.PrimaryScreenHeight)<1,"bottom center");
   var origin=new Point(hud.Left,hud.Top);hud.Reposition(origin,new Vector(25,-50),1.25,1.25);
   Check(Math.Abs(hud.Left-origin.X-20)<.01&&Math.Abs(hud.Top-origin.Y+40)<.01,"drag delta at 125%");
   hud.SetLock(true);Check(!hud.IsHitTestVisible,"locked");hud.SetLock(false);Check(hud.IsHitTestVisible,"draggable");
   status=new RadioState(Radio.Library[187],95,264,true);readAt=Environment.TickCount64;Draw();ShowHud.Foreground=peach;
   Lyric.Text="七里香   /   2004";Render(this,"window.png");Panel(1);Render(this,"queue.png");Panel(2);Render(this,"settings.png");
   var previous=status;
   prefs.Show=false;BeginChange(Radio.Step(status.Song!,1),"R3 双击");Check(loading,"pending feedback");
   movingSince-=4000;Draw();
   Check(loading&&Now.Text==previous.Song!.Name&&Progress.Value>0,"pending switch preserves playback progress");
   status=null;FinishChange();Check(loading,"kept feedback across temporary session loss");
   status=new RadioState(Radio.Library[188],0,284,true);FinishChange();Check(!loading,"switch finished");
   status=previous;BeginChange(Radio.Step(status.Song!,1),"R3 双击");movingUntil=Environment.TickCount64-1;FinishChange();
   Check(!loading&&note.Contains("未确认"),"timeout recovery");
  }catch(Exception e){File.AppendAllText(log,e.ToString());Environment.ExitCode=1;}
 }
 static void Render(Window w,string name){
  var d=(FrameworkElement)w.Content;var size=new Size(w.Width,w.Height);
  d.Measure(size);d.Arrange(new Rect(size));d.UpdateLayout();
  var b=new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.Width,(int)w.Height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
  b.Render(d);
  var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
  using var f=File.Create(name);png.Save(f);
 }
}
