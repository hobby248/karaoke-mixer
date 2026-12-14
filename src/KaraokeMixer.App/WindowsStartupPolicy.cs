using System.Runtime.InteropServices;

namespace KaraokeMixer.App;

internal readonly record struct WindowsVersionInfo(uint Major, uint Minor, uint Build, byte ProductType)
{
    public override string ToString() => $"{Major}.{Minor}.{Build}";
}

internal static class WindowsStartupPolicy
{
    // Windows 11 also reports NT version 10.0. Do not rely on Major alone or
    // the registry ProductName, which can retain the Windows 10 display name.
    internal static bool ShouldWarn(WindowsVersionInfo version) =>
        version.ProductType == 1 && version.Major == 10 && version.Minor == 0 &&
        version.Build >= 10240 && version.Build < 22000;

    // Recovery and verification run unattended. Advisory compatibility notices
    // must not interrupt them or cause a supported update to be rolled back.
    internal static bool IsMaintenance(string[] args) => args.Length == 4 &&
        args[0] is "--apply-update" or "--recover-update" or "--update-smoke";

    internal static bool IsVerification(string[] args) => args.Length == 2 && args[0] == "--update-verify";

    internal static bool ShouldCheckCompatibility(string[] args) => !IsMaintenance(args) && !IsVerification(args);

    internal static WindowsVersionInfo Detect()
    {
        var info = new NativeVersion { Size = (uint)Marshal.SizeOf<NativeVersion>(), ServicePack = "" };
        if (RtlGetVersion(ref info) != 0) throw new InvalidOperationException("無法確認 Windows 版本，請聯絡作者。");
        return new(info.Major, info.Minor, info.Build, info.ProductType);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeVersion
    {
        public uint Size, Major, Minor, Build, Platform;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        public ushort ServicePackMajor, ServicePackMinor, SuiteMask;
        public byte ProductType, Reserved;
    }

    [DllImport("ntdll.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RtlGetVersion(ref NativeVersion version);
}
