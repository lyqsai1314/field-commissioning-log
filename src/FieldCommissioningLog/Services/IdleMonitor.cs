using System;
using System.Runtime.InteropServices;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// Win32 GetLastInputInfo 全局空闲检测。
    /// 使用无符号回绕安全的差值算法：unchecked((uint)Environment.TickCount - dwTime)，
    /// 避免 49.7 天 TickCount 回绕产生误判。
    /// </summary>
    public static class IdleMonitor
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        /// <summary>返回系统全局空闲毫秒数；API 失败时返回 0（不触发锁屏）。</summary>
        public static uint GetIdleMilliseconds()
        {
            var lii = new LASTINPUTINFO();
            lii.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            if (!GetLastInputInfo(ref lii)) return 0;
            return unchecked((uint)Environment.TickCount - lii.dwTime);
        }
    }
}
