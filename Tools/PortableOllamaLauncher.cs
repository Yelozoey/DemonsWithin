using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

internal static class PortableOllamaLauncher
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            using (var instance = new Mutex(false, @"Local\DemonsWithin.Playtest.Launcher"))
            {
                try
                {
                    if (!instance.WaitOne(0))
                        return 0;
                }
                catch (AbandonedMutexException)
                {
                    // The previous launcher exited unexpectedly. This thread owns the mutex now.
                }

                try { return Run(args); }
                finally { instance.ReleaseMutex(); }
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "心魔启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string gamePath = Path.Combine(root, "Game", "DemonsWithin.exe");
        string ollamaPath = Path.Combine(root, "Ollama", "ollama.exe");
        string models = Path.Combine(root, "Ollama", "models");
        if (!File.Exists(gamePath))
            throw new IOException("请先解压整个内测包，再运行启动心魔.exe。");

        string logFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DemonsWithin", "OfflineLauncher");
        Directory.CreateDirectory(logFolder);
        string logPath = Path.Combine(logFolder, "launch-" + Process.GetCurrentProcess().Id + ".log");
        bool cpuOnly = args.Contains("--cpu");
        int port = ReserveLoopbackPort();
        string host = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        using (var log = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true })
        {
            Process server = null;
            OwnedProcessJob job = null;
            bool readingOutput = false, readingError = false;
            try
            {
                var serverInfo = new ProcessStartInfo(ollamaPath, "serve")
                {
                    WorkingDirectory = Path.GetDirectoryName(ollamaPath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                serverInfo.EnvironmentVariables["OLLAMA_HOST"] = host;
                serverInfo.EnvironmentVariables["OLLAMA_MODELS"] = models;
                serverInfo.EnvironmentVariables["OLLAMA_NO_CLOUD"] = "1";
                serverInfo.EnvironmentVariables["OLLAMA_NOPRUNE"] = "1";
                serverInfo.EnvironmentVariables["OLLAMA_VULKAN"] = cpuOnly ? "0" : "1";
                serverInfo.EnvironmentVariables["OLLAMA_IGPU_ENABLE"] = "0";
                serverInfo.EnvironmentVariables["OLLAMA_CONTEXT_LENGTH"] = "2048";
                serverInfo.EnvironmentVariables["OLLAMA_NUM_PARALLEL"] = "1";
                serverInfo.EnvironmentVariables["OLLAMA_MAX_LOADED_MODELS"] = "1";
                serverInfo.EnvironmentVariables["OLLAMA_KEEP_ALIVE"] = "-1";
                serverInfo.EnvironmentVariables["NO_PROXY"] = "127.0.0.1,localhost";

                try
                {
                    if (!File.Exists(ollamaPath) || !Directory.Exists(models))
                        throw new Win32Exception(2, "Bundled model unavailable. Starting with local behavior.");
                    job = new OwnedProcessJob();
                    server = Process.Start(serverInfo);
                    job.Attach(server);
                    server.OutputDataReceived += (sender, line) => WriteLine(log, line.Data);
                    server.ErrorDataReceived += (sender, line) => WriteLine(log, line.Data);
                    server.BeginOutputReadLine();
                    readingOutput = true;
                    server.BeginErrorReadLine();
                    readingError = true;
                    WriteLine(log, "Bundled Ollama PID " + server.Id + " on " + host);
                }
                catch (Win32Exception error)
                {
                    WriteLine(log, error.Message);
                    if (server != null && !server.HasExited)
                        server.Kill();
                }

                string gameArgs = string.Join(" ", args.Where(arg => arg != "--cpu").Select(QuoteArgument));
                var gameInfo = new ProcessStartInfo(gamePath, gameArgs)
                {
                    WorkingDirectory = Path.GetDirectoryName(gamePath),
                    UseShellExecute = false
                };
                gameInfo.EnvironmentVariables["DEMONS_BUNDLED_OLLAMA_PORT"] = port.ToString(CultureInfo.InvariantCulture);
                gameInfo.EnvironmentVariables["DEMONS_BUNDLED_CPU"] = cpuOnly ? "1" : "0";
                // Keep a demo session isolated from earlier developer playtest settings.
                // Only an explicitly configured test launcher may opt into reporting.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DEMONS_TELEMETRY_CONFIG")))
                    gameInfo.EnvironmentVariables["DEMONS_TELEMETRY_CONFIG"] = Path.Combine(root, "demons-demo-telemetry.json");
                using (var game = Process.Start(gameInfo))
                {
                    WriteLine(log, "Game PID " + game.Id);
                    game.WaitForExit();
                    return game.ExitCode;
                }
            }
            finally
            {
                if (job != null)
                    job.Dispose();
                if (server != null)
                {
                    if (server.WaitForExit(2000))
                        server.WaitForExit();
                    else
                    {
                        if (readingOutput)
                            server.CancelOutputRead();
                        if (readingError)
                            server.CancelErrorRead();
                    }
                    server.Dispose();
                }
            }
        }
    }

    private static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static void WriteLine(StreamWriter log, string value)
    {
        if (value == null)
            return;
        lock (log)
            log.WriteLine(value);
    }

    private static string QuoteArgument(string value)
    {
        var quoted = new StringBuilder().Append('"');
        int slashes = 0;
        foreach (char character in value)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }
            if (character == '"')
                quoted.Append('\\', slashes + 1);
            quoted.Append('\\', slashes);
            quoted.Append(character);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    private sealed class OwnedProcessJob : IDisposable
    {
        private readonly SafeFileHandle handle;

        public OwnedProcessJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid)
                throw LastError();
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits))))
            {
                var error = LastError();
                handle.Dispose();
                throw error;
            }
        }

        public void Attach(Process process)
        {
            if (!AssignProcessToJobObject(handle, process.Handle))
                throw LastError();
        }

        public void Dispose() { handle.Dispose(); }

        private static Win32Exception LastError() { return new Win32Exception(Marshal.GetLastWin32Error()); }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long ProcessTime, JobTime;
            public uint LimitFlags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr PerProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    }
}

