Add-Type -TypeDefinition @'
using System;using System.Collections.Generic;using System.Diagnostics;using System.Runtime.InteropServices;using System.Threading;
public static class P {
 [DllImport("powrprof")] static extern uint PowerGetActiveScheme(IntPtr r,out IntPtr g);
 [DllImport("powrprof")] static extern uint PowerGetEffectiveOverlayScheme(out Guid g);
 [DllImport("powrprof")] static extern uint PowerReadACValueIndex(IntPtr r,ref Guid s,ref Guid sub,ref Guid k,out uint v);
 [DllImport("powrprof")] static extern uint PowerReadDCValueIndex(IntPtr r,ref Guid s,ref Guid sub,ref Guid k,out uint v);
 [DllImport("powrprof")] static extern uint PowerWriteACValueIndex(IntPtr r,ref Guid s,ref Guid sub,ref Guid k,uint v);
 [DllImport("powrprof")] static extern uint PowerSetActiveScheme(IntPtr r,ref Guid s);
 [DllImport("powrprof")] static extern uint PowerSettingAccessCheck(int f,ref Guid k);
 [DllImport("powrprof")] static extern uint PowerSettingRegisterNotification(ref Guid k,uint f,ref Sub r,out IntPtr h);
 [DllImport("powrprof")] static extern uint PowerSettingUnregisterNotification(IntPtr h);
 [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr p);
 [DllImport("kernel32",SetLastError=true)] static extern bool GetSystemCpuSetInformation(IntPtr b,uint l,out uint r,IntPtr p,uint f);
 [DllImport("winmm")] static extern uint timeBeginPeriod(uint p);
 delegate uint CB(IntPtr c,uint t,IntPtr s);
 [StructLayout(LayoutKind.Sequential)] struct Sub{public CB cb;public IntPtr ctx;}
 static Guid sub=new Guid("54533251-82be-4824-96c1-47b60b740d00");
 public static Guid K0=new Guid("0cc5b647-c1df-4637-891a-dec35c318583"),K1=new Guid("0cc5b647-c1df-4637-891a-dec35c318584");
 static void Ck(uint e,string w){if(e!=0)throw new Exception(w+" err "+e);}
 public static Guid Scheme(){IntPtr p;Ck(PowerGetActiveScheme(IntPtr.Zero,out p),"scheme");var g=(Guid)Marshal.PtrToStructure(p,typeof(Guid));LocalFree(p);return g;}
 public static Guid Overlay(){Guid g;Ck(PowerGetEffectiveOverlayScheme(out g),"overlay");return g;}
 public static uint AC(Guid s,Guid k){uint v;Ck(PowerReadACValueIndex(IntPtr.Zero,ref s,ref sub,ref k,out v),"readac");return v;}
 public static uint DC(Guid s,Guid k){uint v;Ck(PowerReadDCValueIndex(IntPtr.Zero,ref s,ref sub,ref k,out v),"readdc");return v;}
 public static uint AccessAC(Guid k){return PowerSettingAccessCheck(0,ref k);}
 public static void Write(Guid s,uint a,uint b){Ck(PowerWriteACValueIndex(IntPtr.Zero,ref s,ref sub,ref K0,a),"w0");Ck(PowerWriteACValueIndex(IntPtr.Zero,ref s,ref sub,ref K1,b),"w1");Ck(PowerSetActiveScheme(IntPtr.Zero,ref s),"activate");}
 public static string Eff(Guid k){string res="n/a";var ev=new ManualResetEvent(false);CB cb=(c,t,p)=>{if(p!=IntPtr.Zero){int len=Marshal.ReadInt32(p,16);res=len>=4?((uint)Marshal.ReadInt32(p,20)).ToString():"len"+len;}ev.Set();return 0;};
  var s=new Sub{cb=cb};IntPtr h;uint e=PowerSettingRegisterNotification(ref k,2,ref s,out h);if(e!=0)return "err"+e;ev.WaitOne(1000);PowerSettingUnregisterNotification(h);GC.KeepAlive(cb);return res;}
 static byte[] Info(){uint n;GetSystemCpuSetInformation(IntPtr.Zero,0,out n,IntPtr.Zero,0);var b=Marshal.AllocHGlobal((int)n);try{if(!GetSystemCpuSetInformation(b,n,out n,IntPtr.Zero,0))throw new Exception("cpuset");var a=new byte[n];Marshal.Copy(b,a,0,(int)n);return a;}finally{Marshal.FreeHGlobal(b);}}
 public static string Classes(){var a=Info();var l=new List<string>();for(int o=0;o<a.Length;o+=BitConverter.ToInt32(a,o))l.Add("cpu"+a[o+14]+":class"+a[o+18]);return string.Join(" ",l.ToArray());}
 static volatile int e0=-1,e1=-1;static readonly Stopwatch clk=Stopwatch.StartNew();static long chg;static CB c0,c1;static IntPtr h0,h1;
 public static void Track(){c0=(c,t,p)=>{e0=Marshal.ReadInt32(p,20);Interlocked.Exchange(ref chg,clk.ElapsedMilliseconds);return 0;};c1=(c,t,p)=>{e1=Marshal.ReadInt32(p,20);Interlocked.Exchange(ref chg,clk.ElapsedMilliseconds);return 0;};
  var a=new Sub{cb=c0};var b=new Sub{cb=c1};Ck(PowerSettingRegisterNotification(ref K0,2,ref a,out h0),"n0");Ck(PowerSettingRegisterNotification(ref K1,2,ref b,out h1),"n1");Thread.Sleep(300);}
 public static void Untrack(){PowerSettingUnregisterNotification(h0);PowerSettingUnregisterNotification(h1);}
 public static string Held(Guid s,uint v0,uint v1,int ms,int busy){timeBeginPeriod(1);bool stop=false;var ts=new List<Thread>();for(int i=0;i<busy;i++){var t=new Thread(()=>{var w=new Stopwatch();while(!Volatile.Read(ref stop)){w.Restart();while(w.ElapsedMilliseconds<5){}Thread.Sleep(15);}});t.IsBackground=true;t.Start();ts.Add(t);}
  var c=new int[8];int n=0,skip=0,rew=0;var seen=new SortedDictionary<int,int>();try{Thread.Sleep(1000);long end=clk.ElapsedMilliseconds+ms;while(clk.ElapsedMilliseconds<end){
   if(e0!=v0||e1!=v1){int x=e0;seen[x]=(seen.ContainsKey(x)?seen[x]:0)+1;Write(s,v0,v1);rew++;skip++;Thread.Sleep(50);continue;}
   if(clk.ElapsedMilliseconds-Interlocked.Read(ref chg)<500){skip++;Thread.Sleep(25);continue;}
   var a=Info();if(e0!=v0||e1!=v1)continue;for(int o=0;o<a.Length;o+=BitConverter.ToInt32(a,o))if((a[o+19]&1)!=0)c[a[o+14]]++;n++;Thread.Sleep(25);}}finally{Volatile.Write(ref stop,true);foreach(var t in ts)t.Join();}
  var r=new string[8];for(int i=0;i<8;i++)r[i]=n==0?"-":(100.0*c[i]/n).ToString("0");var q="";foreach(var k in seen)q+=k.Key+"x"+k.Value+" ";
  return "P: "+string.Join(" ",r,0,4)+" | E: "+string.Join(" ",r,4,4)+"  n="+n+" scartati="+skip+" riscritture="+rew+" trovato["+q.Trim()+"]";}
 // percent of samples parked per cpu; busy = threads each running 5ms of every 20ms
 public static double[] Sample(int ms,int every,int busy){timeBeginPeriod(1);bool stop=false;var ts=new List<Thread>();for(int i=0;i<busy;i++){var t=new Thread(()=>{var w=new Stopwatch();while(!Volatile.Read(ref stop)){w.Restart();while(w.ElapsedMilliseconds<5){}Thread.Sleep(15);}});t.IsBackground=true;t.Start();ts.Add(t);}
  if(busy>0)Thread.Sleep(2000);var c=new double[64];int n=0,max=0;var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){var a=Info();for(int o=0;o<a.Length;o+=BitConverter.ToInt32(a,o)){int i=a[o+14];if(i>max)max=i;if((a[o+19]&1)!=0)c[i]++;}n++;Thread.Sleep(every);}
  Volatile.Write(ref stop,true);foreach(var t in ts)t.Join();var r=new double[max+1];for(int i=0;i<=max;i++)r[i]=Math.Round(100*c[i]/n,1);return r;}
}
'@
function Show-State($s){ "overlay=$([P]::Overlay()) AC0=$([P]::AC($s,[P]::K0)) AC1=$([P]::AC($s,[P]::K1)) DC0=$([P]::DC($s,[P]::K0)) DC1=$([P]::DC($s,[P]::K1)) eff0=$([P]::Eff([P]::K0)) eff1=$([P]::Eff([P]::K1))" }
