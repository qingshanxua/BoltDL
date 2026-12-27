// 程序是 Windows 子系统（WinExe）：双击启动界面时不闪黑窗口。
// 命令行模式下要把输出接回调用者的终端：
//   * stdout 已被重定向（管道 / 文件 / 测试脚本）→ 句柄本身有效，什么都不用做；
//   * 直接在终端里运行 → 没有控制台，AttachConsole(父进程) 借用调用者的终端。

using System.Runtime.InteropServices;
using System.Text;

namespace BoltDL;

internal static class CliConsole
{
    private const int ATTACH_PARENT_PROCESS = -1;
    private const int STD_OUTPUT_HANDLE = -11;

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr h);

    public static void Attach()
    {
        var h = GetStdHandle(STD_OUTPUT_HANDLE);
        if (h != IntPtr.Zero && h != new IntPtr(-1) && GetFileType(h) != 0) return;   // 已重定向
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return;                            // 从资源管理器启动：无处可写

        var enc = Console.OutputEncoding;
        var stdout = new StreamWriter(Console.OpenStandardOutput(), enc) { AutoFlush = true };
        Console.SetOut(stdout);
        Console.SetError(new StreamWriter(Console.OpenStandardError(), enc) { AutoFlush = true });
        Console.WriteLine();   // 终端提示符已经打印过了，先换行
    }
}
