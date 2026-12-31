using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UnityTimeTracker.Services;

public static class Win32Helper
{
    [StructLayout(LayoutKind.Sequential)]
    public struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool DestroyIcon(IntPtr handle);

    public static uint GetIdleTimeMilliseconds()
    {
        var lii = new LASTINPUTINFO();
        lii.cbSize = (uint)Marshal.SizeOf(lii);
        if (GetLastInputInfo(ref lii))
        {
            uint envTicks = unchecked((uint)Environment.TickCount);
            return envTicks - lii.dwTime;
        }
        return 0;
    }

    public static (int ProcessId, string ProcessName, string WindowTitle) GetForegroundProcessInfo()
    {
        try
        {
            var hWnd = GetForegroundWindow();
            if (hWnd == IntPtr.Zero)
            {
                return (0, string.Empty, string.Empty);
            }

            GetWindowThreadProcessId(hWnd, out uint processId);
            if (processId == 0)
            {
                return (0, string.Empty, string.Empty);
            }

            string windowTitle = string.Empty;
            int length = GetWindowTextLength(hWnd);
            if (length > 0)
            {
                var sb = new StringBuilder(length + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                windowTitle = sb.ToString();
            }

            string processName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)processId);
                processName = proc.ProcessName + ".exe";
            }
            catch
            {
            }

            return ((int)processId, processName, windowTitle);
        }
        catch
        {
            return (0, string.Empty, string.Empty);
        }
    }
}
