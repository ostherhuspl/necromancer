using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing;
using System.Windows.Forms;

internal static class Program {
 [STAThread] static void Main(){ApplicationConfiguration.Initialize();Application.Run(new MonitorForm());}
}
internal sealed class MonitorForm : Form {
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
 [StructLayout(LayoutKind.Sequential)] struct MemoryStatus {public uint Length,Load;public ulong Total,Available,PageTotal,PageAvailable,VirtualTotal,VirtualAvailable,Extended;}
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);
 readonly Label status=new(){AutoSize=true,Text="Ready",ForeColor=Color.Gainsboro};
 readonly Label metrics=new(){AutoSize=true,Font=new Font("Segoe UI",22),ForeColor=Color.FromArgb(190,165,255)};
 readonly Button start=new(){Text="Start monitoring",AutoSize=true},stop=new(){Text="Stop and save",AutoSize=true,Enabled=false},analyze=new(){Text="Open web analyzer",AutoSize=true};
 readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
 readonly Stopwatch clock=new(); StreamWriter? writer; string? path; long pi,pk,pu; int count; double previous;
 public MonitorForm(){
 Text="NECROMANCER | Desktop preview";Size=new Size(650,330);MinimumSize=new Size(520,300);BackColor=Color.FromArgb(18,20,28);ForeColor=Color.White;Font=new Font("Segoe UI",11);
 var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(24),AutoScroll=true};
 panel.Controls.Add(new Label{Text="NECROMANCER",AutoSize=true,Font=new Font("Segoe UI",24,FontStyle.Bold),ForeColor=Color.FromArgb(190,165,255)});
 panel.Controls.Add(new Label{Text="Local telemetry | CPU and physical memory",AutoSize=true});panel.Controls.Add(metrics);panel.Controls.Add(status);
 var buttons=new FlowLayoutPanel{AutoSize=true};foreach(var b in new[]{start,stop,analyze}){b.BackColor=Color.FromArgb(48,42,66);b.ForeColor=Color.White;b.FlatStyle=FlatStyle.Flat;buttons.Controls.Add(b);}panel.Controls.Add(buttons);Controls.Add(panel);
 start.Click+=(_,_)=>BeginCapture();stop.Click+=(_,_)=>EndCapture();analyze.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("https://ostherhuspl.github.io/necromancer/"){UseShellExecute=true});}catch(Exception ex){status.Text=ex.Message;}};
 timer.Tick+=(_,_)=>Sample();FormClosing+=(_,_)=>EndCapture();metrics.Text="CPU -- %   RAM -- %";
 }
 void BeginCapture(){using var dialog=new SaveFileDialog{Filter="CSV capture|*.csv",FileName="Necromancer-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv",OverwritePrompt=true};if(dialog.ShowDialog()!=DialogResult.OK)return;
 try{if(!GetSystemTimes(out pi,out pk,out pu))throw new InvalidOperationException("CPU counter unavailable.");path=dialog.FileName;writer=new StreamWriter(path,false,new UTF8Encoding(false)){AutoFlush=true};writer.WriteLine("Timestamp,Elapsed seconds,Sample interval seconds,CPU utilization,Physical Memory Load");count=0;previous=0;clock.Restart();start.Enabled=false;stop.Enabled=true;status.Text="Recording locally...";timer.Start();}catch(Exception ex){EndCapture();status.Text=ex.Message;}}
 void Sample(){try{if(!GetSystemTimes(out long i,out long k,out long u))throw new InvalidOperationException("CPU counter unavailable.");long total=k-pk+u-pu;double cpu=total>0?Math.Clamp(100.0*(total-(i-pi))/total,0,100):double.NaN;pi=i;pk=k;pu=u;var m=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};if(!GlobalMemoryStatusEx(ref m)||m.Total==0)throw new InvalidOperationException("Memory counter unavailable.");double ram=100.0*(m.Total-m.Available)/m.Total;double elapsed=clock.Elapsed.TotalSeconds;string c=double.IsFinite(cpu)?cpu.ToString("F2",CultureInfo.InvariantCulture):"";writer!.WriteLine(FormattableString.Invariant($"{DateTimeOffset.Now:o},{elapsed:F3},{elapsed-previous:F3},{c},{ram:F2}"));previous=elapsed;count++;metrics.Text=$"CPU {cpu:F1}%   RAM {ram:F1}%";status.Text=$"Recording | {count} samples | {elapsed:F1} seconds";}catch(Exception ex){EndCapture();status.Text=ex.Message;}}
 void EndCapture(){timer.Stop();clock.Stop();if(writer!=null){try{writer.Dispose();status.Text=$"Saved {count} samples: {path}";}catch(Exception ex){status.Text=ex.Message;}finally{writer=null;}}start.Enabled=true;stop.Enabled=false;}
}