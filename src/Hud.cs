using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;
namespace Road;
public partial class Hud:Window{
 [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
 [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);
 [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr pos,int x,int y,int w,int h,uint flags);
 public Action<int>? Command;
 public bool Expanded{get;private set;}
 public bool Locked{get;private set;}
 public Action? Moved;
 Point? drag;
 Point start;
 void DragStart(object sender,System.Windows.Input.MouseButtonEventArgs e){
  if(Locked)return;
  drag=PointToScreen(e.GetPosition(this));start=new Point(Left,Top);Face.CaptureMouse();e.Handled=true;
 }
 void DragUpdate(object sender,System.Windows.Input.MouseEventArgs e){
  if(drag==null||!Face.IsMouseCaptured)return;
  var delta=PointToScreen(e.GetPosition(this))-drag.Value;
  var dpi=VisualTreeHelper.GetDpi(this);
  Reposition(start,delta,dpi.DpiScaleX,dpi.DpiScaleY);
 }
 internal void Reposition(Point start,Vector delta,double dx,double dy){
  Left=Math.Clamp(start.X+delta.X/dx,SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-Width);
  Top=Math.Clamp(start.Y+delta.Y/dy,SystemParameters.VirtualScreenTop,SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-Height);
 }
 static readonly Geometry pause=Geometry.Parse("M0 0 H4 V13 H0 Z M7 0 H11 V13 H7 Z");
 static readonly Geometry play=Geometry.Parse("M1 0 L12 7 L1 14 Z");
 public Hud(){
  InitializeComponent();SourceInitialized+=(_,_)=>StyleWindow();
  Face.MouseLeftButtonDown+=DragStart;Face.MouseMove+=DragUpdate;Face.Cursor=System.Windows.Input.Cursors.SizeAll;
  Face.MouseLeftButtonUp+=(_,_)=>{if(Face.IsMouseCaptured)Face.ReleaseMouseCapture();};
  Face.LostMouseCapture+=(_,_)=>{drag=null;Moved?.Invoke();};
  Face.MouseRightButtonUp+=(_,_)=>Controls(!Expanded);
  Back.Click+=(_,_)=>Command?.Invoke(0);Forward.Click+=(_,_)=>Command?.Invoke(1);Toggle.Click+=(_,_)=>Command?.Invoke(2);
  Louder.Click+=(_,_)=>Command?.Invoke(3);Lower.Click+=(_,_)=>Command?.Invoke(4);
  Full.Click+=(_,_)=>Command?.Invoke(9);Lock.Click+=(_,_)=>Command?.Invoke(11);
 }
 void StyleWindow(){
  var h=new WindowInteropHelper(this).Handle;if(h==IntPtr.Zero)return;
  var style=GetWindowLong(h,-20)|0x08000000|0x80;
  SetWindowLong(h,-20,Locked?(style|0x20):(style & ~0x20));
 }
 public void Controls(bool on){
  if(on&&Locked)Command?.Invoke(11);
  Expanded=on;Height=on?133:90;Buttons.Visibility=on?Visibility.Visible:Visibility.Collapsed;
  if(!double.IsNaN(Top)&&Top+Height>SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight)
    Top=SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-Height;
 }
 public void SetLock(bool locked){
  if(locked)Controls(false);
  Locked=locked;IsHitTestVisible=!locked;StyleWindow();
 }
 public void Place(int loc){
  var w=SystemParameters.PrimaryScreenWidth;var h=SystemParameters.PrimaryScreenHeight;
  Left=loc==2?26:(w-Width)/2; Top=loc==0?h-Height-76:32;
 }
 public void Draw(string label,string line,string time,double fraction=0,bool running=true){
  Tagline.Text=label;Stamp.Text=time;
  if(Words.Text!=line){
   Words.Text=line;
   Words.FontSize=20;Words.Measure(new Size(double.PositiveInfinity,40));
   if(Words.DesiredSize.Width>344)Words.FontSize=Math.Max(14,Math.Floor(20*344/Words.DesiredSize.Width));
  }
  Fill.Width=Math.Clamp(fraction,0,1)*346;
  Wave.Opacity=running?1:.5;
  PlaybackIcon.Data=running?pause:play;
 }
 public void Raise(){
  if(IsVisible)SetWindowPos(new WindowInteropHelper(this).Handle,new IntPtr(-1),0,0,0,0,0x0013);
 }
}
