// Stand-in game: a window plus 4 busy threads; appends how many samples each CPU got, once per second.
using System;using System.IO;using System.Runtime.InteropServices;using System.Threading;using System.Windows.Forms;
class G{[DllImport("kernel32")]static extern int GetCurrentProcessorNumber();
[DllImport("user32")]static extern IntPtr GetForegroundWindow();[DllImport("user32")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);[DllImport("user32")]static extern bool AttachThreadInput(uint a,uint b,bool f);[DllImport("user32")]static extern bool SetForegroundWindow(IntPtr h);[DllImport("kernel32")]static extern uint GetCurrentThreadId();
static void Front(Form f){uint p;var t=GetWindowThreadProcessId(GetForegroundWindow(),out p);var me=GetCurrentThreadId();AttachThreadInput(me,t,true);SetForegroundWindow(f.Handle);f.Activate();AttachThreadInput(me,t,false);}
[STAThread]static void Main(string[] a){var c=new int[64];var log=a[0];
for(int i=0;i<4;i++){var t=new Thread(()=>{while(true){for(int k=0;k<20000;k++)Math.Sqrt(k);Interlocked.Increment(ref c[GetCurrentProcessorNumber()]);}});t.IsBackground=true;t.Start();}
var w=new Thread(()=>{while(true){Thread.Sleep(1000);var s=new string[Environment.ProcessorCount];for(int i=0;i<s.Length;i++)s[i]=Interlocked.Exchange(ref c[i],0).ToString();File.AppendAllText(log,DateTime.Now.ToString("HH:mm:ss")+" "+string.Join(" ",s)+"\r\n");}});w.IsBackground=true;w.Start();
var f=new Form{Text="FakeGame",Width=500,Height=300};f.Shown+=(s,e)=>Front(f);
// "<log>.back" present: play Alt+Tab away; otherwise stay in front.
var tm=new System.Windows.Forms.Timer{Interval=500};bool back=false;tm.Tick+=(s,e)=>{var b=File.Exists(log+".back");if(b!=back){back=b;f.WindowState=b?FormWindowState.Minimized:FormWindowState.Normal;if(!b)Front(f);}};tm.Start();Application.Run(f);}}
