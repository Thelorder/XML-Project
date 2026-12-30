using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Dialog
{
    // Resolves where the Kokoro-82M model lives on disk, converts non-ASCII paths for native C libraries,
    // and extracts downloaded .tar.bz2 archives using Windows' built-in tar.exe.
    public static class KokoroPaths
    {
        public const string DefaultModelName = "kokoro-multi-lang-v1_0";

        public static string InstallRoot => Path.Combine(Application.persistentDataPath, "tts");

        public static string DefaultModelDir(GameSettings settings)
        {
            string name = string.IsNullOrWhiteSpace(settings?.KokoroModel) ? DefaultModelName : settings.KokoroModel.Trim();
            return Path.Combine(InstallRoot, name);
        }

        public static string BundledModelDir(GameSettings settings)
        {
            string name = string.IsNullOrWhiteSpace(settings?.KokoroModel) ? DefaultModelName : settings.KokoroModel.Trim();
            return Path.Combine(Application.streamingAssetsPath, "Dialog", "Tts", name);
        }

        // Looks in persistentDataPath/tts first (ASCII-safe on standard Windows installs and where SetupUI
        // downloads the model), then falls back to StreamingAssets/Dialog/Tts for pre-bundled builds.
        public static string FindInstalledModelDir(GameSettings settings)
        {
            string preferred = DefaultModelDir(settings);
            if (KokoroCatalog.IsModelInstalled(preferred))
                return preferred;

            string bundled = BundledModelDir(settings);
            if (KokoroCatalog.IsModelInstalled(bundled))
                return bundled;

            foreach (string root in new[] { InstallRoot, Path.Combine(Application.streamingAssetsPath, "Dialog", "Tts") })
            {
                if (!Directory.Exists(root))
                    continue;
                if (KokoroCatalog.IsModelInstalled(root))
                    return root;
                foreach (string sub in Directory.GetDirectories(root))
                {
                    if (KokoroCatalog.IsModelInstalled(sub))
                        return sub;
                }
            }
            return null;
        }

        public static bool IsInstalled(GameSettings settings)
        {
            return FindInstalledModelDir(settings) != null;
        }

        // Native eSpeak-NG inside sherpa-onnx can fail on Windows paths with Cyrillic or other non-ASCII characters.
        // Converts existing paths to Windows 8.3 ASCII short paths when needed.
        public static string ToNativePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (path.Any(ch => ch > 127))
            {
                var sb = new StringBuilder(512);
                uint len = GetShortPathNameW(path, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity)
                    return sb.ToString();
            }
#endif
            return path;
        }

        // Extracts a .tar.bz2 archive using Windows 10/11's built-in bsdtar (tar.exe).
        public static bool ExtractTarBz2(string archivePath, string destinationDir, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(destinationDir);
                var psi = new ProcessStartInfo("tar.exe", $"-xf \"{archivePath}\" -C \"{destinationDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "Could not start tar.exe.";
                        return false;
                    }
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit();
                    if (proc.ExitCode != 0)
                    {
                        error = string.IsNullOrWhiteSpace(stderr) ? $"tar.exe exited with code {proc.ExitCode}." : stderr.Trim();
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        static bool nativePreloaded;

        // Windows 11 ships an older onnxruntime.dll (v1.17) in System32. Preloading our bundled
        // onnxruntime.dll by full path ensures sherpa-onnx-c-api.dll binds to our matching runtime
        // instead of the older system DLL.
        public static void EnsureNativeLibrariesLoaded()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (nativePreloaded)
                return;
            nativePreloaded = true;

            string[] searchDirs =
            {
                Path.Combine(Application.dataPath, "Plugins", "x86_64"),
                Path.Combine(Application.dataPath, "Plugins"),
            };
            foreach (string dir in searchDirs)
            {
                string ort = Path.Combine(dir, "onnxruntime.dll");
                string api = Path.Combine(dir, "sherpa-onnx-c-api.dll");
                if (File.Exists(ort))
                    LoadLibraryW(ort);
                if (File.Exists(api))
                {
                    LoadLibraryW(api);
                    break;
                }
            }
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetShortPathNameW(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string lpLibFileName);
#endif
    }
}
