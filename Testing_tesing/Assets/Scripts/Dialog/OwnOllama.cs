using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Dialog
{
    // An Ollama that belongs to the game, with the settings for a graphics card with little memory (settings.xml,
    // <SmallCard>). It uses the installed program and its models, on a port of its own, so the player's own
    // Ollama stays as it is. Windows ends it together with the game, even if the game crashes.
    public class OwnOllama : IDisposable
    {
        public const string LogName = "ollama.log";

        public string Url { get; private set; }
        public bool IsRunning => process != null && !process.HasExited;

        // How much of the model is on the graphics card, "35/43"; null = not known. /api/ps does not say it
        // correctly for a model with a helper model.
        public string Layers { get; private set; }

        // llama.cpp says it for the model and then for its helper model, which has only a few.
        static readonly Regex OffloadedLayers = new Regex(@"offloaded (\d+/(\d+)) layers to GPU");
        readonly object logLock = new object();
        int mostLayers;
        Process process;
        IntPtr job;
        StreamWriter log;

        // A card that is not recognised counts as small. That does no harm: a model that fits is still loaded whole.
        public static bool IsNeeded(GameSettings settings)
        {
            return settings.SmallCard != null && SetupUI.IsOurOllama(settings)
                && SystemInfo.graphicsMemorySize < settings.SmallCard.UnderMegabytes;
        }

        // null = it could not be started; the player's own Ollama has to do.
        public static OwnOllama Start(SmallCardSettings settings)
        {
            string app = SetupUI.FindOllama();
            string program = app == null ? null : Path.Combine(Path.GetDirectoryName(app), "ollama.exe");
            if (program == null || !File.Exists(program))
                return null;
            var ollama = new OwnOllama();
            try
            {
                ollama.Launch(program, settings);
                return ollama;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Ollama] The game's own Ollama could not be started: {e.Message}");
                ollama.Dispose();
                return null;
            }
        }

        void Launch(string program, SmallCardSettings settings)
        {
            string address = "127.0.0.1:" + FreePort();
            Url = "http://" + address;
            var start = new ProcessStartInfo(program, "serve")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (var variable in settings.Environment(address))
                start.EnvironmentVariables[variable.Key] = variable.Value;
            OpenLog();
            process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, line) => Write(line.Data);
            process.ErrorDataReceived += (_, line) => Write(line.Data);
            process.Start();
            // Before it starts the program that holds the model, so that this one belongs to the job too.
            job = EndWithGame(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        public void Dispose()
        {
            // Closing the job ends everything in it.
            if (job != IntPtr.Zero)
                CloseHandle(job);
            job = IntPtr.Zero;
            try
            {
                if (IsRunning)
                    process.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
            {
                // It ended by itself in the meantime.
            }
            process?.Dispose();
            process = null;
            lock (logLock)
            {
                log?.Dispose();
                log = null;
            }
        }

        static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        // What Ollama reports, for finding out why it is slow on somebody's computer: "offloaded 35/43 layers to
        // GPU". Nothing that is said in the game is in it.
        void OpenLog()
        {
            try
            {
                log = new StreamWriter(Path.Combine(Application.persistentDataPath, LogName), false) { AutoFlush = true };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("[Ollama] " + e.Message);
            }
        }

        // Its output has to be read even without a log, or it stops at some point and waits.
        void Write(string line)
        {
            lock (logLock)
            {
                if (line == null)
                    return;
                log?.WriteLine(line);
                Match offloaded = OffloadedLayers.Match(line);
                if (offloaded.Success && int.Parse(offloaded.Groups[2].Value) >= mostLayers)
                {
                    mostLayers = int.Parse(offloaded.Groups[2].Value);
                    Layers = offloaded.Groups[1].Value;
                }
            }
        }

        // ---------- Windows ----------

        // Puts the program into a job that Windows ends when the game's handle to it is closed.
        static IntPtr EndWithGame(Process process)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = KillOnClose;
            int size = Marshal.SizeOf<ExtendedLimits>();
            if (job != IntPtr.Zero && SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)size)
                && AssignProcessToJobObject(job, process.Handle))
                return job;
            int error = Marshal.GetLastWin32Error();
            if (job != IntPtr.Zero)
                CloseHandle(job);
            // Without it, Ollama would go on after a crash and keep the graphics card's memory.
            throw new InvalidOperationException("no job object, Windows error " + error);
#else
            return IntPtr.Zero;
#endif
        }

        const uint KillOnClose = 0x2000;
        const int ExtendedLimitInformation = 9;

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr security, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseHandle(IntPtr handle);
    }
}
