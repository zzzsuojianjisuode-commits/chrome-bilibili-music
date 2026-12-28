using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.IO;
using System.Text.RegularExpressions;
namespace Road;
internal sealed class ChromeTabs {
 [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr arg);
 delegate bool EnumProc(IntPtr hwnd,IntPtr arg);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
 [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
 [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int cmd);
 [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,uint message,IntPtr w,IntPtr l);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int n);
 sealed record Tab(IntPtr Window,AutomationElement Element,Song? Track,string Bv,bool Selected);
 readonly List<Tab> matching=[];
 int windows,tabs,recognized,errors,selectedItems,editable;
 bool currentKnown;
 static Song? FromName(string name){
  if(!name.Contains("哔哩哔哩")&&!name.Contains("bilibili",StringComparison.OrdinalIgnoreCase))return null;
  return Radio.Library.FirstOrDefault(s=>name.StartsWith(s.Part+"_",StringComparison.Ordinal)||name.StartsWith(s.Part+" - 哔哩",StringComparison.Ordinal));
 }
 public static Song? FromUrl(string url){
  if(!url.StartsWith("http",StringComparison.OrdinalIgnoreCase))url="https://"+url;
  if(!Uri.TryCreate(url,UriKind.Absolute,out var u)||u.Scheme!="https"||(u.Host!="www.bilibili.com"&&u.Host!="bilibili.com"))return null;
  var m=Regex.Match(u.AbsolutePath,@"^/video/(BV[0-9A-Za-z]{10})/?$");
  if(!m.Success)return null;
  var n=Regex.Match(u.Query,@"[?&]p=(\d+)(?:&|$)");
  int page=n.Success&&int.TryParse(n.Groups[1].Value,out var p)?p:1;
  return Radio.Library.FirstOrDefault(s=>s.Bv==m.Groups[1].Value&&s.Page==page);
 }
 static AutomationElement? Box(IntPtr window){
  var root=AutomationElement.FromHandle(window);
  return root.FindFirst(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit),new PropertyCondition(AutomationElement.AutomationIdProperty,"view_1012")));
 }
 static Song? Page(IntPtr window){
  var bar=Box(window);
  return bar!=null && bar.TryGetCurrentPattern(ValuePattern.Pattern,out var val)?FromUrl(((ValuePattern)val).Current.Value):null;
 }
 static List<IntPtr> Windows(){
  var chrome=new HashSet<int>();
  foreach(var p in Process.GetProcessesByName("chrome")){using(p){chrome.Add(p.Id);}}
  List<IntPtr> handles=[];
  EnumWindows((hwnd,_)=>{
   if(!IsWindowVisible(hwnd))return true;
   GetWindowThreadProcessId(hwnd,out int pid);
   if(chrome.Contains(pid)){
    var s=new System.Text.StringBuilder(100);GetClassName(hwnd,s,s.Capacity);
    if(s.ToString()=="Chrome_WidgetWin_1")handles.Add(hwnd);
   }
   return true;
  },IntPtr.Zero);
  return handles;
 }
 public void Scan(){
  foreach(var h in Windows()){
   windows++;
   try{
    var root=AutomationElement.FromHandle(h);
    var strip=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Tab));
    if(strip==null){errors++;continue;}
    var items=strip.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem));
    tabs+=items.Count;
    foreach(AutomationElement e in items){
     var title=e.Current.Name;
     var selected=e.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var sel)&&((SelectionItemPattern)sel).Current.IsSelected;
     if(selected)selectedItems++;
     var song=FromName(title);
     var bv=song?.Bv??Radio.Identify(title.Split("_哔哩")[0]);
     if(selected&&(title.Contains("bilibili",StringComparison.OrdinalIgnoreCase)||title.Contains("哔哩哔哩"))){
      if(Box(h) is AutomationElement b&&b.TryGetCurrentPattern(ValuePattern.Pattern,out var vp)&& !((ValuePattern)vp).Current.IsReadOnly)editable++;
      var actual=Page(h);
      if(actual!=null){song=actual;bv=actual.Bv;currentKnown=true;}
     }
     if(bv!=null){recognized++;matching.Add(new(h,e,song,bv,selected));}
    }
   }catch(Exception){errors++;}
  }
 }
 static string ChromePath(){
  foreach(var d in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}){
   var path=Path.Combine(Environment.GetFolderPath(d),"Google","Chrome","Application","chrome.exe");
   if(File.Exists(path))return path;
  }
  throw new FileNotFoundException("未找到 Google Chrome");
 }
 static readonly SemaphoreSlim changing=new(1);
 static long launchAt;
 public static async Task<(string,Song?)> Go(Song preferred,bool specific,bool sessionExists){
  if(!await changing.WaitAsync(0))return ("Chrome 正在打开",null);
  var until=Environment.TickCount64+5500;
  var work=Task.Run(()=>{try{return new ChromeTabs().Navigate(preferred,specific,sessionExists,until);}finally{changing.Release();}});
  try{return await work.WaitAsync(TimeSpan.FromSeconds(7));}
  catch(TimeoutException){return ("Chrome 响应慢，暂不新建标签页",null);}
 }
 static void Foreground(IntPtr h){
  if(IsIconic(h)){ShowWindowAsync(h,9);Thread.Sleep(160);}
  SetForegroundWindow(h);
 }
 Tab? ChooseTab(Song target)=>matching.OrderByDescending(t=>t.Track==target)
  .ThenByDescending(t=>t.Bv==target.Bv).ThenByDescending(t=>t.Selected).FirstOrDefault();
 string? HoldLaunch(bool specific,bool sessionExists,long now){
  if(sessionExists)return specific?"请保持 Chrome 播放页可见后选歌":"沿用当前 Chrome 播放页面";
  if(windows>0 && (tabs==0||errors!=0))return "未能确认 Chrome 标签页，请恢复浏览器窗口后重试";
  if(launchAt!=0&&now-launchAt<15000)return "等待 Chrome 加载";
  return null;
 }
 (string,Song?) Navigate(Song target,bool specific,bool sessionExists,long until){
  Scan();
  if(Environment.TickCount64>until)return ("Chrome 响应慢，暂不新建标签页",null);
  var tab=ChooseTab(target);
  if(tab==null){
   var hold=HoldLaunch(specific,sessionExists,Environment.TickCount64);
   if(hold!=null)return (hold,null);
   var start=new ProcessStartInfo(ChromePath()){UseShellExecute=false};
   start.ArgumentList.Add(target.Url+"&autoplay=1");
   Process.Start(start)?.Dispose();launchAt=Environment.TickCount64;
   return ("已打开 Chrome  ·  "+target.Name,target);
  }
  var h=tab.Window;Foreground(h);
  if(!tab.Selected){
   if(tab.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var sel))((SelectionItemPattern)sel).Select();
   else if(tab.Element.TryGetCurrentPattern(InvokePattern.Pattern,out var inv))((InvokePattern)inv).Invoke();
   else return ("请在 Chrome 中选择已打开的 MV 标签",null);
   Thread.Sleep(260);
  }
  var current=Page(h);
  if(current!=null&&current!=target&&current.Bv!=tab.Bv)return ("播放页已变化，已取消跳转",null);
  if(!specific||current==target)return ("已切回 Chrome 的 MV 页面",current??tab.Track);
  if(current==null||GetForegroundWindow()!=h||Environment.TickCount64>until)return ("已找到播放页，请切回 Chrome 后再选歌",null);
  var box=Box(h);
  if(box==null||!box.TryGetCurrentPattern(ValuePattern.Pattern,out var pat))return ("Chrome 地址栏暂不可用",null);
  var value=(ValuePattern)pat;
  if(value.Current.IsReadOnly||FromUrl(value.Current.Value)!=current)return ("播放页已变化，已取消跳转",null);
  box.SetFocus();Thread.Sleep(80);
  if(GetForegroundWindow()!=h||!box.Current.HasKeyboardFocus||FromUrl(value.Current.Value)!=current)return ("请保持 Chrome 播放页在前台再选歌",null);
  value.SetValue(target.Url+"&autoplay=1");Thread.Sleep(100);
  if(GetForegroundWindow()!=h||!box.Current.HasKeyboardFocus||FromUrl(value.Current.Value)!=target)return ("未确认播放地址，已取消跳转",null);
  // Commit only to the specific verified Chrome window, never to the global input queue.
  if(!PostMessage(h,0x100,(IntPtr)13,(IntPtr)0x001C0001))return ("Chrome 无法接收跳转",null);
  PostMessage(h,0x101,(IntPtr)13,(IntPtr)unchecked((int)0xC01C0001));
  return ("正在切换  ·  "+target.Name,target);
 }
 public Song? SingleMatch(string bv){
  var matches=matching.Where(t=>t.Bv==bv&&t.Track!=null).ToArray();
  return matches.Length==1?matches[0].Track:matches.FirstOrDefault(t=>t.Selected)?.Track;
 }
 public string Summary()=>$"Chrome windows={windows} tabs={tabs} selectedItems={selectedItems} editable={editable} targets={recognized} activeKnown={currentKnown} errors={errors} selected={matching.Count(t=>t.Selected)} detected={string.Join(',',matching.Select(t=>t.Track?.Key))}";
 public static string Verify(){
  if(Radio.Library.Any(t=>FromUrl(t.Url)!=t||FromUrl(t.Url+"&autoplay=1")!=t||FromName(t.Part+"_哔哩哔哩_bilibili")?.Bv!=t.Bv)||FromUrl("https://bilibili.com.evil.invalid/video/BV1fx411N7bU/")!=null)throw new Exception("Chrome tab match");
  var sim=new ChromeTabs();
  if(sim.HoldLaunch(false,false,20000)!=null||sim.HoldLaunch(false,true,20000)==null)throw new Exception("launch when idle only");
  sim.windows=1;
  if(sim.HoldLaunch(true,false,20000)==null)throw new Exception("missing tabs");
  sim.tabs=3;sim.errors=1;
  if(sim.HoldLaunch(false,false,20000)==null)throw new Exception("incomplete scan");
  sim.errors=0;
  try{
   launchAt=20000;
   if(sim.HoldLaunch(false,false,22500)==null||sim.HoldLaunch(false,false,35500)!=null)throw new Exception("duplicate launch guard");
  }finally{launchAt=0;}
  foreach(var track in Radio.Library){
   sim.matching.Clear();
   var other=Radio.Library.First(t=>t.Bv!=track.Bv);
   sim.matching.Add(new(IntPtr.Zero,null!,other,other.Bv,true));
   sim.matching.Add(new(IntPtr.Zero,null!,null,track.Bv,false));
   if(sim.ChooseTab(track)?.Bv!=track.Bv)throw new Exception("album reuse");
   sim.matching.Add(new(IntPtr.Zero,null!,track,track.Bv,false));
   if(sim.ChooseTab(track)?.Track!=track)throw new Exception("exact tab reuse");
  }
  var scan=new ChromeTabs();scan.Scan();return $"launch guards, {Radio.Library.Length} tab choices + "+scan.Summary();
 }
}
