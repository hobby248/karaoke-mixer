using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using KaraokeMixer.Diagnostics;

namespace KaraokeMixer.App;

/// <summary>
/// Narrow, on-demand diagnostic collection. Calling code must obtain the appropriate consent.
/// No static initialization collects data, and this class has no transport or persistence.
/// </summary>
public static class EnvironmentCollector
{
    private static readonly TimeSpan CollectionBudget=TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RuntimeBudget=TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CpuSample=TimeSpan.FromMilliseconds(250);
    private const int MaxNativeTopologyBytes=1024*1024;

    public static async Task<EnvironmentProfile> CollectAsync(string appVersion,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var fallback=UnknownProfile(appVersion);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(CollectionBudget);
        // Registry and WebView2's installed-version query never run on the audio/UI thread.
        var work=Task.Run(()=>Collect(fallback,deadline.Token),deadline.Token);
        try{return await work.WaitAsync(CollectionBudget,token).ConfigureAwait(false);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return fallback;}
        catch(TimeoutException){deadline.Cancel();return fallback;}
        catch(Exception) when(!token.IsCancellationRequested){return fallback;}
    }

    public static async Task<DiagnosticSnapshot> CaptureRuntimeAsync(EnvironmentProfile profile,AudioDiagnosticSnapshot? audio,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(profile);token.ThrowIfCancellationRequested();
        // Detach the counter snapshot from a caller-owned error-code array. No audio data is read.
        var audioCopy=audio is null?null:audio with{RecentErrorCodes=audio.RecentErrorCodes?.ToArray()??[]};
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(RuntimeBudget);
        var work=Task.Run(()=>SampleRuntimeAsync(profile,audioCopy,deadline.Token),deadline.Token);
        try{return await work.WaitAsync(RuntimeBudget,token).ConfigureAwait(false);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return Snapshot(profile,audioCopy,null,null,null);}
        catch(TimeoutException){deadline.Cancel();return Snapshot(profile,audioCopy,null,null,null);}
        catch(Exception) when(!token.IsCancellationRequested){return Snapshot(profile,audioCopy,null,null,null);}
    }

    private static EnvironmentProfile UnknownProfile(string version)=>new(1,"unknown","unknown","unknown",
        ArchitectureName(RuntimeInformation.OSArchitecture),ArchitectureName(RuntimeInformation.ProcessArchitecture),
        null,null,Math.Max(1,Environment.ProcessorCount),null,null,VersionText(version)??"unknown");

    private static EnvironmentProfile Collect(EnvironmentProfile profile,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string osName="unknown",osVersion="unknown",osBuild="unknown";
        if(OperatingSystem.IsWindows())
        {
            try
            {
                var version=WindowsStartupPolicy.Detect();
                osVersion=version.ToString();osBuild=version.Build.ToString(CultureInfo.InvariantCulture);
                osName=version.ProductType!=1?"WindowsServer":version.Major==10&&version.Build>=22000?"Windows11":version.Major==10?"Windows10":"Windows";
                uint? revision=ReadBuildRevision(version.Build);
                if(revision is {} ubr)osBuild+="."+ubr.ToString(CultureInfo.InvariantCulture);
            }
            catch(Exception){/* Unknown means unknown; never place native errors in the report. */}
        }
        token.ThrowIfCancellationRequested();
        string? cpu=ReadCpuModel();
        token.ThrowIfCancellationRequested();
        int logical=LogicalProcessorCount();int? physical=PhysicalCoreCount(logical,token);
        token.ThrowIfCancellationRequested();
        var memory=ReadMemory();
        token.ThrowIfCancellationRequested();
        string? webView=ReadWebViewVersion();
        token.ThrowIfCancellationRequested();
        return profile with{OsName=osName,OsVersion=osVersion,OsBuild=osBuild,OsRelease=ReadRelease(),CpuModel=cpu,PhysicalCores=physical,
            LogicalProcessors=logical,TotalMemoryBytes=memory.Total,WebView2Version=webView};
    }

    private static uint? ReadBuildRevision(uint nativeBuild)
    {
        try
        {
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var current=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion",false);
            // Do not combine a registry revision with an unrelated native build.
            if(current?.GetValue("CurrentBuildNumber") is not string build||!uint.TryParse(build,NumberStyles.None,CultureInfo.InvariantCulture,out uint registered)||registered!=nativeBuild)return null;
            return current.GetValue("UBR") is int revision&&revision>=0?(uint)revision:null;
        }
        catch(Exception){return null;}
    }
    private static string? ReadRelease()
    {
        try
        {
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var current=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion",false);
            string? value=current?.GetValue("DisplayVersion") as string;
            return value is {Length:>0 and <=32}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or ' ')?value:null;
        }
        catch{return null;}
    }

    private static string? ReadCpuModel()
    {
        if(!OperatingSystem.IsWindows())return null;
        try
        {
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var cpu=machine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0",false);
            return HardwareText(cpu?.GetValue("ProcessorNameString") as string);
        }
        catch(Exception){return null;}
    }

    private static int LogicalProcessorCount()
    {
        if(OperatingSystem.IsWindows())
        {
            try{uint count=GetActiveProcessorCount(ushort.MaxValue);if(count is >0 and <=65536)return (int)count;}
            catch(Exception){}
        }
        return Math.Max(1,Environment.ProcessorCount);
    }

    private static int? PhysicalCoreCount(int logical,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows())return null;
        nint buffer=0;
        try
        {
            uint length=0;
            if(GetLogicalProcessorInformationEx(0,0,ref length)||Marshal.GetLastWin32Error()!=122||length<8||length>MaxNativeTopologyBytes)return null;
            buffer=Marshal.AllocHGlobal((int)length);uint capacity=length;
            if(!GetLogicalProcessorInformationEx(0,buffer,ref length)||length>capacity)return null;
            uint offset=0;int cores=0;
            while(offset<length)
            {
                token.ThrowIfCancellationRequested();
                if(length-offset<8)return null;
                var entry=IntPtr.Add(buffer,(int)offset);
                uint relationship=unchecked((uint)Marshal.ReadInt32(entry));
                uint size=unchecked((uint)Marshal.ReadInt32(entry,4));
                if(size<8||size>length-offset)return null;
                // Relationship == RelationProcessorCore: one variable-size record per physical core.
                if(relationship!=0)return null;
                cores++;if(cores>logical)return null;offset+=size;
            }
            return offset==length&&cores>0?cores:null;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){return null;}
        finally{if(buffer!=0)Marshal.FreeHGlobal(buffer);}
    }

    private static (long? Total,long? Available) ReadMemory()
    {
        if(!OperatingSystem.IsWindows())return (null,null);
        try
        {
            var info=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};
            if(!GlobalMemoryStatusEx(ref info)||info.TotalPhysical==0||info.TotalPhysical>long.MaxValue||info.AvailablePhysical>info.TotalPhysical)return (null,null);
            return ((long)info.TotalPhysical,(long)info.AvailablePhysical);
        }
        catch(Exception){return (null,null);}
    }

    private static string? ReadWebViewVersion()
    {
        if(!OperatingSystem.IsWindows())return null;
        try
        {
            // Static installed-runtime query only; does not create an environment/controller/browser.
            string value=CoreWebView2Environment.GetAvailableBrowserVersionString();
            return NormalizeWebViewVersion(value);
        }
        catch(Exception){return null;}
    }

    private static string? NormalizeWebViewVersion(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>240||value.Any(x=>!(char.IsAsciiLetterOrDigit(x)||x is '.' or ' ' or '-')))return null;
        // Installed Beta/Dev/Canary runtime queries append a channel name.
        string numeric=value.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries)[0];
        return Version.TryParse(numeric,out _) ? numeric : null;
    }

    private static async Task<DiagnosticSnapshot> SampleRuntimeAsync(EnvironmentProfile profile,AudioDiagnosticSnapshot? audio,CancellationToken token)
    {
        long? workingSet=null;double? cpuPercent=null;TimeSpan? before=null;Process? process=null;
        try{process=Process.GetCurrentProcess();before=process.TotalProcessorTime;}
        catch(Exception){}
        long started=Stopwatch.GetTimestamp();
        try
        {
            await Task.Delay(CpuSample,token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            if(process!=null)
            {
                try
                {
                    process.Refresh();long bytes=process.WorkingSet64;if(bytes>=0)workingSet=bytes;
                    var after=process.TotalProcessorTime;double elapsed=Stopwatch.GetElapsedTime(started).TotalSeconds;
                    if(before is {} initial&&elapsed>0&&after>=initial)
                    {
                        int logical=Math.Max(1,profile.LogicalProcessors);
                        double measured=(after-initial).TotalSeconds/elapsed/logical*100;
                        if(double.IsFinite(measured))cpuPercent=Math.Round(Math.Clamp(measured,0,100),2);
                    }
                }
                catch(Exception){}
            }
            token.ThrowIfCancellationRequested();var memory=ReadMemory();
            return Snapshot(profile,audio,memory.Available,workingSet,cpuPercent);
        }
        finally{process?.Dispose();}
    }

    private static DiagnosticSnapshot Snapshot(EnvironmentProfile profile,AudioDiagnosticSnapshot? audio,long? available,long? workingSet,double? cpu)=>
        new(1,profile,DateTimeOffset.UtcNow,available,workingSet,cpu,audio,"unknown","unknown","unknown","");

    private static string ArchitectureName(Architecture value)=>value switch
    {Architecture.X64=>"X64",Architecture.X86=>"X86",Architecture.Arm64=>"Arm64",Architecture.Arm=>"Arm",_=>"Unknown"};
    private static string? VersionText(string? value)=>value is {Length:>0 and <=48}&&Version.TryParse(value,out var version)?version.ToString():null;
    private static string? HardwareText(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>1024||value.Contains('/')||value.Contains('\\')||value.Contains(':')||value.Any(char.IsControl))return null;
        value=string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        return value.Length==0?null:value[..Math.Min(value.Length,240)];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length,MemoryLoad;
        public ulong TotalPhysical,AvailablePhysical,TotalPageFile,AvailablePageFile,TotalVirtual,AvailableVirtual,AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(uint relationship,nint buffer,ref uint returnedLength);
}
