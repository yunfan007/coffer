<div align="center">

<img src="docs/screenshots/01-encrypt.png" alt="Coffer 加密页" width="780">

# Coffer 密匣

**把文件锁进盒子里，钥匙只有你有。**

Windows 上的本地文件加密小工具。双击就能开，不装服务、不连网、不要账号。

![platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0B1026)
![dotnet](https://img.shields.io/badge/.NET-8%20Desktop-512BD4)
![version](https://img.shields.io/badge/version-2.0.0-1A4FBA)
![license](https://img.shields.io/badge/license-DOCA%201.0-lightgrey)

</div>

---

## 这东西干什么用的

总有些文件不适合就这么躺在硬盘里：身份证扫描件、还没签完的合同、私钥、写了一半的稿子。拷进 U 盘、发到网盘、丢进同步目录，就等于把它们的去留交给了别人。

Coffer 只做一件事：**在你自己这台电脑上**，把文件封成 `.cfr` 容器，只有你设的那串密码能解开。加密和解密都在本地算，程序不联网（除了对时），不上传文件，也不留密码。

它不是 VeraCrypt 那种整盘加密，也不是密码管理器。就是"这几个文件我现在不想让它裸着"的场合——拖进来、输密码、点一下，完事。

## 跟压缩包加密码比，强在哪

WinRAR 也能给压缩包设密码，但那是两码事：

- **格式是自己定的**。`.cfr` 不是公开的压缩格式，市面上没有现成工具能对它直接跑字典。文件头里有版本号、盐、IV、许可时间，少一样都打不开。
- **可以设到期时间**。给同事发一份文件，写死七天有效期。他第八天再打开，密码记得再清楚也没用。
- **写到一半断电，不会留下半截废文件**。先写 `.cfrpart` 临时文件，长度、校验值、填充全部对上了才替换正式文件；中途失败或取消，临时文件直接删掉。
- **出错的时候说人话**。"密码不对""文件被改过""已经过期""磁盘空间不够"，分得清清楚楚，而不是一句"操作失败"。

## 左侧六个页签

### 加密

<img src="docs/screenshots/01-encrypt.png" width="720">

拖文件进去，选个输出目录，设密码。想让文件过段时间自动作废，就填一个许可时间；不想管就勾永不过期。选多个文件的话，每个文件各封成一个 `.cfr`。勾选“生成自包含加密包（.exe）”则输出可双击解包的单个 exe，对方不用装 Coffer。

### 解密

<img src="docs/screenshots/02-decrypt.png" width="720">

先验密码，再验内容有没有被动过，最后才看许可时间——所以密码输错时不会先被告知"已过期"，白等一场。批量解密时，一个文件失败不影响剩下的。

### 打包解包

<img src="docs/screenshots/03-archive.png" width="720">

顺手带的 ZIP 功能：把文件夹压成 zip，或者把别人发来的 zip 解开。解压是先落临时目录、校验通过再合并进去的，压缩包里藏着的 `..\..\` 这类路径穿不过去。

### Skill 加密

<img src="docs/screenshots/04-skill.png" width="720">

把整个 Skill 目录加密成标准 Skill zip：外层带引导 `SKILL.md` 和自带解密器 `scripts/unlock.ps1`。AI 导入后按引导向用户索取密码，再解开真实 Skill。也可以在这里输入密码，直接解开收到的加密 Skill 包。

### 程序保护

<img src="docs/screenshots/05-protect.png" width="720">

Coffer 本身提供的程序加密保护功能：选择一个单文件 Windows `.exe`，选输出目录，必要时再选一个 `.ico` 作为输出程序的图标，点“生成保护版”，得到 `<原名>-protected.exe`。原程序用 AES-256-CBC 加密后与原生加载器拼接，主密钥拆成 5 段随机分片、异或混淆后存入尾部清单，并附 HMAC-SHA256 完整性校验；运行时加载器解密到 `%TEMP%\CofferProtect` 启动原程序，等待退出后删除临时文件。全程不需要输入密码，主要用来提高静态分析与直接反编译的门槛。

只支持单文件 `.exe`（图形界面或控制台），不封装 DLL，也不包含同目录的配置/数据文件；需要外部依赖的程序请先做成单文件版本。这是轻量保护壳，不能替代真正的访问控制。

### 关于

<img src="docs/screenshots/06-about.png" width="720">

版本、发行方式、用了哪些开源组件。里面还有一个"校准时间源"按钮，好奇的话可以点一下，看看你电脑的时钟准不准。

## 2.0.0 更新

Coffer 2.0.0 是第一个大版本，汇总 1.1.0 以来的全部功能与修复：

- **Coffer 提供程序加密保护**：新增“程序保护”页（快捷键 `Ctrl+5`）与命令行 `coffer protect <程序.exe> -o <输出.exe> [--overwrite]`，可给任意单文件 Windows exe 生成保护版；密钥分段混淆储存、免密码，运行时由原生加载器临时解密并在退出后清理。
- **命令行、SFX 与 Skill 加密**：同一个 exe 支持 `encrypt` / `decrypt` / `pack` / `unpack` / `sfx` / `protect` / `skill-pack` / `skill-unpack`；可在界面或命令行生成自包含加密包（.exe）、给 Skill 目录加密封装或解锁。
- **自定义程序图标与可视化界面**：SFX 与保护版 exe 支持 `--icon <图标.ico>`；六个页签的界面移除元语言说明，`MainForm` 与自研控件可在 Visual Studio 设计器中双击可视化编辑。
- **可靠性与安全加固**：失败自动回滚与空目录清理、并发覆盖保护、ZIP CRC-32 与规范化路径校验、事务化解压/解锁、SFX 同名自动编号、取消队列竞态修复、NTP 超时与 UTC 许可时间修复等。
- 同时保留 `protect\build-protected.ps1`，用于给 Coffer 自身构建程序保护版。

## 1.2.1 修复

- 加密页“输出目录”改为目录选择对话框（之前误用了文件选择），所有输出目录控件统一为选目录。
- 图形界面补齐新增功能入口：加密页可直接生成自包含加密包；新增“Skill 加密”页，可加密 Skill 目录或解开加密 Skill 包。

## 新增功能（1.2.0 起）

- **命令行 CLI**：同一个 exe 支持 `encrypt` / `decrypt` / `pack` / `unpack` / `sfx` / `protect` / `skill-pack` / `skill-unpack`，`--help` 查看完整用法。
- **自包含加密包（SFX）**：界面上勾选“生成自包含加密包（.exe）”，或 `coffer sfx` 生成单个 exe，双击输入密码就能解出，对方不用装 Coffer。
- **自定义程序图标**：SFX 自解压包与程序保护生成的 exe 都可以指定 `.ico` 图标——界面上在加密页“程序图标”行或程序保护页选择，命令行用 `--icon <图标.ico>`；不指定则保留内置图标。
- **程序加密保护**：1.2.2 起在“程序保护”页或 `coffer protect` 中直接给单文件 exe 加壳；`protect\build-protected.ps1` 则用于给 Coffer 自己生成程序集加密 + 分段密钥 + 内存加载的保护版。
- **Skill 加密**：界面的“Skill 加密”页或 `coffer skill-pack` 把 Skill 打成带引导 `SKILL.md`、自带解密器和密文负载的标准 zip，AI 导入后先向用户要密码再解锁真实 Skill。

详细用法见 [docs/高级功能.md](docs/高级功能.md)。

## 下载

到 [Releases](https://github.com/yunfan007/coffer/releases/latest) 下载：

- `Coffer-2.0.0-win-x64.exe`：标准版，单文件约 69 MB，运行时已内置，无需另装 .NET；
- `Coffer-2.0.0-protected-win-x64.exe`：程序保护版，功能相同，程序集加密并分段存密钥，启动稍慢一点。

历史版本 `1.0.0`、`1.1.0` 也可在同一 Releases 页面找到。

程序没有安装包，双击即用。

程序没有代码签名，第一次打开时 Windows 可能弹 SmartScreen 的蓝色提示，点"更多信息 → 仍要运行"即可。

## 自己编译

仓库里只放源码，不提交编译产物。想自己编一份：

```powershell
git clone https://github.com/yunfan007/coffer.git
cd coffer
dotnet publish Coffer.csproj -c Release -r win-x64
```

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。全工程零第三方依赖，`dotnet publish` 不用联网还原任何 NuGet 包。单文件的发布参数写在 `Coffer.csproj` 里，不用额外传。

产物是一个 `Coffer.exe`，位置在 `bin\Release\net8.0-windows\win-x64\publish\`。

需要程序保护版时再运行 `pwsh -NoProfile -File protect\build-protected.ps1`。`Resources\protect-stub-gui.exe` 与 `Resources\protect-stub-console.exe` 是“程序保护”用的原生加载器，源码在 `protect\ProtectStub.c`；修改后用 MinGW-w64 gcc 重新编译（GUI 版加 `-mwindows`，控制台版加 `-mconsole -DCOFFER_CONSOLE`，两者都需 `-municode` 并链接 `-lbcrypt -luser32`）。`Resources\sfx-stub.exe` 对应 `protect\SfxStub.cs`，修改后按文件顶部注释用 .NET Framework 的 `csc.exe` 重新编译。

界面就是一个窗体：左边一列竖直居中的页签，六页的控件都摆在 `MainForm.Designer.cs` 的 TabPage 上，位置是设计器里拖出来的坐标，按钮点击、勾选变化这些事件也在那儿挂好，`MainForm.cs` 里只剩"点下去之后做什么"。用 Visual Studio 打开 `Coffer.sln`，双击 `MainForm.cs` 就能直接在设计器里看和改。

1.2.0 起采用浅灰蓝画布 + 白色卡片 + 深色侧栏（品牌区与底部版本信息矢量绘制），主色为蓝色；分组框标题压在上边框上，按钮和输入框仍是直角加 1px 描边——没有阴影、圆角卡片和胶囊按钮。配色统一收在 `Theme.cs`，自绘控件全部取这里的令牌。

## 密码忘了就是忘了

> Coffer 不保存密码，也没有找回通道，连"密码提示"这种功能都没做，因为提示本身就是泄露。
> 忘了密码，`.cfr` 里的东西就永远拿不出来了。这是设计，不是 bug。

同理，`.cfr` 被删掉、被杀软隔离、被同步盘用旧版本盖掉，程序也救不回来。重要文件请自己留备份。

## 它是怎么保护文件的

打开一个 `.cfr`，前面是固定 78 字节的文件头，后面是加密数据段。密码经 PBKDF2-HMAC-SHA256 迭代 30 万次派生密钥，数据用 AES-256-CBC 加密，再对整个数据段算一遍 HMAC-SHA256 做完整性校验——顺序是"先加密后校验"，防止被构造出来的密文骗过去。

判断文件有没有过期靠网络对时：连不上就退回本机时间，并在结果里明确标出来，不会假装校验通过。

完整的字节布局、各字段含义和校验规则在 [docs/格式规范.md](docs/格式规范.md)。想自己写个解包工具，照那份文档做就行。

## 常见问题

**会把我的文件传到服务器上吗？**
不会。全程本地处理，唯一的外网访问是 NTP 对时（UDP 123 端口），而且只在你点"校准时间源"，或者解密需要判断有效期时才会发生。

**支持 macOS 或 Linux 吗？**
目前只有 Windows 版。界面是 WinForms，换平台得重写前端，暂时没这个计划。

**大文件吃得下吗？**
可以，读写是流式的，不会把整个文件读进内存，按 1 MB 一块处理。代价是磁盘上要留得下同样大小的空闲空间。

**杀毒软件报毒怎么办？**
一个没签名、会批量读写文件、还会做加密的小工具，确实容易被启发式规则盯上。加进信任列表就好；源码都在这里，也可以自己编译一份。

**为什么没有日志文件？**
因为没有日志系统。这类工具跑完就完了，不需要在硬盘上留下一串运行记录——那些记录本身也可能是线索。

**校时为什么要自己写，不用现成的库？**
NTP 客户端这一侧就一个 UDP 包的事：发 48 字节出去，回来的包里取四个时间戳算个偏差，[`Core/Time/SntpClient.cs`](Core/Time/SntpClient.cs) 一百多行写完。为这点东西挂一个第三方库，等于多一份要跟着 .NET 升级、还要信任其行为的代码。现在整个工程没有任何第三方依赖。

## 目录

```
Coffer.sln
Coffer.csproj
Program.cs            程序入口：CLI 或图形界面
Cli.cs                命令行子命令实现
Features/             SFX 自包含加密包、程序加密保护、Skill 加密包
protect/              SFX 启动器源码、程序保护加载器源码（ProtectStub.c）与构建脚本
Resources/            内嵌资源：SFX 启动器、原生保护加载器、Skill 解密脚本
AppHost.cs            窗体宿主、自检
MainForm.cs           全部界面逻辑：六个页签、状态栏、批量处理
MainForm.Designer.cs  设计器生成：六个页签和全部控件的摆放、事件挂接
Theme.cs              配色与字号
FlatButton.cs         以下是自绘控件：按钮、输入框、分组框、路径框、状态条、进度条
PathPicker.cs
icon.ico              程序图标
Core/                 容器格式、加解密、路径检查、ZIP、对时
Jobs/                 单线程任务队列
Infrastructure/       设置存取
docs/                 使用指南、格式规范、界面截图
```

## 文档

- [docs/使用指南.md](docs/使用指南.md)：每一步怎么点，有哪些限制，出问题怎么查
- [docs/格式规范.md](docs/格式规范.md)：`.cfr` 的字节结构
- [docs/高级功能.md](docs/高级功能.md)：CLI、自包含加密包、程序加密保护与 Skill 加密
- [CHANGELOG.md](CHANGELOG.md)：版本变更

## 许可

适用 [Dfrisc 开放内容协议（DOCA 1.0）](LICENSE.md)：可以自由复制、修改、分发，也可以商用，保留署名即可。

程序按现状提供。文件损坏、误删或密码遗失，由使用者自行承担。
