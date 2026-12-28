from pathlib import Path
from shutil import copyfile
import json, subprocess, tempfile
src=Path(__file__).resolve().parents[1]/"src"
root=src.parent/"obj"/"simulation"
root.mkdir(exist_ok=True,parents=True)
for p in ["RoadRadio.csproj","Main.xaml","Hud.xaml","Hud.cs","Radio.cs","Pad.cs","Program.cs","ChromeTabs.cs","ChromeLink.cs"]:
 s=(src/p).read_text(encoding="utf-8-sig")
 if p=="Pad.cs":
  s=s[:s.index(' [DllImport("xinput')] + ''' static uint XInputGetState(uint index,out State state){
   state=new State{Buttons=(ushort)Sim.Session.Buttons}; return index==0?0u:1167u;
  }
 '''+s[s.index(" [StructLayout"):]
 if p=="Radio.cs":
  s=s.replace("Windows.Media.Control","Sim")
  s=s[:s.index(' public static string BrowserTitle')]+' public static string BrowserTitle()=>"";\n'+s[s.index(' // Keep slow'):]
 if p=="ChromeTabs.cs":
  s=s[:s.index(" public void Scan()")] + ''' public void Scan(){
   System.Threading.Thread.Sleep(Sim.Session.ScanDelay);
   var t=Sim.Session.Now;matching.Add(new(IntPtr.Zero,null!,t,t.Bv,true));
   windows=tabs=selectedItems=editable=recognized=1;currentKnown=true;
 }
 '''+s[s.index(' static string ChromePath'):]
  s=s[:s.index('  Scan();\n  if(Environment.TickCount64>until')]+'  throw new Exception("No navigation in offline test");\n }\n'+s[s.index(' public Song? SingleMatch'):]
 if p=="ChromeLink.cs":
  s=s[:s.index("internal static class ChromeLink")] + """
internal static class ChromeLink {
 internal static Func<string,Song?,LinkReply?> Mock=(_,_)=>null;
 internal static Task<LinkReply?> Send(string cmd,Song? target=null)=>Task.FromResult(Mock(cmd,target));
}
"""
 if p=="Program.cs":
  s=s.replace('await w.Test();','await w.Simulation();').replace('Local\\\\RoadRadio','Local\\\\SimOnlyRoadRadio')
 (root/p).write_text(s,encoding='utf8')
copyfile(Path(__file__).with_name('test-fixture.txt'),root/'Fixture.cs')
copyfile(src/'cover.png',root/'cover.png')

# No browser navigation, online data, real controller or playback required.
with tempfile.TemporaryDirectory(dir=root.parent) as directory:
 out=Path(directory)
 subprocess.run(['dotnet','build',str(root/'RoadRadio.csproj'),'-c','Release','-o',str(out)],check=True)
 tracks=[]
 for bv,artist,size in [('BV1U14y1K7hy','王力宏',132),('BV1fx411N7bU','周杰伦',200)]:
  for page in range(1,size+1):
   key=f'{bv}_P{page:03d}'
   duration=240 if page in (14,15) else 240+page%19
   tracks.append(dict(Bv=bv,Page=page,Key=key,Name=key,Part=key,Artist=artist,Seconds=duration))
 # Keep the ordinary P65/P66 transition distinct from the equal-length test.
 tracks[196]['Seconds']=252
 tracks[197]['Seconds']=249
 (out/'tracks.json').write_text(json.dumps(tracks),encoding='utf8')
 subprocess.run([str(out/'RoadRadio.exe'),'--test'],cwd=out,timeout=60,check=True)
 result=(out/'sim-result.txt').read_text(encoding='utf-8-sig')
 print(result)
 if result.count('PASS ')!=27 or 'FAIL ' in result:
  raise SystemExit('Offline integration check failed')
