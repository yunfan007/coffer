// Coffer 自解压加密包启动器（.NET Framework 4.x / C# 5 语法）。
// 构建：csc /target:winexe /out:..\Resources\sfx-stub.exe SfxStub.cs /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CofferSfx
{
    internal static class SfxCore
    {
        public const int TrailerSize = 48;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("COFFER-SFX-V1");

        public static byte[] Pbkdf2Sha256(byte[] password, byte[] salt, int iterations, int outputBytes)
        {
            byte[] result = new byte[outputBytes];
            int blocks = (outputBytes + 31) / 32;
            using (HMACSHA256 hmac = new HMACSHA256(password))
            {
                for (int block = 1; block <= blocks; block++)
                {
                    byte[] input = new byte[salt.Length + 4];
                    Buffer.BlockCopy(salt, 0, input, 0, salt.Length);
                    input[salt.Length] = (byte)(block >> 24);
                    input[salt.Length + 1] = (byte)(block >> 16);
                    input[salt.Length + 2] = (byte)(block >> 8);
                    input[salt.Length + 3] = (byte)block;

                    byte[] u = hmac.ComputeHash(input);
                    byte[] t = (byte[])u.Clone();
                    for (int i = 1; i < iterations; i++)
                    {
                        u = hmac.ComputeHash(u);
                        for (int k = 0; k < 32; k++)
                        {
                            t[k] ^= u[k];
                        }
                    }

                    int offset = (block - 1) * 32;
                    int count = Math.Min(32, outputBytes - offset);
                    Buffer.BlockCopy(t, 0, result, offset, count);
                }
            }

            return result;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        public static string SanitizeName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "恢复的文件";
            }

            string name = Path.GetFileName(raw.Trim());
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            if (string.IsNullOrEmpty(name) || name.Trim().Length == 0)
            {
                return "恢复的文件";
            }

            return name;
        }

        private static void ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new InvalidDataException("文件不完整，数据可能已被截断。");
                }

                offset += read;
            }
        }

        public static string GetPackageInfo(string exePath, out long size)
        {
            size = 0;
            using (FileStream fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // 这里只做密码框之前的快速展示，完整解析在 Extract 里
                long payloadOffset;
                long payloadLength;
                int flags;
                if (!HasTrailer(fs, out payloadOffset, out payloadLength, out flags))
                {
                    return null;
                }

                fs.Position = payloadOffset;
                byte[] fixedHeader = new byte[78];
                ReadExact(fs, fixedHeader, 78);
                if (fixedHeader[0] != (byte)'C' || fixedHeader[1] != (byte)'O' || fixedHeader[2] != (byte)'F' || fixedHeader[3] != (byte)'R')
                {
                    return null;
                }

                int nameLen = BitConverter.ToUInt16(fixedHeader, 76);
                if (nameLen <= 0 || nameLen > 4096)
                {
                    return null;
                }

                byte[] nameBytes = new byte[nameLen];
                ReadExact(fs, nameBytes, nameLen);
                string name = Encoding.UTF8.GetString(nameBytes);
                size = BitConverter.ToInt64(fixedHeader, 8);
                return SanitizeName(name);
            }
        }

        private static bool HasTrailer(FileStream fs, out long payloadOffset, out long payloadLength, out int flags)
        {
            payloadOffset = 0;
            payloadLength = 0;
            flags = 0;
            if (fs.Length < TrailerSize)
            {
                return false;
            }

            fs.Position = fs.Length - TrailerSize;
            byte[] trailer = new byte[TrailerSize];
            ReadExact(fs, trailer, TrailerSize);
            for (int i = 0; i < 16; i++)
            {
                byte expected = i < Magic.Length ? Magic[i] : (byte)0;
                if (trailer[i] != expected)
                {
                    return false;
                }
            }

            payloadOffset = BitConverter.ToInt64(trailer, 16);
            payloadLength = BitConverter.ToInt64(trailer, 24);
            flags = (int)BitConverter.ToInt64(trailer, 32);
            return payloadOffset > 0 && payloadLength > 0 && payloadOffset + payloadLength + TrailerSize == fs.Length;
        }

        /// <summary>解出包内文件。成功返回 null，失败返回可直接展示的中文错误。</summary>
        public static string Extract(string exePath, string password, string outDir, Action<int, string> report)
        {
            if (string.IsNullOrEmpty(password))
            {
                return "请输入密码。";
            }

            if (string.IsNullOrEmpty(outDir))
            {
                return "请选择输出目录。";
            }

            outDir = Path.GetFullPath(outDir);
            Directory.CreateDirectory(outDir);

            string tempFile = null;
            try
            {
                using (FileStream fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long payloadOffset;
                long payloadLength;
                int flags;
                if (!HasTrailer(fs, out payloadOffset, out payloadLength, out flags))
                    {
                        return "这个程序不是有效的 Coffer 自解压加密包。";
                    }

                    fs.Position = payloadOffset;
                    byte[] fixedHeader = new byte[78];
                    ReadExact(fs, fixedHeader, 78);
                    if (fixedHeader[0] != (byte)'C' || fixedHeader[1] != (byte)'O' || fixedHeader[2] != (byte)'F' || fixedHeader[3] != (byte)'R')
                    {
                        return "加密数据头损坏。";
                    }

                    if (fixedHeader[4] != 1)
                    {
                        return "不支持的加密格式版本，请使用更新版本的 Coffer。";
                    }

                    byte headerFlags = fixedHeader[5];
                    bool neverExpires = (headerFlags & 1) != 0;
                    long plainLength = BitConverter.ToInt64(fixedHeader, 8);
                    long expiresTicks = BitConverter.ToInt64(fixedHeader, 16);
                    byte[] salt = new byte[16];
                    Buffer.BlockCopy(fixedHeader, 24, salt, 0, 16);
                    int iterations = BitConverter.ToInt32(fixedHeader, 40);
                    byte[] iv = new byte[16];
                    Buffer.BlockCopy(fixedHeader, 44, iv, 0, 16);
                    byte[] keyCheck = new byte[16];
                    Buffer.BlockCopy(fixedHeader, 60, keyCheck, 0, 16);
                    int nameLen = BitConverter.ToUInt16(fixedHeader, 76);
                    if (iterations < 1000 || iterations > 5000000 || nameLen == 0 || nameLen > 4096)
                    {
                        return "加密数据头参数异常。";
                    }

                    byte[] nameBytes = new byte[nameLen];
                    ReadExact(fs, nameBytes, nameLen);
                    string fileName = SanitizeName(Encoding.UTF8.GetString(nameBytes));

                    long headerLength = 78 + nameLen;
                    long cipherLength = (plainLength / 16 + 1) * 16;
                    if (plainLength < 0 || headerLength + cipherLength + 32 != payloadLength)
                    {
                        return "文件大小与加密头记录不一致，文件可能已被修改。";
                    }

                    if (report != null)
                    {
                        report(3, "正在校验密码…");
                    }

                    byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
                    byte[] keys = Pbkdf2Sha256(passwordBytes, salt, iterations, 64);
                    byte[] encKey = new byte[32];
                    byte[] macKey = new byte[32];
                    Buffer.BlockCopy(keys, 0, encKey, 0, 32);
                    Buffer.BlockCopy(keys, 32, macKey, 0, 32);
                    Array.Clear(passwordBytes, 0, passwordBytes.Length);

                    byte[] label = Encoding.ASCII.GetBytes("coffer/v1-check");
                    byte[] checkInput = new byte[label.Length + salt.Length + iv.Length];
                    Buffer.BlockCopy(label, 0, checkInput, 0, label.Length);
                    Buffer.BlockCopy(salt, 0, checkInput, label.Length, salt.Length);
                    Buffer.BlockCopy(iv, 0, checkInput, label.Length + salt.Length, iv.Length);
                    byte[] actualCheck;
                    using (HMACSHA256 hmac = new HMACSHA256(macKey))
                    {
                        actualCheck = hmac.ComputeHash(checkInput);
                    }

                    byte[] checkCompare = new byte[16];
                    Buffer.BlockCopy(actualCheck, 0, checkCompare, 0, 16);
                    if (!FixedTimeEquals(checkCompare, keyCheck))
                    {
                        return "密码不正确。";
                    }

                    // 先校验 HMAC，再解密，避免把垃圾数据写到磁盘
                    if (report != null)
                    {
                        report(8, "正在校验完整性…");
                    }

                    byte[] allHeader = new byte[headerLength];
                    Buffer.BlockCopy(fixedHeader, 0, allHeader, 0, 78);
                    Buffer.BlockCopy(nameBytes, 0, allHeader, 78, nameLen);
                    byte[] actualTag;
                    using (HMACSHA256 hmac = new HMACSHA256(macKey))
                    {
                        hmac.TransformBlock(allHeader, 0, allHeader.Length, null, 0);
                        fs.Position = payloadOffset + headerLength;
                        byte[] buffer = new byte[1024 * 1024];
                        long remaining = cipherLength;
                        while (remaining > 0)
                        {
                            int want = (int)Math.Min(buffer.Length, remaining);
                            int read = fs.Read(buffer, 0, want);
                            if (read <= 0)
                            {
                                return "加密数据不完整，文件已损坏。";
                            }

                            hmac.TransformBlock(buffer, 0, read, null, 0);
                            remaining -= read;
                        }

                        hmac.TransformFinalBlock(new byte[0], 0, 0);
                        actualTag = hmac.Hash;
                    }

                    byte[] expectedTag = new byte[32];
                    fs.Position = payloadOffset + headerLength + cipherLength;
                    ReadExact(fs, expectedTag, 32);
                    if (!FixedTimeEquals(actualTag, expectedTag))
                    {
                        return "完整性校验失败：文件已被篡改或损坏。";
                    }

                    if (!neverExpires && expiresTicks > 0 && DateTime.UtcNow.Ticks > expiresTicks)
                    {
                        DateTime local = new DateTime(expiresTicks, DateTimeKind.Utc).ToLocalTime();
                        return "文件已过期（许可至 " + local.ToString("yyyy-MM-dd HH:mm") + "），无法解密。";
                    }

                    if (report != null)
                    {
                        report(15, "正在解密…");
                    }

                    tempFile = Path.Combine(outDir, ".coffer-sfx-" + Guid.NewGuid().ToString("N") + ".tmp");
                    fs.Position = payloadOffset + headerLength;
                    long cipherRemaining = cipherLength;
                    long written = 0;
                    using (Aes aes = Aes.Create())
                    {
                        aes.KeySize = 256;
                        aes.Mode = CipherMode.CBC;
                        aes.Padding = PaddingMode.PKCS7;
                        aes.Key = encKey;
                        aes.IV = iv;
                        using (ICryptoTransform decryptor = aes.CreateDecryptor())
                        using (CryptoStream cs = new CryptoStream(new LimitedReadStream(fs, cipherLength), decryptor, CryptoStreamMode.Read))
                        using (FileStream output = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                        {
                            byte[] buffer = new byte[1024 * 1024];
                            int read;
                            while ((read = cs.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                output.Write(buffer, 0, read);
                                written += read;
                                if (report != null)
                                {
                                    int percent = plainLength > 0 ? (int)(15 + written * 75 / plainLength) : 60;
                                    report(Math.Min(90, percent), "正在解密…");
                                }
                            }
                        }
                    }

                    if (written != plainLength)
                    {
                        return "解密后的长度与记录不一致，文件已损坏。";
                    }

                    bool isArchive = (flags & 1) != 0;
                    if (!isArchive)
                    {
                        string finalPath = UniquePath(outDir, fileName);
                        File.Move(tempFile, finalPath);
                        tempFile = null;
                        if (report != null)
                        {
                            report(100, "已解出：" + Path.GetFileName(finalPath));
                        }

                        return null;
                    }

                    if (report != null)
                    {
                        report(92, "正在展开压缩包…");
                    }

                    ExtractArchive(tempFile, outDir, report);
                    TryDelete(tempFile);
                    tempFile = null;
                    if (report != null)
                    {
                        report(100, "已解压到：" + outDir);
                    }

                    return null;
                }
            }
            catch (CryptographicException)
            {
                return "解密失败：密码错误或数据损坏。";
            }
            catch (UnauthorizedAccessException)
            {
                return "没有权限写入目标目录，请换一个位置。";
            }
            catch (Exception ex)
            {
                return "解包失败：" + ex.Message;
            }
            finally
            {
                if (tempFile != null)
                {
                    TryDelete(tempFile);
                }
            }
        }

        private static string UniquePath(string dir, string fileName)
        {
            string path = Path.Combine(dir, fileName);
            if (!File.Exists(path))
            {
                return path;
            }

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int i = 2; i < 10000; i++)
            {
                string candidate = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(dir, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }

        private static void ExtractArchive(string zipPath, string outDir, Action<int, string> report)
        {
            string root = Path.GetFullPath(outDir);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString()))
            {
                root += Path.DirectorySeparatorChar;
            }

            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                int total = archive.Entries.Count;
                int index = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    index++;
                    string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrEmpty(relative) || relative.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    {
                        continue;
                    }

                    string target = Path.GetFullPath(Path.Combine(root, relative));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("压缩包包含不安全的路径：" + entry.FullName);
                    }

                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    entry.ExtractToFile(target, true);
                    if (report != null && total > 0)
                    {
                        report(92 + index * 7 / total, "正在展开压缩包…");
                    }
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }

        private sealed class LimitedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _remaining;

            public LimitedReadStream(Stream inner, long length)
            {
                _inner = inner;
                _remaining = length;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0)
                {
                    return 0;
                }

                int want = (int)Math.Min(count, _remaining);
                int read = _inner.Read(buffer, offset, want);
                _remaining -= read;
                return read;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }

    internal sealed class SfxForm : Form
    {
        private readonly string _exePath;
        private readonly TextBox _password;
        private readonly TextBox _output;
        private readonly Button _browse;
        private readonly Button _extract;
        private readonly Button _close;
        private readonly ProgressBar _progress;
        private readonly Label _status;

        public SfxForm(string fileName, long size)
        {
            _exePath = Application.ExecutablePath;
            Text = "Coffer 自解压加密包";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 300);
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9F);

            Label title = new Label();
            title.Text = "Coffer 自解压加密包";
            title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(0x1F, 0x29, 0x37);
            title.AutoSize = true;
            title.Location = new Point(24, 20);
            Controls.Add(title);

            Label info = new Label();
            info.Text = "包内文件：" + fileName + "（" + FormatSize(size) + "）";
            info.ForeColor = Color.FromArgb(0x64, 0x74, 0x8B);
            info.AutoSize = true;
            info.Location = new Point(26, 58);
            Controls.Add(info);

            Label pwLabel = new Label();
            pwLabel.Text = "解密密码";
            pwLabel.AutoSize = true;
            pwLabel.Location = new Point(26, 100);
            Controls.Add(pwLabel);

            _password = new TextBox();
            _password.UseSystemPasswordChar = true;
            _password.Location = new Point(100, 96);
            _password.Size = new Size(430, 28);
            Controls.Add(_password);

            Label outLabel = new Label();
            outLabel.Text = "输出目录";
            outLabel.AutoSize = true;
            outLabel.Location = new Point(26, 144);
            Controls.Add(outLabel);

            string defaultOut = Path.Combine(Path.GetDirectoryName(_exePath), Path.GetFileNameWithoutExtension(_exePath));
            _output = new TextBox();
            _output.Text = defaultOut;
            _output.Location = new Point(100, 140);
            _output.Size = new Size(356, 28);
            Controls.Add(_output);

            _browse = new Button();
            _browse.Text = "浏览…";
            _browse.Location = new Point(462, 139);
            _browse.Size = new Size(68, 28);
            _browse.Click += delegate
            {
                using (FolderBrowserDialog dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "选择解压到的文件夹";
                    dialog.SelectedPath = _output.Text;
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        _output.Text = dialog.SelectedPath;
                    }
                }
            };
            Controls.Add(_browse);

            _progress = new ProgressBar();
            _progress.Location = new Point(26, 190);
            _progress.Size = new Size(504, 12);
            _progress.Style = ProgressBarStyle.Continuous;
            Controls.Add(_progress);

            _status = new Label();
            _status.Text = "请输入密码后点击“解压”。";
            _status.ForeColor = Color.FromArgb(0x64, 0x74, 0x8B);
            _status.AutoSize = true;
            _status.Location = new Point(26, 210);
            Controls.Add(_status);

            _extract = new Button();
            _extract.Text = "解压";
            _extract.BackColor = Color.FromArgb(0x25, 0x63, 0xEB);
            _extract.ForeColor = Color.White;
            _extract.FlatStyle = FlatStyle.Flat;
            _extract.FlatAppearance.BorderSize = 0;
            _extract.Location = new Point(348, 250);
            _extract.Size = new Size(88, 32);
            _extract.Click += OnExtractClick;
            Controls.Add(_extract);

            _close = new Button();
            _close.Text = "关闭";
            _close.Location = new Point(444, 250);
            _close.Size = new Size(86, 32);
            _close.Click += delegate { Close(); };
            Controls.Add(_close);

            AcceptButton = _extract;
            CancelButton = _close;
            Shown += delegate { _password.Focus(); };
        }

        private void OnExtractClick(object sender, EventArgs e)
        {
            string password = _password.Text;
            string output = _output.Text.Trim();
            if (password.Length == 0)
            {
                MessageBox.Show(this, "请输入解密密码。", "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _password.Focus();
                return;
            }

            if (output.Length == 0)
            {
                MessageBox.Show(this, "请选择输出目录。", "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _extract.Enabled = false;
            _browse.Enabled = false;
            _password.Enabled = false;
            _output.Enabled = false;
            _progress.Value = 0;
            _status.Text = "正在准备…";

            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = SfxCore.Extract(_exePath, password, output, Report);
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed)
                    {
                        return;
                    }

                    _extract.Enabled = true;
                    _browse.Enabled = true;
                    _password.Enabled = true;
                    _output.Enabled = true;
                    if (error == null)
                    {
                        _progress.Value = 100;
                        _status.Text = "解包完成。";
                        MessageBox.Show(this, "已成功解出到：\r\n" + output, "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        _progress.Value = 0;
                        _status.Text = error;
                        MessageBox.Show(this, error, "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                });
            });
        }

        private void Report(int percent, string text)
        {
            if (IsDisposed)
            {
                return;
            }

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!IsDisposed)
                    {
                        if (percent < 0) percent = 0;
                        if (percent > 100) percent = 100;
                        _progress.Value = percent;
                        _status.Text = text;
                    }
                });
            }
            catch (Exception)
            {
            }
        }

        private static string FormatSize(long bytes)
        {
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return unit == 0 ? bytes + " B" : value.ToString("0.##") + " " + units[unit];
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            string exePath = Application.ExecutablePath;
            bool silent = false;
            string password = null;
            string output = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--silent" || arg == "/s")
                {
                    silent = true;
                }
                else if ((arg == "--password" || arg == "/p") && i + 1 < args.Length)
                {
                    password = args[++i];
                }
                else if ((arg == "--out" || arg == "/o") && i + 1 < args.Length)
                {
                    output = args[++i];
                }
            }

            if (silent)
            {
                if (password == null)
                {
                    password = Environment.GetEnvironmentVariable("COFFER_SFX_PASSWORD");
                }

                string error = SfxCore.Extract(exePath, password, output, null);
                if (error != null)
                {
                    try
                    {
                        try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
                        Console.Error.WriteLine(error);
                    }
                    catch (Exception)
                    {
                    }

                    return 2;
                }

                return 0;
            }

            try
            {
                SetProcessDPIAware();
            }
            catch (Exception)
            {
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            long size;
            string name = SfxCore.GetPackageInfo(exePath, out size);
            if (name == null)
            {
                MessageBox.Show("这个程序不是有效的 Coffer 自解压加密包。", "Coffer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            Application.Run(new SfxForm(name, size));
            return 0;
        }
    }
}