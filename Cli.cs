using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Coffer.Core.IO;
using Coffer.Core.Results;
using Coffer.Core.Services;
using Coffer.Core.Time;
using Coffer.Features;

namespace Coffer;

/// <summary>
/// 命令行入口（与图形界面共用同一个 Coffer.exe）。
/// 支持：encrypt / decrypt / pack / unpack / sfx / protect / skill-pack / skill-unpack。
/// </summary>
internal static class Cli
{
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "encrypt", "decrypt", "pack", "unpack", "sfx", "protect", "skill-pack", "skill-unpack",
        "help", "--help", "-h", "--version", "-v",
    };

    public static bool IsCliInvocation(string[] args) => args.Length > 0 && Commands.Contains(args[0]);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    public static int Run(string[] args)
    {
        AttachParentConsole();
        try
        {
            return RunCore(args);
        }
        catch (OperationCanceledException)
        {
            Error("操作已取消。");
            return 130;
        }
        catch (Exception ex)
        {
            Error("发生未预期的错误：" + ex.Message);
            return 2;
        }
    }

    private static int RunCore(string[] args)
    {
        string command = args[0].ToLowerInvariant();
        if (command is "help" or "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        if (command is "--version" or "-v")
        {
            Out($"Coffer {GetVersion()}");
            return 0;
        }

        if (!TryParse(args.Skip(1).ToArray(), out Options options, out string? parseError))
        {
            Error(parseError ?? "参数解析失败。");
            return 2;
        }

        if (options.Help)
        {
            PrintHelp();
            return 0;
        }

        using var host = new AppHost();
        return command switch
        {
            "encrypt" => RunEncrypt(host, options),
            "decrypt" => RunDecrypt(host, options),
            "pack" => RunPack(host, options),
            "unpack" => RunUnpack(host, options),
            "sfx" => RunSfx(host, options),
            "protect" => RunProtect(options),
            "skill-pack" => RunSkillPack(options),
            "skill-unpack" => RunSkillUnpack(options),
            _ => Unknown(command),
        };
    }

    private static int Unknown(string command)
    {
        Error($"未知命令：{command}");
        PrintHelp();
        return 2;
    }

    private static int RunEncrypt(AppHost host, Options options)
    {
        if (options.Paths.Count == 0)
        {
            Error("用法：coffer encrypt <文件...> -o <输出目录> -p <密码> [--never | --expire \"yyyy-MM-dd HH:mm\"] [--overwrite]");
            return 2;
        }

        string? expiryError = null;
        if (!RequireOutputDirectory(options, out string output) || !TryGetPassword(options, out string password) ||
            !TryGetExpiry(options, out DateTime expiresAt, out bool neverExpires, out expiryError))
        {
            if (expiryError is not null)
            {
                Error(expiryError);
            }

            return 2;
        }

        CollisionPolicy collision = options.Overwrite ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
        int failures = 0;
        foreach (string input in options.Paths)
        {
            OperationResult result = host.Vault.Encrypt(new EncryptRequest(input, output, password, expiresAt, neverExpires, collision));
            failures += Report(result, input);
        }

        return failures == 0 ? 0 : 1;
    }

    private static int RunDecrypt(AppHost host, Options options)
    {
        if (options.Paths.Count == 0)
        {
            Error("用法：coffer decrypt <文件.cfr...> -o <输出目录> -p <密码> [--overwrite]");
            return 2;
        }

        if (!RequireOutputDirectory(options, out string output) || !TryGetPassword(options, out string password))
        {
            return 2;
        }

        TrustedTime? trustedNow = null;
        CollisionPolicy collision = options.Overwrite ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
        int failures = 0;
        foreach (string input in options.Paths)
        {
            // 同一批解密里只要出现过期文件就只查一次网络时间；永不过期文件不触发 NTP。
            TrustedTime now = FileVault.NeedsTrustedTime(input)
                ? (trustedNow ??= host.Clock.GetTrustedTimeAsync().GetAwaiter().GetResult())
                : TrustedTime.FromLocal("无需校验许可时间");
            OperationResult result = host.Vault.Decrypt(new DecryptRequest(input, output, password, collision), now);
            failures += Report(result, input);
        }

        return failures == 0 ? 0 : 1;
    }

    private static int RunPack(AppHost host, Options options)
    {
        if (options.Paths.Count != 1)
        {
            Error("用法：coffer pack <文件夹> -o <输出目录> [--overwrite]");
            return 2;
        }

        if (!RequireOutputDirectory(options, out string output))
        {
            return 2;
        }

        CollisionPolicy collision = options.Overwrite ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
        OperationResult result = host.Zip.Compress(new CompressRequest(options.Paths[0], output, collision));
        return Report(result, options.Paths[0]) == 0 ? 0 : 1;
    }

    private static int RunUnpack(AppHost host, Options options)
    {
        if (options.Paths.Count != 1)
        {
            Error("用法：coffer unpack <压缩包.zip> -o <输出目录> [--overwrite]");
            return 2;
        }

        if (!RequireOutputDirectory(options, out string output))
        {
            return 2;
        }

        CollisionPolicy collision = options.Overwrite ? CollisionPolicy.Overwrite : CollisionPolicy.Rename;
        OperationResult result = host.Zip.Decompress(new DecompressRequest(options.Paths[0], output, collision));
        return Report(result, options.Paths[0]) == 0 ? 0 : 1;
    }

    private static int RunSfx(AppHost host, Options options)
    {
        if (options.Paths.Count == 0 || string.IsNullOrWhiteSpace(options.OutputPath))
        {
            Error("用法：coffer sfx <文件或文件夹...> -o <输出.exe> -p <密码> [--never | --expire \"yyyy-MM-dd HH:mm\"] [--icon <图标.ico>] [--overwrite]");
            return 2;
        }

        string? expiryError = null;
        if (!TryGetPassword(options, out string password) ||
            !TryGetExpiry(options, out DateTime expiresAt, out bool neverExpires, out expiryError))
        {
            if (expiryError is not null)
            {
                Error(expiryError);
            }

            return 2;
        }

        OperationResult result = SfxBuilder.Create(options.Paths, options.OutputPath, password, expiresAt, neverExpires, options.Overwrite, options.IconPath);
        return Report(result, string.Join("; ", options.Paths)) == 0 ? 0 : 1;
    }

    private static int RunProtect(Options options)
    {
        if (options.Paths.Count != 1 || string.IsNullOrWhiteSpace(options.OutputPath))
        {
            Error("用法：coffer protect <程序.exe> -o <输出.exe> [--icon <图标.ico>] [--overwrite]");
            return 2;
        }

        OperationResult result = ProgramProtector.Create(options.Paths[0], options.OutputPath, options.Overwrite, options.IconPath);
        return Report(result, options.Paths[0]) == 0 ? 0 : 1;
    }

    private static int RunSkillPack(Options options)
    {
        if (options.Paths.Count != 1 || string.IsNullOrWhiteSpace(options.OutputPath))
        {
            Error("用法：coffer skill-pack <Skill 目录> -o <输出.zip> -p <密码> [--overwrite]");
            return 2;
        }

        if (!TryGetPassword(options, out string password))
        {
            return 2;
        }

        OperationResult result = SkillPackager.Pack(options.Paths[0], options.OutputPath, password, options.Overwrite);
        return Report(result, options.Paths[0]) == 0 ? 0 : 1;
    }

    private static int RunSkillUnpack(Options options)
    {
        if (options.Paths.Count != 1 || string.IsNullOrWhiteSpace(options.OutputPath))
        {
            Error("用法：coffer skill-unpack <加密Skill.zip> -o <输出目录> -p <密码> [--overwrite]");
            return 2;
        }

        if (!TryGetPassword(options, out string password))
        {
            return 2;
        }

        OperationResult result = SkillPackager.Unpack(options.Paths[0], password, options.OutputPath, options.Overwrite);
        return Report(result, options.Paths[0]) == 0 ? 0 : 1;
    }

    private static int Report(OperationResult result, string input)
    {
        if (result.Succeeded)
        {
            Out($"成功：{input} → {result.OutputPath ?? result.Message}");
            return 0;
        }

        Error($"失败：{input} → {result.Message}");
        return 1;
    }

    private static bool RequireOutputDirectory(Options options, out string output)
    {
        output = options.OutputPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(output))
        {
            Error("缺少输出目录：请用 -o <目录> 指定。");
            return false;
        }

        return true;
    }

    private static bool TryGetExpiry(Options options, out DateTime expiresAt, out bool neverExpires, out string? error)
    {
        error = null;
        neverExpires = options.NeverExpires;
        expiresAt = DateTime.Now.AddDays(7);
        if (options.NeverExpires && options.Expire is not null)
        {
            error = "--never 与 --expire 不能同时使用。";
            return false;
        }

        if (neverExpires || options.Expire is null)
        {
            return true;
        }

        if (DateTime.TryParse(options.Expire, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTime parsed) ||
            DateTime.TryParse(options.Expire, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed))
        {
            expiresAt = parsed;
            return true;
        }

        error = "无法解析 --expire 时间，格式示例：\"2026-12-31 23:59\"。";
        return false;
    }

    private static bool TryGetPassword(Options options, out string password)
    {
        password = options.Password
            ?? Environment.GetEnvironmentVariable("COFFER_PASSWORD")
            ?? string.Empty;

        if (password.Length > 0)
        {
            return true;
        }

        if (Console.IsInputRedirected)
        {
            Console.Error.Write("请输入密码：");
            password = Console.In.ReadLine() ?? string.Empty;
        }
        else
        {
            Console.Error.Write("请输入密码：");
            password = ReadMaskedPassword();
        }

        if (password.Length == 0)
        {
            Error("密码不能为空（可用 -p <密码> 或环境变量 COFFER_PASSWORD 提供）。");
            return false;
        }

        return true;
    }

    private static string ReadMaskedPassword()
    {
        var buffer = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key;
            try
            {
                key = Console.ReadKey(intercept: true);
            }
            catch (InvalidOperationException)
            {
                string? line = Console.ReadLine();
                return line ?? string.Empty;
            }

            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }

        return buffer.ToString();
    }

    private static bool TryParse(string[] args, out Options options, out string? error)
    {
        options = new Options();
        error = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-o":
                case "--out":
                case "--output":
                    if (!TakeValue(args, ref i, out string outputValue))
                    {
                        error = $"{arg} 缺少参数值。";
                        return false;
                    }

                    options.OutputPath = outputValue;
                    break;
                case "-p":
                case "--password":
                    if (!TakeValue(args, ref i, out string passwordValue))
                    {
                        error = $"{arg} 缺少参数值。";
                        return false;
                    }

                    options.Password = passwordValue;
                    break;
                case "--expire":
                    if (!TakeValue(args, ref i, out string expireValue))
                    {
                        error = "--expire 缺少时间参数。";
                        return false;
                    }

                    options.Expire = expireValue;
                    break;
                case "--never":
                    options.NeverExpires = true;
                    break;
                case "--overwrite":
                    options.Overwrite = true;
                    break;
                case "--icon":
                    if (!TakeValue(args, ref i, out string iconValue))
                    {
                        error = "--icon 缺少图标文件路径。";
                        return false;
                    }

                    options.IconPath = iconValue;
                    break;
                case "-h":
                case "--help":
                    options.Help = true;
                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1 && !File.Exists(arg) && !Directory.Exists(arg))
                    {
                        error = "未知选项：" + arg;
                        return false;
                    }

                    options.Paths.Add(arg);
                    break;
            }
        }

        return true;
    }

    private static bool TakeValue(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }

    private static void PrintHelp()
    {
        Out("""
            Coffer 密匣 — 本地文件保险箱（命令行）

            用法：Coffer.exe <命令> [参数]

            命令：
              encrypt <文件...> -o <输出目录> -p <密码> [--never | --expire "yyyy-MM-dd HH:mm"] [--overwrite]
                  把文件加密为 .cfr（默认 7 天后过期，--never 表示永不过期）
              decrypt <文件.cfr...> -o <输出目录> -p <密码> [--overwrite]
                  解密 .cfr 文件（校验密码、完整性、许可时间）
              pack <文件夹> -o <输出目录> [--overwrite]
                  把文件夹压缩为 zip
              unpack <压缩包.zip> -o <输出目录> [--overwrite]
                  解压 zip（防路径穿越）
              sfx <文件或文件夹...> -o <输出.exe> -p <密码> [--never | --expire "..."] [--icon <图标.ico>] [--overwrite]
                  生成自包含加密包：双击后输入密码即可解出，无需安装 Coffer
              protect <程序.exe> -o <输出.exe> [--icon <图标.ico>] [--overwrite]
                  程序加密保护：把单文件 exe 封装为带原生加载器的保护版，密钥分段混淆储存，无需密码即可运行
                  两者均可用 --icon 为输出 exe 指定自定义图标（.ico），省略则使用内置图标
              skill-pack <Skill 目录> -o <输出.zip> -p <密码> [--overwrite]
                  把 Skill 加密为带引导 SKILL.md 与自带解密器的技能包 zip
              skill-unpack <加密Skill.zip> -o <输出目录> -p <密码> [--overwrite]
                  命令行直接解密技能包（等价于包内 scripts/unlock.ps1）

            通用选项：
              -p, --password <密码>   也可用环境变量 COFFER_PASSWORD，缺省时交互式输入
              -o, --out <路径>        输出目录或输出文件
              --overwrite             允许覆盖同名输出
              --icon <图标.ico>       为 sfx / protect 生成的 exe 设置自定义图标
              -h, --help              显示本帮助
              -v, --version           显示版本

            示例：
              Coffer.exe encrypt D:\docs\report.pdf -o D:\out -p "S3cret!Pass"
              Coffer.exe decrypt D:\out\report.cfr -o D:\restore -p "S3cret!Pass"
              Coffer.exe sfx D:\docs\report.pdf -o D:\out\report-sfx.exe -p "S3cret!Pass" --never --icon D:\art\report.ico
              Coffer.exe protect D:\tools\mytool.exe -o D:\out\mytool-protected.exe --icon D:\art\mytool.ico
              Coffer.exe skill-pack C:\skills\my-skill -o D:\out\my-skill.enc.zip -p "S3cret!Pass"
            """);
    }

    private static void AttachParentConsole()
    {
        try
        {
            AttachConsole(-1);
        }
        catch (Exception)
        {
        }

        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (Exception)
        {
        }

        try
        {
            Stream stdout = Console.OpenStandardOutput();
            if (stdout != Stream.Null)
            {
                Console.SetOut(new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true });
            }

            Stream stderr = Console.OpenStandardError();
            if (stderr != Stream.Null)
            {
                Console.SetError(new StreamWriter(stderr, new UTF8Encoding(false)) { AutoFlush = true });
            }
        }
        catch (Exception)
        {
        }
    }

    private static string GetVersion()
    {
        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null ? "2.0.0" : version.ToString(3);
    }

    private static void Out(string message) => Console.WriteLine(message);

    private static void Error(string message) => Console.Error.WriteLine(message);

    private sealed class Options
    {
        public List<string> Paths { get; } = new();

        public string? OutputPath { get; set; }

        public string? Password { get; set; }

        public string? Expire { get; set; }

        public string? IconPath { get; set; }

        public bool NeverExpires { get; set; }

        public bool Overwrite { get; set; }

        public bool Help { get; set; }
    }
}