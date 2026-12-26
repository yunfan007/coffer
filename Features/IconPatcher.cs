using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Coffer.Features;

/// <summary>一份已解析的 .ico：各尺寸位图数据原样保留，等尺寸/位深由 Windows 选择。</summary>
internal sealed class IconFile
{
    public required byte[] Data { get; init; }

    public required IconEntry[] Entries { get; init; }
}

internal readonly record struct IconEntry(
    byte WidthByte,
    byte HeightByte,
    byte ColorCount,
    ushort Planes,
    ushort BitCount,
    byte[] Data);

/// <summary>
/// 把 .ico 写进 PE 的 RT_ICON / RT_GROUP_ICON 资源。
/// 只对尚未拼接载荷的 stub 副本操作，避免破坏 SFX / 程序保护格式的偏移与尾部数据。
/// </summary>
internal static class IconPatcher
{
    private const int MaxIconFileBytes = 16 * 1024 * 1024;
    private const int MaxIconEntries = 128;
    private const uint LoadLibraryAsDataFile = 0x00000002;
    private const int ResourceTypeIcon = 3;
    private const int ResourceTypeGroupIcon = 14;

    public static bool TryLoad(string? iconPath, out IconFile? icon, out string? error)
    {
        icon = null;
        error = null;

        if (string.IsNullOrWhiteSpace(iconPath))
        {
            return true;
        }

        string path = iconPath.Trim();
        try
        {
            FileInfo info = new(path);
            if (!info.Exists)
            {
                error = "找不到图标文件。";
                return false;
            }

            if (info.Length <= 0 || info.Length > MaxIconFileBytes)
            {
                error = "图标文件为空或过大（上限 16 MB）。";
                return false;
            }

            byte[] data = File.ReadAllBytes(path);
            if (!TryParseIcon(data, out IconFile? parsed, out error))
            {
                return false;
            }

            icon = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = "读取图标文件失败：" + ex.Message;
            return false;
        }
    }

    public static bool TryParseIcon(byte[] data, out IconFile? icon, out string? error)
    {
        icon = null;
        error = null;

        if (data.Length < 6)
        {
            error = "不是有效的 .ico 图标文件。";
            return false;
        }

        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        if (reserved != 0 || type != 1 || count == 0)
        {
            error = "不是有效的 .ico 图标文件。";
            return false;
        }

        if (count > MaxIconEntries)
        {
            error = "图标文件包含的尺寸过多。";
            return false;
        }

        int directoryEnd = 6 + count * 16;
        if (directoryEnd > data.Length)
        {
            error = "图标目录不完整。";
            return false;
        }

        IconEntry[] entries = new IconEntry[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 6 + i * 16;
            ReadOnlySpan<byte> entry = data.AsSpan(offset, 16);
            byte width = entry[0];
            byte height = entry[1];
            byte colorCount = entry[2];
            byte entryReserved = entry[3];
            ushort planes = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(4));
            ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(entry.Slice(6));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8));
            uint imageOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(12));

            if (entryReserved != 0 || size == 0 || size > MaxIconFileBytes)
            {
                error = "图标条目不合法。";
                return false;
            }

            ulong end = (ulong)imageOffset + size;
            if (imageOffset < (uint)directoryEnd || end > (ulong)data.Length)
            {
                error = "图标位图数据越界。";
                return false;
            }

            byte[] image = new byte[size];
            Buffer.BlockCopy(data, (int)imageOffset, image, 0, (int)size);
            entries[i] = new IconEntry(width, height, colorCount, planes, bitCount, image);
        }

        icon = new IconFile { Data = data, Entries = entries };
        return true;
    }

    public static byte[] Apply(byte[] stub, IconFile icon)
    {
        ArgumentNullException.ThrowIfNull(stub);
        ArgumentNullException.ThrowIfNull(icon);

        if (stub.Length < 2 || stub[0] != (byte)'M' || stub[1] != (byte)'Z')
        {
            throw new InvalidDataException("内置模板不是有效的 Windows 可执行文件。");
        }

        string tempPath = Path.Combine(
            Path.GetTempPath(),
            "coffer-icon-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() + ".exe");

        File.WriteAllBytes(tempPath, stub);
        IntPtr updateHandle = IntPtr.Zero;
        try
        {
            List<(int Id, ushort Lang)> oldGroups;
            List<(int Id, ushort Lang)> oldIcons;
            EnumerateIconResources(tempPath, out oldGroups, out oldIcons);

            updateHandle = BeginUpdateResourceW(tempPath, false);
            if (updateHandle == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法打开程序模板以写入图标资源");
            }

            foreach ((int id, ushort lang) in oldGroups)
            {
                DeleteResourceOrThrow(updateHandle, ResourceTypeGroupIcon, id, lang);
            }

            foreach ((int id, ushort lang) in oldIcons)
            {
                DeleteResourceOrThrow(updateHandle, ResourceTypeIcon, id, lang);
            }

            List<GCHandle> pins = new();
            try
            {
                for (int i = 0; i < icon.Entries.Length; i++)
                {
                    byte[] image = icon.Entries[i].Data;
                    GCHandle pin = GCHandle.Alloc(image, GCHandleType.Pinned);
                    pins.Add(pin);
                    UpdateResourceOrThrow(
                        updateHandle,
                        ResourceTypeIcon,
                        i + 1,
                        0,
                        pin.AddrOfPinnedObject(),
                        (uint)image.Length);
                }

                byte[] group = BuildGroupDirectory(icon.Entries);
                GCHandle groupPin = GCHandle.Alloc(group, GCHandleType.Pinned);
                pins.Add(groupPin);
                UpdateResourceOrThrow(
                    updateHandle,
                    ResourceTypeGroupIcon,
                    1,
                    0,
                    groupPin.AddrOfPinnedObject(),
                    (uint)group.Length);
            }
            finally
            {
                foreach (GCHandle pin in pins)
                {
                    pin.Free();
                }
            }

            if (!EndUpdateResourceW(updateHandle, false))
            {
                int code = Marshal.GetLastWin32Error();
                updateHandle = IntPtr.Zero;
                throw new Win32Exception(code, "写入图标资源失败");
            }

            updateHandle = IntPtr.Zero;
            return File.ReadAllBytes(tempPath);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        finally
        {
            if (updateHandle != IntPtr.Zero)
            {
                EndUpdateResourceW(updateHandle, true);
            }

            try
            {
                File.Delete(tempPath);
            }
            catch (Exception)
            {
                // 临时文件清理失败不影响主流程，系统稍后会回收 %TEMP%
            }
        }
    }

    private static byte[] BuildGroupDirectory(IconEntry[] entries)
    {
        byte[] group = new byte[6 + entries.Length * 14];
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(0), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), (ushort)entries.Length);

        for (int i = 0; i < entries.Length; i++)
        {
            IconEntry entry = entries[i];
            Span<byte> slot = group.AsSpan(6 + i * 14, 14);
            slot[0] = entry.WidthByte;
            slot[1] = entry.HeightByte;
            slot[2] = entry.ColorCount;
            slot[3] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(slot.Slice(4), entry.Planes);
            BinaryPrimitives.WriteUInt16LittleEndian(slot.Slice(6), entry.BitCount);
            BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(8), (uint)entry.Data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(slot.Slice(12), (ushort)(i + 1));
        }

        return group;
    }

    private static void DeleteResourceOrThrow(IntPtr updateHandle, int type, int id, ushort language)
    {
        if (!UpdateResourceW(updateHandle, (IntPtr)type, (IntPtr)id, language, IntPtr.Zero, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法移除模板中的旧图标资源");
        }
    }

    private static void UpdateResourceOrThrow(
        IntPtr updateHandle,
        int type,
        int id,
        ushort language,
        IntPtr data,
        uint size)
    {
        if (!UpdateResourceW(updateHandle, (IntPtr)type, (IntPtr)id, language, data, size))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法写入图标资源");
        }
    }

    private static void EnumerateIconResources(
        string path,
        out List<(int Id, ushort Lang)> groups,
        out List<(int Id, ushort Lang)> icons)
    {
        groups = new List<(int, ushort)>();
        icons = new List<(int, ushort)>();

        IntPtr module = LoadLibraryExW(path, IntPtr.Zero, LoadLibraryAsDataFile);
        if (module == IntPtr.Zero)
        {
            // 不能静默当成“模板里没有旧图标”：否则旧图标组可能残留，资源管理器仍显示旧图标。
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取程序模板的图标资源");
        }

        try
        {
            groups = EnumerateResources(module, (IntPtr)ResourceTypeGroupIcon);
            icons = EnumerateResources(module, (IntPtr)ResourceTypeIcon);
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    private static List<(int Id, ushort Lang)> EnumerateResources(IntPtr module, IntPtr type)
    {
        List<int> ids = new();
        EnumResNameProc nameCallback = (_, _, name, _) =>
        {
            // 只处理数字 ID；字符串命名的图标资源不属于标准应用图标
            if (((long)name >> 16) == 0)
            {
                ids.Add((int)((long)name & 0xFFFF));
            }

            return true;
        };

        EnumResourceNamesW(module, type, nameCallback, IntPtr.Zero);

        List<(int, ushort)> result = new();
        foreach (int id in ids.Distinct())
        {
            int captured = id;
            EnumResLangProc languageCallback = (_, _, _, language, _) =>
            {
                result.Add((captured, language));
                return true;
            };
            EnumResourceLanguagesW(module, type, (IntPtr)id, languageCallback, IntPtr.Zero);
        }

        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BeginUpdateResourceW(
        string pFileName,
        [MarshalAs(UnmanagedType.Bool)] bool bDeleteExistingResources);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateResourceW(
        IntPtr hUpdate,
        IntPtr lpType,
        IntPtr lpName,
        ushort wLanguage,
        IntPtr lpData,
        uint cbData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndUpdateResourceW(
        IntPtr hUpdate,
        [MarshalAs(UnmanagedType.Bool)] bool fDiscard);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(IntPtr hModule);

    private delegate bool EnumResNameProc(IntPtr hModule, IntPtr lpType, IntPtr lpName, IntPtr lParam);

    private delegate bool EnumResLangProc(
        IntPtr hModule,
        IntPtr lpType,
        IntPtr lpName,
        ushort wIDLanguage,
        IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNamesW(
        IntPtr hModule,
        IntPtr lpType,
        EnumResNameProc lpEnumFunc,
        IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceLanguagesW(
        IntPtr hModule,
        IntPtr lpType,
        IntPtr lpName,
        EnumResLangProc lpEnumFunc,
        IntPtr lParam);
}