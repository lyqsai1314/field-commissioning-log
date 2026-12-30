using System;
using System.Diagnostics;
using System.IO;

namespace FieldCommissioningLog.Helpers
{
    /// <summary>本地 Shell 辅助：打开目录 / 在资源管理器中定位文件 / 用系统默认程序打开文件。</summary>
    public static class ShellHelper
    {
        public static void OpenFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new DirectoryNotFoundException("目录不存在：" + dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }

        public static void RevealFile(string file)
        {
            if (string.IsNullOrEmpty(file)) throw new FileNotFoundException("文件路径为空。");
            if (File.Exists(file))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true });
                return;
            }
            string dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                OpenFolder(dir);
                return;
            }
            throw new FileNotFoundException("文件及其所在目录不存在：" + file);
        }

        public static void OpenFile(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) throw new FileNotFoundException("文件不存在：" + file);
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
    }
}
