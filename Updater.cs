using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Mousey;

/// <summary>从 GitHub 最新 release 更新自己。只认和当前程序同一张证书签的文件。</summary>
static class Updater
{
    public record Update(Version Version, string Url);

    const string Releases = "https://github.com/SodaSolas/mousey/releases";
    static readonly string Exe = Environment.ProcessPath!;
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5), DefaultRequestHeaders = { { "User-Agent", "Mousey" } } };

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version!;

    // 发布脚本把自己的文件名编进来（带不带运行时是两个文件）；平时编译的没有，也就不更新
    static readonly string? asset = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "ReleaseAsset")?.Value;
    public static bool Enabled => !string.IsNullOrEmpty(asset);

    /// <summary>给人看的失败原因。没有状态码的网络异常都是没连上，系统原话看不懂。</summary>
    public static string Explain(Exception e) => e is HttpRequestException { InnerException: not null } or TaskCanceledException ? "连不上 GitHub，过会儿再试" : e.Message;

    /// <summary>有新版返回新版，已是最新返回 null，联网失败抛异常。</summary>
    public static async Task<Update?> Check()
    {
        // 不用 api.github.com：匿名接口按出口 IP 每小时 60 次，公司网络共用出口，很容易被别人用光。
        // releases/latest 会跳到 releases/tag/vX，看跳转地址就知道最新版本，不限次
        using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        using var reply = await noRedirect.GetAsync(Releases + "/latest", HttpCompletionOption.ResponseHeadersRead);
        string tag = reply.Headers.Location?.Segments[^1] ?? throw new HttpRequestException($"GitHub 没有给出最新版本（{(int)reply.StatusCode}）");
        if (!Version.TryParse(tag.TrimStart('v'), out var latest)) throw new InvalidDataException($"看不懂的版本号 {tag}");
        return latest > new Version(Current.Major, Current.Minor, Current.Build) ? new(latest, $"{Releases}/download/{tag}/{asset}") : null;
    }

    /// <summary>下载、验签、换掉自己并启动新版。返回后调用方应当退出。</summary>
    public static async Task Install(Update update)
    {
        string fresh = Exe + ".new", old = Exe + ".old";
        try
        {
            await using (var file = File.Create(fresh))
            await using (var body = await http.GetStreamAsync(update.Url)) await body.CopyToAsync(file);
            if (Signer(Exe) is not { } mine || Signer(fresh) != mine) throw new InvalidDataException("新版的签名对不上，没有安装");
            // 正在运行的 exe 不能覆盖，但可以改名
            File.Move(Exe, old, true);
            try { File.Move(fresh, Exe); }
            catch { File.Move(old, Exe); throw; }
        }
        finally { File.Delete(fresh); }
        Process.Start(new ProcessStartInfo(Exe, ["--after", Environment.ProcessId.ToString()]))?.Dispose();
    }

    /// <summary>新版启动时：等旧进程退掉，再删掉它留下的文件。</summary>
    public static void WaitForOld(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(15_000); } catch (ArgumentException) { }
    }

    /// <summary>结束正在跑的旧版 Mousey，返回它的路径。没有比自己旧的，或者结束不了，返回 null。</summary>
    public static string? StopOlder()
    {
        string? stopped = null;
        foreach (var p in Process.GetProcesses())
            using (p)
                try
                {
                    // 下载的文件可能被改名，先按名字粗筛，再看文件里写的产品名和版本
                    if (p.Id == Environment.ProcessId || !p.ProcessName.Contains("Mousey", StringComparison.OrdinalIgnoreCase) || p.MainModule?.FileName is not { } path) continue;
                    var info = FileVersionInfo.GetVersionInfo(path);
                    if (!Older(info.ProductName, info.FileVersion, Current)) continue;
                    p.Kill(); // 它没有窗口可关，也不存数据
                    if (p.WaitForExit(5000)) stopped = path;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { } // 没权限看，或者刚好退了
        return stopped;
    }

    internal static bool Older(string? product, string? version, Version mine) => product == "Mousey" && Version.TryParse(version, out var v) && v < mine;

    public static void CleanUp()
    {
        try { File.Delete(Exe + ".old"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>签名完好时返回签名证书的指纹；没签名、被改过都返回 null。</summary>
    internal static string? Signer(string path)
    {
        // 自签证书的根不受信任是预期的，除此之外的任何错误（没签名、内容被改）都不接受
        if (Verify(path) is not (0 or unchecked((int)0x800B0109))) return null;
#pragma warning disable SYSLIB0057 // 没有别的托管接口能从 exe 里取签名证书
        using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        return cert.Thumbprint;
    }

    static unsafe int Verify(string path)
    {
        fixed (char* name = path)
        {
            var file = new FileInfoData { Size = (uint)sizeof(FileInfoData), Path = name };
            var data = new TrustData { Size = (uint)sizeof(TrustData), UiChoice = 2, UnionChoice = 1, File = &file, StateAction = 1, Flags = 0x1000 }; // 不弹窗，不联网查吊销
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            int result = WinVerifyTrust(-1, ref action, ref data);
            data.StateAction = 2;
            WinVerifyTrust(-1, ref action, ref data);
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct FileInfoData { public uint Size; public char* Path; public nint File; public nint Subject; }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct TrustData
    {
        public uint Size; public nint Policy, Sip; public uint UiChoice, Revocation, UnionChoice;
        public FileInfoData* File; public uint StateAction; public nint State, Url; public uint Flags, UiContext; public nint Signature;
    }

    [DllImport("wintrust.dll")] static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);
}
