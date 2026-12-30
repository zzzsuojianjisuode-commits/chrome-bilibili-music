using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace Road;

internal sealed record LinkReply(string state,string? key=null,double pos=0,double total=0,bool playing=false,bool muted=false,string? reason=null){
 public string StartupHint=>state switch{
  "timeout" or "error"=>"Chrome 扩展响应超时",
  "empty" or "changed"=>"正在定位 MV 标签页",
  "ready" when playing=>"正在确认播放进度",
  "ready"=>"正在启动播放",
  _=>reason switch{
   "slow"=>"MV 标签页响应较慢",
   "frozen"=>"MV 标签页已冻结",
   "background"=>"等待后台播放器启动",
   "waking"=>"正在唤醒 MV 标签页",
   _=>"正在加载播放器"
  }
 };
 public Song? Track=>Radio.Library.FirstOrDefault(t=>t.Key==key);
 public RadioState? Playback=>state=="ready" && Track is Song t && total>0 && total<7200 && Math.Abs(t.Seconds-total)<=4
  ?new RadioState(t,Math.Clamp(pos,0,total),total,playing):null;
}
internal static class ChromeLink{
 internal static async Task<LinkReply?> Send(string cmd,Song? target=null){
  using var deadline=new CancellationTokenSource(cmd=="state"?950:3500);
  var token=deadline.Token;
  bool sent=false;
  try{
   using var pipe=new NamedPipeClientStream(".","RoadRadio.Chrome.V1",PipeDirection.InOut,
      PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,System.Security.Principal.TokenImpersonationLevel.Identification);
   await pipe.ConnectAsync(90,token).ConfigureAwait(false);
   var data=JsonSerializer.SerializeToUtf8Bytes(new {cmd,key=target?.Key});
   await pipe.WriteAsync(BitConverter.GetBytes(data.Length),token).ConfigureAwait(false);
   sent=true;
   await pipe.WriteAsync(data,token).ConfigureAwait(false);
   var header=new byte[4];await pipe.ReadExactlyAsync(header,token).ConfigureAwait(false);
   var size=BitConverter.ToInt32(header);
   if(size<2||size>8192)return new("error");
   byte[] bytes=new byte[size];await pipe.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
   return JsonSerializer.Deserialize<LinkReply>(bytes);
  }catch(Exception){return sent?new("timeout"):null;}
 }
}
