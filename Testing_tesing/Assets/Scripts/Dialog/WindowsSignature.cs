using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Dialog
{
    // Asks Windows who signed a program. Used before the game starts an installer it has downloaded.
    public static class WindowsSignature
    {
        // The name in the signature, or null if there is none, Windows does not trust it, or the file was
        // changed after it was signed. Reads the whole file, so not on the main thread.
        public static string SignerOf(string path)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            IntPtr file = IntPtr.Zero;
            var data = new TrustData();
            Guid action = GenericVerify;
            try
            {
                var info = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = path };
                file = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
                Marshal.StructureToPtr(info, file, false);
                data.Size = (uint)Marshal.SizeOf<TrustData>();
                data.UiChoice = NoUi;
                data.UnionChoice = ChooseFile;
                data.File = file;
                data.StateAction = Verify;
                if (WinVerifyTrust(NoWindow, ref action, ref data) != 0)
                    return null;

                IntPtr signer = WTHelperGetProvSignerFromChain(WTHelperProvDataFromStateData(data.State), 0, false, 0);
                IntPtr entry = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
                if (entry == IntPtr.Zero)
                    return null;
                // CRYPT_PROVIDER_CERT: its size, then the certificate.
                IntPtr certificate = Marshal.ReadIntPtr(entry, IntPtr.Size);
                var name = new StringBuilder(256);
                return CertGetNameString(certificate, SimpleName, 0, IntPtr.Zero, name, name.Capacity) > 1 ? name.ToString() : null;
            }
            finally
            {
                if (data.State != IntPtr.Zero)
                {
                    data.StateAction = Close;
                    WinVerifyTrust(NoWindow, ref action, ref data);
                }
                if (file != IntPtr.Zero)
                {
                    Marshal.DestroyStructure<FileInfo>(file);
                    Marshal.FreeHGlobal(file);
                }
            }
#else
            return null;
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        // WINTRUST_ACTION_GENERIC_VERIFY_V2
        static readonly Guid GenericVerify = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        static readonly IntPtr NoWindow = new IntPtr(-1);
        const uint NoUi = 2, ChooseFile = 1, Verify = 1, Close = 2, SimpleName = 4;

        // WINTRUST_FILE_INFO
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfo
        {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] public string Path;
            public IntPtr Handle;
            public IntPtr KnownSubject;
        }

        // WINTRUST_DATA
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint Size;
            public IntPtr PolicyCallback;
            public IntPtr SipClient;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr State;
            public IntPtr UrlReference;
            public uint Flags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll")]
        static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint signer, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);
        [DllImport("wintrust.dll")]
        static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificate);
        [DllImport("crypt32.dll", CharSet = CharSet.Unicode)]
        static extern uint CertGetNameString(IntPtr certificate, uint type, uint flags, IntPtr typePara, StringBuilder name, int size);
#endif
    }
}
