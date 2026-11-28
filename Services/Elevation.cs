/*=====================================================================
   StarLaunch · 权限：判断当前身份 + 按需提权 / 降权重启
   ---------------------------------------------------------------------
   2026-11-27 起启动器默认以**普通权限**运行（app.manifest 里
   requestedExecutionLevel = asInvoker）。绝大多数功能（扫描版本、下载、
   启动 Java、读写游戏目录）本来就不需要管理员，默认提权反而带来两个麻烦，
   这个文件负责处理这两种身份之间的切换：

     · 提权后的进程不能再驱动资源管理器 —— 见 ShellLaunch.OpenFolder，
       那边在提权时会跳过 explorer.exe 那条路，并把原因带回网页。

     · WebView2 的内核进程永远跑在普通权限下。在打开了「管理员保护」
       （Administrator Protection）的系统上，提权后的用户和原来的用户
       根本不是同一个，网页内核读不到用户数据目录就会初始化失败，
       表现是白屏或者「无法初始化内嵌浏览器」。这时候的出路是
       以普通权限重新启动自己 —— RestartAsStandardUser()。

   现在还需要管理员的只有「内存优化」里那两步内核调用（清待机列表 /
   限制系统文件缓存），所以反过来也多了一条路：RestartElevated()
   用 ShellExecuteEx 的 runas 动词弹一次 UAC，用户点了「是」才提权。

   为什么降权不能直接 Process.Start 自己：exe 的清单如果写着
   requireAdministrator，任何走 ShellExecute 的启动都会被 AppInfo 再提权
   一次，等于原地打转。真正的降权只能用 CreateProcessAsUser /
   CreateProcessWithTokenW 拿「链接令牌」（TokenLinkedToken，也就是提权前
   的那个普通用户令牌）去开新进程，这条路不经过 AppInfo，不会弹 UAC。
   现在的清单是 asInvoker，所以只有「用户手动以管理员身份运行」时才会走降权。

   注意：Windows 在 CreateProcess 这一层也会检查「目标 exe 的清单要求
   提权、而给的令牌没提权」，这种情况会直接返回 740（请求的操作需要
   提升），所以这条降权路在有些系统上走不通。走不通时把原因原样带回
   界面，唯一可靠的出路是把 app.manifest 改成 asInvoker 再跑。
   =====================================================================*/
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace StarLaunch.Services
{
    /// <summary>一次「重启」尝试的结果。</summary>
    internal readonly struct ElevationResult
    {
        public bool Ok { get; init; }

        /// <summary>失败原因（含 Win32 错误码），成功时为 null。</summary>
        public string? Error { get; init; }

        public static ElevationResult Success() => new ElevationResult { Ok = true };

        public static ElevationResult Failure(string error) => new ElevationResult { Ok = false, Error = error };
    }

    internal static class Elevation
    {
        /* ── Win32 ─────────────────────────────────────────────────── */

        private const uint TokenQuery = 0x0008;
        private const uint SePrivilegeEnabled = 0x00000002;

        private const int TokenElevation = 20;
        private const int TokenLinkedToken = 19;

        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint LogonWithProfile = 0x00000001;

        /// <summary>ShellExecuteEx：拿进程句柄（成功后由我们关掉）且不弹系统错误框。</summary>
        private const uint SeeMaskNoCloseProcess = 0x00000040;
        private const uint SeeMaskFlagNoUi = 0x00000400;
        private const int SwShowNormal = 1;

        /// <summary>Win32 1223：用户在 UAC 对话框上点了「否」。</summary>
        private const int ErrorCancelled = 1223;

        private const string SeAssignPrimaryToken = "SeAssignPrimaryTokenPrivilege";
        private const string SeIncreaseQuota = "SeIncreaseQuotaPrivilege";
        private const string SeImpersonate = "SeImpersonatePrivilege";

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellExecuteInfo
        {
            public int Size;
            public uint Mask;
            public IntPtr Window;
            public string? Verb;
            public string? File;
            public string? Parameters;
            public string? Directory;
            public int Show;
            public IntPtr InstApp;
            public IntPtr IdList;
            public string? Class;
            public IntPtr ClassKey;
            public uint HotKey;
            public IntPtr Icon;
            public IntPtr Process;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint Count;
            public Luid Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string? Reserved;
            public string? Desktop;
            public string? Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2;
            public IntPtr Reserved2Ptr;
            public IntPtr StdInput;
            public IntPtr StdOutput;
            public IntPtr StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(
            IntPtr token, int infoClass, IntPtr buffer, int length, out int returned);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr token, bool disableAll, ref TokenPrivileges newState, int bufferLength,
            IntPtr previousState, IntPtr returnLength);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(
            IntPtr token, string? applicationName, StringBuilder commandLine,
            IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
            uint creationFlags, IntPtr environment, string? currentDirectory,
            ref StartupInfo startupInfo, out ProcessInformation processInformation);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr token, uint logonFlags, string? applicationName, StringBuilder commandLine,
            uint creationFlags, IntPtr environment, string? currentDirectory,
            ref StartupInfo startupInfo, out ProcessInformation processInformation);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr environment);

        [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

        /* ── 状态 ─────────────────────────────────────────────────── */

        /// <summary>当前进程是不是以管理员身份在跑。</summary>
        public static bool IsElevated()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token)) return false;

                IntPtr buffer = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    if (!GetTokenInformation(token, TokenElevation, buffer, sizeof(int), out _)) return false;
                    return Marshal.ReadInt32(buffer) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        /* ── 提权重启 ──────────────────────────────────────────────── */

        /// <summary>
        /// 以管理员身份重新启动自己：走 ShellExecuteEx 的 runas 动词，系统弹一次 UAC。
        /// 用户点「是」之后新实例接管，成功后调用方应该关掉当前进程。
        ///
        /// 这是「按需提权」的主路径 —— 默认普通权限下只有内存优化这类真需要
        /// 管理员的操作才会走到这里，不再让整个启动器背着 UAC 启动。
        /// </summary>
        public static ElevationResult RestartElevated()
        {
            if (IsElevated()) return ElevationResult.Failure("当前已经是管理员权限，不需要再提权。");

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
            {
                return ElevationResult.Failure("取不到启动器自己的路径（Environment.ProcessPath 为空）。");
            }

            var info = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = SeeMaskNoCloseProcess | SeeMaskFlagNoUi,
                Verb = "runas",
                File = exePath,
                Parameters = BuildArguments(),
                Directory = AppContext.BaseDirectory,
                Show = SwShowNormal
            };

            try
            {
                if (!ShellExecuteEx(ref info))
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code == ErrorCancelled)
                    {
                        return ElevationResult.Failure("已取消：没有在 UAC 对话框里确认提权。");
                    }
                    return ElevationResult.Failure("请求管理员权限失败：" + DescribeWin32(code));
                }

                // SEE_MASK_NOCLOSEPROCESS 给了我们进程句柄，用完要关掉，不然泄漏一个句柄
                if (info.Process != IntPtr.Zero) CloseHandle(info.Process);
                return ElevationResult.Success();
            }
            catch (Exception ex)
            {
                return ElevationResult.Failure("请求管理员权限时出错：" + ex.Message);
            }
        }

        /* ── 降权重启 ──────────────────────────────────────────────── */

        /// <summary>
        /// 以普通（未提权）权限重新启动自己，成功后调用方应该关掉当前进程。
        /// 取的是当前令牌的「链接令牌」，也就是 UAC 之前那个用户令牌。
        /// </summary>
        public static ElevationResult RestartAsStandardUser()
        {
            if (!IsElevated()) return ElevationResult.Failure("当前本来就是普通权限，不需要降权。");

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
            {
                return ElevationResult.Failure("取不到启动器自己的路径（Environment.ProcessPath 为空）。");
            }

            IntPtr currentToken = IntPtr.Zero;
            IntPtr linkedToken = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out currentToken))
                {
                    return ElevationResult.Failure("打开自己的访问令牌失败：" + LastError());
                }

                linkedToken = GetLinkedToken(currentToken);
                if (linkedToken == IntPtr.Zero)
                {
                    return ElevationResult.Failure(
                        "拿不到普通权限的令牌（链接令牌不存在）。这台机器可能关掉了 UAC，" +
                        "管理员就是唯一身份，没法降权运行。");
                }

                // CreateProcessAsUser 需要 SeAssignPrimaryToken / SeIncreaseQuota，
                // 提权令牌上这两个权限默认是关的，先打开
                EnablePrivilege(currentToken, SeAssignPrimaryToken);
                EnablePrivilege(currentToken, SeIncreaseQuota);
                EnablePrivilege(currentToken, SeImpersonate);

                // 环境块按普通用户重新生成：管理员保护下提权进程属于另一个用户，
                // 直接继承环境变量会把 %USERPROFILE% 之类的指到管理员那边去。
                if (!CreateEnvironmentBlock(out environment, linkedToken, false)) environment = IntPtr.Zero;

                var startup = new StartupInfo
                {
                    Size = Marshal.SizeOf<StartupInfo>(),
                    Desktop = "winsta0\\default"
                };

                // 命令行：exe 路径带引号，后面接上这次的参数（跳过 argv[0]）
                var commandLine = new StringBuilder(BuildCommandLine(exePath));
                bool started = CreateProcessAsUser(
                    linkedToken, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                    CreateUnicodeEnvironment, environment, AppContext.BaseDirectory,
                    ref startup, out var process);
                string asUserError = started ? string.Empty : LastError();

                if (!started)
                {
                    // 权限可能没开成功，再来一次（两次都失败时错误码以第二次为准）
                    commandLine = new StringBuilder(BuildCommandLine(exePath));
                    started = CreateProcessAsUser(
                        linkedToken, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        CreateUnicodeEnvironment, environment, AppContext.BaseDirectory,
                        ref startup, out process);
                    if (!started) asUserError = LastError();
                }

                // 第三种方式：只需要 SeImpersonate，权限上更容易过
                string withTokenError = string.Empty;
                if (!started)
                {
                    commandLine = new StringBuilder(BuildCommandLine(exePath));
                    started = CreateProcessWithTokenW(
                        linkedToken, LogonWithProfile, null, commandLine,
                        CreateUnicodeEnvironment, environment, AppContext.BaseDirectory,
                        ref startup, out process);
                    if (!started) withTokenError = LastError();
                }

                if (!started)
                {
                    return ElevationResult.Failure(
                        "以普通权限启动新实例失败。\nCreateProcessAsUser：" + asUserError +
                        "\nCreateProcessWithTokenW：" + withTokenError);
                }

                CloseHandle(process.Thread);
                CloseHandle(process.Process);
                return ElevationResult.Success();
            }
            catch (Exception ex)
            {
                return ElevationResult.Failure("以普通权限启动新实例时出错：" + ex.Message);
            }
            finally
            {
                if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
                if (linkedToken != IntPtr.Zero) CloseHandle(linkedToken);
                if (currentToken != IntPtr.Zero) CloseHandle(currentToken);
            }
        }

        /// <summary>取当前令牌的链接令牌（提权前的那个）；失败返回 Zero。</summary>
        private static IntPtr GetLinkedToken(IntPtr token)
        {
            IntPtr buffer = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                if (!GetTokenInformation(token, TokenLinkedToken, buffer, IntPtr.Size, out _)) return IntPtr.Zero;
                return Marshal.ReadIntPtr(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>打开当前令牌上的一个权限。失败不抛异常，只是这条路走不通。</summary>
        private static void EnablePrivilege(IntPtr token, string name)
        {
            try
            {
                if (!LookupPrivilegeValue(null, name, out var luid)) return;

                var state = new TokenPrivileges
                {
                    Count = 1,
                    Luid = luid,
                    Attributes = SePrivilegeEnabled
                };

                AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception)
            {
                // 拿不到这个权限就算了，调用方还有第二种方式
            }
        }

        /// <summary>拼出完整的命令行：exe 带引号 + 原样保留本次启动的参数。</summary>
        private static string BuildCommandLine(string exePath)
        {
            var line = new StringBuilder();
            line.Append('"').Append(exePath).Append('"');

            string? arguments = BuildArguments();
            if (!string.IsNullOrEmpty(arguments)) line.Append(' ').Append(arguments);

            return line.ToString();
        }

        /// <summary>
        /// 本次启动的参数（跳过 argv[0]），拼成一行给 ShellExecuteEx 用。
        /// 带空格的参数补引号；本来就有引号的（网页传来的路径）不再套一层。
        /// </summary>
        private static string? BuildArguments()
        {
            var line = new StringBuilder();
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                if (line.Length > 0) line.Append(' ');

                string arg = args[i] ?? string.Empty;
                // 已经是带引号的（比如网页传来的路径）就不再套一层
                if (arg.Contains(' ') && !arg.StartsWith("\"", StringComparison.Ordinal))
                {
                    line.Append('"').Append(arg.Replace("\"", "\\\"")).Append('"');
                }
                else
                {
                    line.Append(arg);
                }
            }

            return line.Length == 0 ? null : line.ToString();
        }

        private static string LastError()
        {
            // 必须用 Marshal.GetLastWin32Error()：P/Invoke 声明了 SetLastError=true，
            // 错误码由运行时缓存，再调一次 kernel32!GetLastError 未必还读得到。
            return DescribeWin32(Marshal.GetLastWin32Error());
        }

        /// <summary>把 Win32 错误码翻成「消息（Win32 码）」，给界面看得懂的失败原因。</summary>
        private static string DescribeWin32(int code)
        {
            string message;
            try
            {
                message = new Win32Exception(code).Message;
            }
            catch (Exception)
            {
                message = "未知错误";
            }
            return message + "（Win32 " + code + "）";
        }
    }
}
