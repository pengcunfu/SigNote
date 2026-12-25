using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SigNote.Core.Terminal.Services;

/// <summary>
/// 基于 Windows ConPTY（CreatePseudoConsole）的伪终端进程会话。
/// 输出在后台线程读取并通过回调送出，输入排队写入，支持动态调整窗口尺寸。
/// </summary>
public sealed class ConPtySession : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const int StartfUseStdHandles = 0x00000100;
    private const int ProcThreadAttributePseudoConsole = 0x00020016;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly object _gate = new();
    private readonly BlockingCollection<byte[]> _writeQueue = new(new ConcurrentQueue<byte[]>());
    private readonly ManualResetEventSlim _readerDone = new(false);
    private readonly ManualResetEventSlim _processExited = new(false);

    private IntPtr _hpc;
    private IntPtr _inputWrite;
    private IntPtr _outputRead;
    private IntPtr _processHandle;
    private int _processId;
    private int _disposed;
    private int _hasExited;

    public int ProcessId => _processId;

    public bool HasExited => Volatile.Read(ref _hasExited) != 0;

    /// <summary>
    /// 启动伪终端进程。回调在后台线程触发，必须在返回前完成订阅（这里直接作为参数传入）。
    /// </summary>
    public static ConPtySession Start(
        string executable,
        string commandLine,
        string workingDirectory,
        int cols,
        int rows,
        Action<byte[]> onOutput,
        Action<int> onExit)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);
        var session = new ConPtySession();
        try
        {
            session.StartCore(executable, commandLine, workingDirectory, cols, rows, onOutput, onExit);
            return session;
        }
        catch
        {
            session.ReleaseHandles();
            throw;
        }
    }

    private void StartCore(
        string executable,
        string commandLine,
        string workingDirectory,
        int cols,
        int rows,
        Action<byte[]> onOutput,
        Action<int> onExit)
    {
        if (!CreatePipe(out IntPtr inputRead, out IntPtr inputWrite, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "创建终端输入管道失败");
        if (!CreatePipe(out IntPtr outputRead, out IntPtr outputWrite, IntPtr.Zero, 0))
        {
            int error = Marshal.GetLastWin32Error();
            CloseHandle(inputRead);
            CloseHandle(inputWrite);
            throw new Win32Exception(error, "创建终端输出管道失败");
        }

        IntPtr hpc = IntPtr.Zero;
        int hr = CreatePseudoConsole(
            new Coord { X = (short)cols, Y = (short)rows },
            inputRead,
            outputWrite,
            0,
            out hpc);
        if (hr != 0 || hpc == IntPtr.Zero)
        {
            CloseHandle(inputRead);
            CloseHandle(outputWrite);
            CloseHandle(inputWrite);
            CloseHandle(outputRead);
            throw new InvalidOperationException($"创建伪终端失败（HRESULT 0x{hr:X8}）");
        }

        IntPtr attributeList = IntPtr.Zero;
        bool attributeListInitialized = false;
        try
        {
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            if (size == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "初始化伪终端属性列表失败");
            attributeList = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "初始化伪终端属性列表失败");
            attributeListInitialized = true;
            if (!UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    (IntPtr)ProcThreadAttributePseudoConsole,
                    hpc,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "设置伪终端属性失败");
            }

            var startupInfo = new StartupInfoEx();
            startupInfo.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            // 使用空的标准句柄，避免子进程继承宿主（可能是重定向的）标准输入输出，
            // 从而让 ConPTY 为子进程建立控制台标准句柄
            startupInfo.StartupInfo.dwFlags = StartfUseStdHandles;
            startupInfo.LpAttributeList = attributeList;

            if (!CreateProcessW(
                    null,
                    new StringBuilder(commandLine),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    ExtendedStartupInfoPresent,
                    IntPtr.Zero,
                    workingDirectory,
                    ref startupInfo,
                    out ProcessInformation processInfo))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "启动终端进程失败");
            }
            CloseHandle(processInfo.HThread);

            // 子进程创建完成后再关闭传给 CreatePseudoConsole 的管道端，
            // 让伪控制台会话持有自己的引用，并让后续 I/O 能检测到通道关闭
            CloseHandle(inputRead);
            CloseHandle(outputWrite);
            inputRead = IntPtr.Zero;
            outputWrite = IntPtr.Zero;

            _hpc = hpc;
            _inputWrite = inputWrite;
            _outputRead = outputRead;
            _processHandle = processInfo.HProcess;
            _processId = processInfo.DwProcessId;
            hpc = IntPtr.Zero;
            inputWrite = IntPtr.Zero;
            outputRead = IntPtr.Zero;

            var readThread = new Thread(() => ReadLoop(onOutput)) { IsBackground = true, Name = "SigNote.ConPTY.Read" };
            var writeThread = new Thread(WriteLoop) { IsBackground = true, Name = "SigNote.ConPTY.Write" };
            var waitThread = new Thread(() => WaitLoop(onExit)) { IsBackground = true, Name = "SigNote.ConPTY.Wait" };
            readThread.Start();
            writeThread.Start();
            waitThread.Start();
        }
        catch
        {
            if (inputRead != IntPtr.Zero)
                CloseHandle(inputRead);
            if (outputWrite != IntPtr.Zero)
                CloseHandle(outputWrite);
            if (hpc != IntPtr.Zero)
                ClosePseudoConsole(hpc);
            if (inputWrite != IntPtr.Zero)
                CloseHandle(inputWrite);
            if (outputRead != IntPtr.Zero)
                CloseHandle(outputRead);
            throw;
        }
        finally
        {
            if (attributeListInitialized)
                DeleteProcThreadAttributeList(attributeList);
            if (attributeList != IntPtr.Zero)
                Marshal.FreeHGlobal(attributeList);
        }
    }

    private void ReadLoop(Action<byte[]> onOutput)
    {
        try
        {
            byte[] buffer = new byte[8192];
            using var batch = new MemoryStream();
            while (true)
            {
                if (!ReadFile(_outputRead, buffer, (uint)buffer.Length, out uint read, IntPtr.Zero) || read == 0)
                    break;
                batch.Write(buffer, 0, (int)read);

                // 管道中已有后续输出时顺带读走，减少跨进程消息数量
                while (batch.Length < 65536
                       && PeekNamedPipe(_outputRead, IntPtr.Zero, 0, IntPtr.Zero, out uint available, IntPtr.Zero)
                       && available > 0)
                {
                    if (!ReadFile(_outputRead, buffer, (uint)buffer.Length, out read, IntPtr.Zero) || read == 0)
                        break;
                    batch.Write(buffer, 0, (int)read);
                }

                if (batch.Length > 0)
                {
                    byte[] chunk = batch.ToArray();
                    batch.SetLength(0);
                    try
                    {
                        onOutput(chunk);
                    }
                    catch
                    {
                        // 回调异常不影响继续读取
                    }
                }
            }
        }
        catch
        {
            // 读取失败视为会话结束
        }
        finally
        {
            IntPtr handle = _outputRead;
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
            _readerDone.Set();
        }
    }

    private void WriteLoop()
    {
        try
        {
            foreach (byte[] data in _writeQueue.GetConsumingEnumerable())
            {
                int offset = 0;
                while (offset < data.Length)
                {
                    IntPtr handle;
                    lock (_gate)
                    {
                        handle = _inputWrite;
                    }
                    if (handle == IntPtr.Zero)
                        return;
                    int count = Math.Min(4096, data.Length - offset);
                    byte[] slice = offset == 0 && count == data.Length
                        ? data
                        : data.AsSpan(offset, count).ToArray();
                    if (!WriteFile(handle, slice, (uint)count, out uint written, IntPtr.Zero) || written == 0)
                        return;
                    offset += (int)written;
                }
            }
        }
        catch
        {
            // 进程退出后写管道失败忽略
        }
    }

    private void WaitLoop(Action<int> onExit)
    {
        int exitCode = -1;
        try
        {
            WaitForSingleObject(_processHandle, Infinite);
            if (GetExitCodeProcess(_processHandle, out uint code))
                exitCode = unchecked((int)code);
            Volatile.Write(ref _hasExited, 1);
            _processExited.Set();

            // 给读取线程一点时间把进程退出前的最后输出读完，再关闭伪终端
            _readerDone.Wait(300);
            IntPtr hpc;
            lock (_gate)
            {
                hpc = _hpc;
                _hpc = IntPtr.Zero;
            }
            if (hpc != IntPtr.Zero)
                ClosePseudoConsole(hpc);
            _readerDone.Wait(2000);
        }
        catch
        {
            // 收尾失败不影响退出通知
        }
        finally
        {
            try
            {
                _writeQueue.CompleteAdding();
            }
            catch
            {
                // 忽略
            }
            lock (_gate)
            {
                if (_inputWrite != IntPtr.Zero)
                {
                    CloseHandle(_inputWrite);
                    _inputWrite = IntPtr.Zero;
                }
                if (_processHandle != IntPtr.Zero)
                {
                    CloseHandle(_processHandle);
                    _processHandle = IntPtr.Zero;
                }
            }
            try
            {
                onExit(exitCode);
            }
            catch
            {
                // 忽略回调异常
            }
        }
    }

    /// <summary>向终端写入输入字节（UTF-8 编码后的按键 / 粘贴内容），排队异步写出。</summary>
    public void Write(byte[] data)
    {
        if (data.Length == 0 || Volatile.Read(ref _disposed) != 0)
            return;
        try
        {
            _writeQueue.Add(data);
        }
        catch (InvalidOperationException)
        {
            // 会话已结束
        }
    }

    /// <summary>调整伪终端窗口尺寸（列数 / 行数）。</summary>
    public void Resize(int cols, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        lock (_gate)
        {
            if (_hpc == IntPtr.Zero)
                return;
            ResizePseudoConsole(_hpc, new Coord { X = (short)cols, Y = (short)rows });
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            _writeQueue.CompleteAdding();
        }
        catch
        {
            // 忽略
        }

        try
        {
            if (_processId > 0)
            {
                using Process process = Process.GetProcessById(_processId);
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 进程可能已经退出
        }

        // 兜底：进程若迟迟不退出，强制关闭伪终端并终止进程，唤醒等待线程
        _ = Task.Run(() =>
        {
            if (_processExited.Wait(1500))
                return;
            IntPtr hpc;
            lock (_gate)
            {
                hpc = _hpc;
                _hpc = IntPtr.Zero;
            }
            if (hpc != IntPtr.Zero)
                ClosePseudoConsole(hpc);
            IntPtr processHandle;
            lock (_gate)
            {
                processHandle = _processHandle;
            }
            if (processHandle != IntPtr.Zero)
                TerminateProcess(processHandle, 1);
        });
    }

    private void ReleaseHandles()
    {
        lock (_gate)
        {
            if (_hpc != IntPtr.Zero)
            {
                ClosePseudoConsole(_hpc);
                _hpc = IntPtr.Zero;
            }
            if (_inputWrite != IntPtr.Zero)
            {
                CloseHandle(_inputWrite);
                _inputWrite = IntPtr.Zero;
            }
            if (_outputRead != IntPtr.Zero)
            {
                CloseHandle(_outputRead);
                _outputRead = IntPtr.Zero;
            }
            if (_processHandle != IntPtr.Zero)
            {
                CloseHandle(_processHandle);
                _processHandle = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr LpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr HProcess;
        public IntPtr HThread;
        public int DwProcessId;
        public int DwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, uint nSize);

    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        IntPtr hFile,
        [Out] byte[] lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        IntPtr hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(
        IntPtr hNamedPipe,
        IntPtr lpBuffer,
        uint nBufferSize,
        IntPtr lpBytesRead,
        out uint lpTotalBytesAvail,
        IntPtr lpBytesLeftThisMessage);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoEx lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);
}
