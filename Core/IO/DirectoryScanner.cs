namespace Coffer.Core.IO;

/// <summary>
/// 递归枚举目录下的文件与非联接点子目录。
/// 目录联接（junction）、符号链接等重解析点目录不跟随：它们可能指向源目录内部造成重复收录，
/// 指向祖先造成无限递归或路径过长，或指向源目录之外把无关文件打进包。
/// 源目录本身即使位于联接点上也照常枚举其内容。
/// </summary>
internal static class DirectoryScanner
{
    public static void Scan(string root, out List<string> files, out List<string> directories)
    {
        files = new List<string>();
        directories = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            files.AddRange(Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly));
            foreach (string sub in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(sub);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // 枚举期间被删除的目录直接忽略，交给后续正常流程
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                directories.Add(sub);
                pending.Push(sub);
            }
        }
    }
}