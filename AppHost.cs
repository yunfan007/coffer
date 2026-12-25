using Coffer.Infrastructure;
using Coffer.Jobs;
using Coffer.Core.Abstractions;
using Coffer.Core.Time;
using Coffer.Core.Services;

namespace Coffer;

/// <summary>组合根：统一装配设置、时间基准、核心服务与任务队列。</summary>
public sealed class AppHost : IDisposable
{
    private readonly SettingsStore _settingsStore;

    public AppHost()
    {
        _settingsStore = new SettingsStore();
        Settings = _settingsStore.Load();

        ILog coreLog = NullLog.Instance;
        Clock = new NetworkClock(coreLog);
        Vault = new FileVault(coreLog);
        Zip = new ZipService(coreLog);
        Jobs = new JobQueue(new JobContext(Vault, Zip, Clock, coreLog));
    }

    public AppSettings Settings { get; }

    public NetworkClock Clock { get; }

    public FileVault Vault { get; }

    public ZipService Zip { get; }

    public JobQueue Jobs { get; }

    public void SaveSettings() => _settingsStore.Save(Settings);

    public void Dispose() => Jobs.Dispose();
}

/// <summary>核心层不落盘、不上屏，只保留接口形状。</summary>
internal sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();

    public void Info(string message)
    {
    }

    public void Warn(string message, Exception? error = null)
    {
    }

    public void Error(string message, Exception? error = null)
    {
    }
}

/// <summary>崩溃兜底：只弹一次对话框，提示失败原因。</summary>
internal static class CrashReporter
{
    private static int _reported;

    public static void Report(Exception? exception)
    {
        if (exception is null || Interlocked.Exchange(ref _reported, 1) == 1)
        {
            return;
        }

        MessageBox.Show(
            "程序遇到未处理的问题，已经停止当前操作。\r\n\r\n" +
            exception.Message +
            "\r\n\r\n可以重新打开程序再试一次；反复出现时请记录操作步骤后反馈。",
            "Coffer",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}

/// <summary>界面启动自检：构建主窗口并跑一轮消息循环，供 CI / 冒烟测试使用。</summary>
internal static class SelfTest
{
    public static void Run(AppHost host)
    {
        using var form = new MainForm(host);
        form.Show();
        Application.DoEvents();
        Console.WriteLine($"selftest: form={form.Width}x{form.Height}, tabs={form.TabCount}, handle={form.Handle != IntPtr.Zero}");

        // 逐页切换并处理消息：首次切页会创建 TextBox 句柄，能暴露字体/绘制类崩溃
        for (int i = 0; i < form.TabCount; i++)
        {
            form.SelectPage(i);
            Application.DoEvents();
            Console.WriteLine($"selftest: page {i} ok");
        }

        form.SelectPage(0);
        Application.DoEvents();
        form.Close();
        Application.DoEvents();
        Console.WriteLine("selftest: ok");
    }
}

public sealed class AppSettings
{
    public string? LastEncryptOutput { get; set; }

    public string? LastDecryptOutput { get; set; }

    public string? LastArchiveSource { get; set; }

    public string? LastArchiveOutput { get; set; }

    public string? LastSkillSource { get; set; }

    public string? LastSkillPackage { get; set; }

    public string? LastSkillOutput { get; set; }

    public string? LastProtectInput { get; set; }

    public string? LastProtectOutput { get; set; }

    public bool OverwriteExisting { get; set; }

    public bool NeverExpires { get; set; }
}
