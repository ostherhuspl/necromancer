using System.Runtime.InteropServices;
internal sealed class Counters:IDisposable {
 [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhOpenQuery(string? source,IntPtr user,out IntPtr query);
 [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query,string path,IntPtr user,out IntPtr counter);
 [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
 [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
 [StructLayout(LayoutKind.Sequential)] struct Value {public uint Status;public double Number;}
 [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter,uint format,IntPtr type,out Value value);
 [StructLayout(LayoutKind.Sequential)] struct Item {public IntPtr Name;public Value Data;}
 [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr counter,uint format,ref uint bytes,ref uint count,IntPtr buffer);
 IntPtr query,gpu,disk; bool primed;
 public void Reset(){Dispose();if(PdhOpenQuery(null,IntPtr.Zero,out query)!=0){query=IntPtr.Zero;return;}if(PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out gpu)!=0)gpu=IntPtr.Zero;if(PdhAddEnglishCounter(query,@"\PhysicalDisk(_Total)\% Idle Time",IntPtr.Zero,out disk)!=0)disk=IntPtr.Zero;primed=PdhCollectQueryData(query)==0;}
 public (double? gpu,double? disk) Read(){if(query==IntPtr.Zero||PdhCollectQueryData(query)!=0)return(null,null);if(!primed){primed=true;return(null,null);}double? d=null;if(disk!=IntPtr.Zero&&PdhGetFormattedCounterValue(disk,0x200,IntPtr.Zero,out var v)==0&&v.Status<=1&&double.IsFinite(v.Number))d=Math.Clamp(100-v.Number,0,100);return(MaxEngine(),d);}
 double? MaxEngine(){if(gpu==IntPtr.Zero)return null;uint bytes=0,count=0;PdhGetFormattedCounterArray(gpu,0x200,ref bytes,ref count,IntPtr.Zero);if(bytes==0||bytes>16*1024*1024)return null;IntPtr buffer=Marshal.AllocHGlobal((int)bytes);try{if(PdhGetFormattedCounterArray(gpu,0x200,ref bytes,ref count,buffer)!=0)return null;int size=Marshal.SizeOf<Item>();var sums=new Dictionary<string,double>();for(int i=0;i<count&&i<(long)bytes/size;i++){var item=Marshal.PtrToStructure<Item>(IntPtr.Add(buffer,i*size));if(item.Data.Status>1||!double.IsFinite(item.Data.Number))continue;string name=Marshal.PtrToStringUni(item.Name)??"";int luid=name.IndexOf("luid_",StringComparison.Ordinal);if(luid<0)continue;string key=name[luid..];sums[key]=sums.GetValueOrDefault(key)+Math.Max(0,item.Data.Number);}return sums.Count==0?null:Math.Clamp(sums.Values.Max(),0,100);}finally{Marshal.FreeHGlobal(buffer);}}
 public void Dispose(){if(query!=IntPtr.Zero)PdhCloseQuery(query);query=gpu=disk=IntPtr.Zero;primed=false;}
}