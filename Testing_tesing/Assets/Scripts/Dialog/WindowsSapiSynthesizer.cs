using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Threading;

namespace Dialog
{
    // In-process Windows SAPI5 text-to-speech synthesizer.
    // Enumerates installed Windows voices (OneCore and Desktop) and renders speech to
    // 22050 Hz mono float[] PCM on a dedicated COM thread so Unity's AudioSource can play it.
    public sealed class WindowsSapiSynthesizer : ITtsSynthesizer
    {
        public const int SampleRate = 22050;

        public string EngineName => "Windows SAPI5";
        public IReadOnlyList<TtsVoiceInfo> Voices => voices;
        public bool HasVoices => voices.Count > 0;
        public bool RuntimeFailed => false;

        readonly List<TtsVoiceInfo> voices = new List<TtsVoiceInfo>();
        readonly ConcurrentQueue<SynthJob> jobQueue = new ConcurrentQueue<SynthJob>();
        readonly ConcurrentQueue<SynthesizedClip> readyClips = new ConcurrentQueue<SynthesizedClip>();
        readonly AutoResetEvent jobSignal = new AutoResetEvent(false);
        readonly ManualResetEventSlim initDone = new ManualResetEventSlim(false);

        Thread worker;
        volatile bool stopping;
        volatile int activeGeneration;
        string initError;

        struct SynthJob
        {
            public int Generation;
            public string VoiceId;
            public string Text;
            public int Rate;
            public int Pitch;
            public int Volume;
            public float PauseBeforeSeconds;
            public float PauseAfterSeconds;
        }

        public WindowsSapiSynthesizer()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            worker = new Thread(WorkerLoop)
            {
                Name = "Dialog-SAPI-TTS",
                IsBackground = true
            };
            worker.Start();
            initDone.Wait(3000);
#endif
        }

        public string InitError => initError;

        // Picks the best unique installed voice for a character based on <Voice> preferences,
        // language, and gender. Tracks used base names so two female characters pick distinct
        // voice actors when more than one female voice is installed.
        public TtsVoiceInfo ResolveVoice(CharacterDefinition character, ISet<string> usedBaseNames)
        {
            if (voices.Count == 0)
                return null;

            string lang = character?.Language ?? "en";
            List<TtsVoiceInfo> langMatches = voices.Where(v => MatchesLanguage(v, lang)).ToList();
            List<TtsVoiceInfo> pool = langMatches.Count > 0 ? langMatches : voices;

            VoiceProfile profile = character?.Voice ?? new VoiceProfile();

            // 1. Explicit preferred names in priority order from character XML.
            foreach (string pref in profile.PreferredVoices)
            {
                TtsVoiceInfo match = pool.FirstOrDefault(v =>
                    ContainsIgnoreCase(v.Name, pref) || ContainsIgnoreCase(v.Description, pref));
                if (match != null)
                {
                    usedBaseNames?.Add(BaseVoiceName(match.Name));
                    return match;
                }
            }

            // 2. Match requested gender, preferring a voice actor not yet assigned to another character.
            if (!string.IsNullOrEmpty(profile.Gender) && !profile.Gender.Equals("neutral", StringComparison.OrdinalIgnoreCase))
            {
                List<TtsVoiceInfo> genderPool = pool
                    .Where(v => v.Gender.Equals(profile.Gender, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (genderPool.Count > 0)
                {
                    TtsVoiceInfo unused = genderPool.FirstOrDefault(v => usedBaseNames == null || !usedBaseNames.Contains(BaseVoiceName(v.Name)));
                    TtsVoiceInfo chosen = unused ?? genderPool[0];
                    usedBaseNames?.Add(BaseVoiceName(chosen.Name));
                    return chosen;
                }
            }

            // 3. Fallback to any unused voice in the language pool.
            TtsVoiceInfo anyUnused = pool.FirstOrDefault(v => usedBaseNames == null || !usedBaseNames.Contains(BaseVoiceName(v.Name)));
            TtsVoiceInfo fallback = anyUnused ?? pool[0];
            usedBaseNames?.Add(BaseVoiceName(fallback.Name));
            return fallback;
        }

        public void Enqueue(int generation, TtsVoiceInfo voice, SpeechDelivery delivery, VoiceProfile profile, int volume)
        {
            VoiceProfile p = profile ?? new VoiceProfile();
            float baseSpeed = p.Speed > 0f ? p.Speed : 1f;
            float deltaSpeed = delivery.Speed > 0f ? delivery.Speed - baseSpeed : 0f;
            int adjustedRate = p.Rate + (int)Math.Round(deltaSpeed * 12f);
            int adjustedPitch = p.Pitch + (int)Math.Round(delivery.PitchSemitones * 2f);
            float volumeScale = delivery.VolumeScale > 0f ? delivery.VolumeScale : 1f;
            int adjustedVolume = (int)Math.Round(volume * volumeScale);
            Enqueue(generation, voice, delivery.SpokenText, adjustedRate, adjustedPitch, adjustedVolume,
                delivery.PauseBeforeSeconds, delivery.PauseAfterSeconds);
        }

        public void Enqueue(int generation, TtsVoiceInfo voice, string text, int rate, int pitch, int volume,
            float pauseBeforeSeconds = 0f, float pauseAfterSeconds = 0f)
        {
            if (stopping || !HasVoices || string.IsNullOrWhiteSpace(text))
                return;

            jobQueue.Enqueue(new SynthJob
            {
                Generation = generation,
                VoiceId = voice?.Id,
                Text = text.Trim(),
                Rate = Math.Max(-10, Math.Min(10, rate)),
                Pitch = Math.Max(-10, Math.Min(10, pitch)),
                Volume = Math.Max(0, Math.Min(100, volume)),
                PauseBeforeSeconds = Math.Max(0f, pauseBeforeSeconds),
                PauseAfterSeconds = Math.Max(0f, pauseAfterSeconds),
            });
            jobSignal.Set();
        }

        public void CancelPending(int newGeneration)
        {
            activeGeneration = newGeneration;
            while (jobQueue.TryDequeue(out _)) { }
            while (readyClips.TryDequeue(out _)) { }
        }

        public bool TryDequeueClip(out SynthesizedClip clip)
        {
            return readyClips.TryDequeue(out clip);
        }

        public bool HasPendingWork
        {
            get { return !jobQueue.IsEmpty || !readyClips.IsEmpty; }
        }

        public void Dispose()
        {
            if (stopping)
                return;
            stopping = true;
            activeGeneration++;
            while (jobQueue.TryDequeue(out _)) { }
            while (readyClips.TryDequeue(out _)) { }
            jobSignal.Set();
            if (worker != null && worker.IsAlive)
                worker.Join(1000);
            jobSignal.Dispose();
            initDone.Dispose();
        }

        static string BaseVoiceName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            return name.Replace(" Desktop", "").Trim().ToLowerInvariant();
        }

        static bool ContainsIgnoreCase(string haystack, string needle)
        {
            return !string.IsNullOrEmpty(haystack) && !string.IsNullOrEmpty(needle) &&
                   haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool MatchesLanguage(TtsVoiceInfo v, string lang)
        {
            if (string.IsNullOrEmpty(lang) || lang.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return (!string.IsNullOrEmpty(v.Language) && v.Language.EndsWith("09", StringComparison.OrdinalIgnoreCase)) ||
                       ContainsIgnoreCase(v.Description, "English");
            }
            return ContainsIgnoreCase(v.Description, lang);
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        static readonly Guid CLSID_SpVoice = new Guid("96749377-3391-11D2-9EE3-00C04F797396");
        static readonly Guid IID_ISpVoice = new Guid("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
        static readonly Guid CLSID_SpObjectTokenCategory = new Guid("A910187F-0C7A-45AC-92CC-59EDAFB77B53");
        static readonly Guid IID_ISpObjectTokenCategory = new Guid("2D3D3845-39AF-4850-BBF9-40B49780011D");
        static readonly Guid CLSID_SpStream = new Guid("715D9C59-4442-11D2-9605-00C04F8EE628");
        static readonly Guid IID_ISpStream = new Guid("12E3CCA9-7518-44C5-A5E7-BA5A79CB929E");
        static readonly Guid SPDFID_WaveFormatEx = new Guid("C31ADBAE-527F-4FF5-A230-F62BB61FF70C");

        const uint COINIT_APARTMENTTHREADED = 0x2;
        const uint CLSCTX_ALL = 1 | 4 | 16;
        const uint SPF_IS_XML = 8;
        const ushort SPEI_VISEME = 8;
        const ulong SPFEI_FLAGCHECK = (1UL << 30) | (1UL << 33);
        const ulong SPFEI_VISEME = (1UL << SPEI_VISEME) | SPFEI_FLAGCHECK;

        void WorkerLoop()
        {
            int hrInit = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
            ISpVoice spVoice = null;
            var tokensById = new Dictionary<string, ISpObjectToken>(StringComparer.OrdinalIgnoreCase);

            try
            {
                spVoice = CreateCom<ISpVoice>(CLSID_SpVoice, IID_ISpVoice);
                EnumCategory(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices", tokensById);
                EnumCategory(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices", tokensById);
            }
            catch (Exception ex)
            {
                initError = ex.Message;
            }
            finally
            {
                initDone.Set();
            }

            if (spVoice == null || tokensById.Count == 0)
            {
                ReleaseTokens(tokensById);
                if (spVoice != null)
                    Marshal.ReleaseComObject(spVoice);
                if (hrInit == 0 || hrInit == 1)
                    CoUninitialize();
                return;
            }

            try
            {
                while (!stopping)
                {
                    jobSignal.WaitOne(200);
                    while (!stopping && jobQueue.TryDequeue(out SynthJob job))
                    {
                        if (job.Generation != activeGeneration)
                            continue;

                        float[] samples = Synthesize(spVoice, tokensById, job, out SapiVisemeEvent[] visemes);
                        if (samples != null && samples.Length > 0 && job.Generation == activeGeneration && !stopping)
                        {
                            readyClips.Enqueue(new SynthesizedClip
                            {
                                Generation = job.Generation,
                                Text = job.Text,
                                Samples = samples,
                                SampleRate = SampleRate,
                                Visemes = visemes,
                                PauseBeforeSeconds = job.PauseBeforeSeconds,
                                PauseAfterSeconds = job.PauseAfterSeconds
                            });
                        }
                    }
                }
            }
            finally
            {
                ReleaseTokens(tokensById);
                Marshal.ReleaseComObject(spVoice);
                if (hrInit == 0 || hrInit == 1)
                    CoUninitialize();
            }
        }

        void EnumCategory(string categoryId, Dictionary<string, ISpObjectToken> tokensById)
        {
            ISpObjectTokenCategory category = null;
            IEnumSpObjectTokens enumerator = null;
            try
            {
                category = CreateCom<ISpObjectTokenCategory>(CLSID_SpObjectTokenCategory, IID_ISpObjectTokenCategory);
                if (category.SetId(categoryId, false) != 0)
                    return;
                if (category.EnumTokens(null, null, out enumerator) != 0 || enumerator == null)
                    return;
                if (enumerator.GetCount(out uint count) != 0)
                    return;

                for (uint i = 0; i < count; i++)
                {
                    if (enumerator.Item(i, out ISpObjectToken token) != 0 || token == null)
                        continue;

                    if (token.GetId(out string id) != 0 || string.IsNullOrEmpty(id) || tokensById.ContainsKey(id))
                    {
                        Marshal.ReleaseComObject(token);
                        continue;
                    }

                    token.GetStringValue(null, out string description);
                    string name = description;
                    string gender = "";
                    string language = "";
                    if (token.OpenKey("Attributes", out ISpDataKey attrs) == 0 && attrs != null)
                    {
                        if (attrs.GetStringValue("Name", out string attrName) == 0 && !string.IsNullOrEmpty(attrName))
                            name = attrName;
                        attrs.GetStringValue("Gender", out gender);
                        attrs.GetStringValue("Language", out language);
                        Marshal.ReleaseComObject(attrs);
                    }

                    tokensById[id] = token;
                    voices.Add(new TtsVoiceInfo
                    {
                        Id = id,
                        Name = name ?? "",
                        Description = description ?? "",
                        Gender = gender ?? "",
                        Language = language ?? ""
                    });
                }
            }
            catch
            {
                // Ignore inaccessible registry categories on restricted hosts.
            }
            finally
            {
                if (enumerator != null)
                    Marshal.ReleaseComObject(enumerator);
                if (category != null)
                    Marshal.ReleaseComObject(category);
            }
        }

        static float[] Synthesize(ISpVoice spVoice, Dictionary<string, ISpObjectToken> tokensById, SynthJob job, out SapiVisemeEvent[] visemes)
        {
            visemes = null;
            ISpStream spStream = null;
            IStream baseStream = null;
            IntPtr pWfx = IntPtr.Zero;

            try
            {
                if (!string.IsNullOrEmpty(job.VoiceId) && tokensById.TryGetValue(job.VoiceId, out ISpObjectToken token))
                    spVoice.SetVoice(token);

                spVoice.SetRate(job.Rate);
                spVoice.SetVolume((ushort)job.Volume);
                spVoice.SetInterest(SPFEI_VISEME, SPFEI_VISEME);
                DrainVisemeEvents(spVoice, null);

                spStream = CreateCom<ISpStream>(CLSID_SpStream, IID_ISpStream);
                if (CreateStreamOnHGlobal(IntPtr.Zero, true, out baseStream) != 0 || baseStream == null)
                    return null;

                var wfx = new WAVEFORMATEX
                {
                    wFormatTag = 1,
                    nChannels = 1,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = 2,
                    nAvgBytesPerSec = SampleRate * 2,
                    cbSize = 0
                };
                pWfx = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEFORMATEX)));
                Marshal.StructureToPtr(wfx, pWfx, false);

                Guid fmtGuid = SPDFID_WaveFormatEx;
                if (spStream.SetBaseStream(baseStream, ref fmtGuid, pWfx) != 0)
                    return null;

                if (spVoice.SetOutput(spStream, false) != 0)
                    return null;

                string escaped = SecurityElement.Escape(job.Text);
                string xml = job.Pitch != 0 ? $"<pitch absmiddle='{job.Pitch}'>{escaped}</pitch>" : escaped;
                uint flags = job.Pitch != 0 ? SPF_IS_XML : 0u;
                int hrSpeak = spVoice.Speak(xml, flags, out _);
                var captured = new List<SapiVisemeEvent>();
                DrainVisemeEvents(spVoice, captured);
                spStream.Close();
                spVoice.SetOutput(null, false);

                if (hrSpeak != 0)
                    return null;

                if (captured.Count > 0)
                    visemes = captured.ToArray();

                baseStream.Stat(out System.Runtime.InteropServices.ComTypes.STATSTG stat, 1);
                int byteCount = (int)Math.Min(stat.cbSize, int.MaxValue);
                if (byteCount < 2)
                    return null;

                if (GetHGlobalFromStream(baseStream, out IntPtr hGlobal) != 0 || hGlobal == IntPtr.Zero)
                    return null;

                IntPtr ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero)
                    return null;

                byte[] pcm = new byte[byteCount];
                try
                {
                    Marshal.Copy(ptr, pcm, 0, byteCount);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                int sampleCount = byteCount / 2;
                float[] samples = new float[sampleCount];
                for (int i = 0; i < sampleCount; i++)
                {
                    short s = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
                    samples[i] = s / 32768f;
                }
                return samples;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (pWfx != IntPtr.Zero)
                    Marshal.FreeHGlobal(pWfx);
                if (spStream != null)
                    Marshal.ReleaseComObject(spStream);
                if (baseStream != null)
                    Marshal.ReleaseComObject(baseStream);
            }
        }

        static void DrainVisemeEvents(ISpVoice spVoice, List<SapiVisemeEvent> target)
        {
            const int batchSize = 64;
            int elemSize = Marshal.SizeOf(typeof(SPEVENT));
            IntPtr buffer = Marshal.AllocHGlobal(elemSize * batchSize);
            try
            {
                while (spVoice.GetEvents(batchSize, buffer, out uint fetched) == 0 && fetched > 0)
                {
                    if (target != null)
                    {
                        for (uint i = 0; i < fetched; i++)
                        {
                            IntPtr elemPtr = IntPtr.Add(buffer, (int)i * elemSize);
                            SPEVENT ev = Marshal.PtrToStructure<SPEVENT>(elemPtr);
                            if (ev.eEventId != SPEI_VISEME)
                                continue;
                            float timeSec = (float)(ev.ullAudioStreamOffset / (double)(SampleRate * 2));
                            int visemeId = (int)(ev.lParam.ToInt64() & 0xFFFF);
                            float durationSec = ((ev.wParam.ToUInt64() >> 16) & 0xFFFF) / 1000f;
                            target.Add(new SapiVisemeEvent
                            {
                                TimeSeconds = timeSec,
                                VisemeId = visemeId,
                                DurationSeconds = durationSec
                            });
                        }
                    }
                    if (fetched < batchSize)
                        break;
                }
            }
            catch
            {
                // Ignore if a voice driver does not expose SAPI viseme events; caller falls back to text+PCM.
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        static void ReleaseTokens(Dictionary<string, ISpObjectToken> tokensById)
        {
            foreach (ISpObjectToken token in tokensById.Values)
            {
                if (token != null)
                    Marshal.ReleaseComObject(token);
            }
            tokensById.Clear();
        }

        static T CreateCom<T>(Guid clsid, Guid iid) where T : class
        {
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_ALL, ref iid, out object obj);
            if (hr != 0)
                throw new COMException("CoCreateInstance failed", hr);
            return (T)obj;
        }

        [DllImport("ole32.dll")]
        static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        static extern int CoCreateInstance(
            [In] ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

        [DllImport("ole32.dll")]
        static extern int CreateStreamOnHGlobal(IntPtr hGlobal, [MarshalAs(UnmanagedType.Bool)] bool fDeleteOnRelease, out IStream ppstm);

        [DllImport("ole32.dll")]
        static extern int GetHGlobalFromStream(IStream pstm, out IntPtr phglobal);

        [DllImport("kernel32.dll")]
        static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll")]
        static extern bool GlobalUnlock(IntPtr hMem);

        [StructLayout(LayoutKind.Sequential)]
        struct SPEVENT
        {
            public ushort eEventId;
            public ushort elParamType;
            public uint ulStreamNum;
            public ulong ullAudioStreamOffset;
            public UIntPtr wParam;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport, Guid("14056581-E16C-11D2-BB90-00C04F8EE6C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpDataKey
        {
            [PreserveSig] int SetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint cbData, IntPtr data);
            [PreserveSig] int GetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, ref uint pcbData, IntPtr data);
            [PreserveSig] int SetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] string value);
            [PreserveSig] int GetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] out string value);
            [PreserveSig] int SetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint dwValue);
            [PreserveSig] int GetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, out uint pdwValue);
            [PreserveSig] int OpenKey([MarshalAs(UnmanagedType.LPWStr)] string subKeyName, out ISpDataKey ppSubKey);
            [PreserveSig] int CreateKey([MarshalAs(UnmanagedType.LPWStr)] string subKey, out ISpDataKey ppSubKey);
            [PreserveSig] int DeleteKey([MarshalAs(UnmanagedType.LPWStr)] string subKey);
            [PreserveSig] int DeleteValue([MarshalAs(UnmanagedType.LPWStr)] string valueName);
            [PreserveSig] int EnumKeys(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszSubKeyName);
            [PreserveSig] int EnumValues(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszValueName);
        }

        [ComImport, Guid("2D3D3845-39AF-4850-BBF9-40B49780011D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpObjectTokenCategory
        {
            [PreserveSig] int SetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint cbData, IntPtr data);
            [PreserveSig] int GetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, ref uint pcbData, IntPtr data);
            [PreserveSig] int SetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] string value);
            [PreserveSig] int GetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] out string value);
            [PreserveSig] int SetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint dwValue);
            [PreserveSig] int GetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, out uint pdwValue);
            [PreserveSig] int OpenKey([MarshalAs(UnmanagedType.LPWStr)] string subKeyName, out ISpDataKey ppSubKey);
            [PreserveSig] int CreateKey([MarshalAs(UnmanagedType.LPWStr)] string subKey, out ISpDataKey ppSubKey);
            [PreserveSig] int DeleteKey([MarshalAs(UnmanagedType.LPWStr)] string subKey);
            [PreserveSig] int DeleteValue([MarshalAs(UnmanagedType.LPWStr)] string valueName);
            [PreserveSig] int EnumKeys(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszSubKeyName);
            [PreserveSig] int EnumValues(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszValueName);
            [PreserveSig] int SetId([MarshalAs(UnmanagedType.LPWStr)] string pszCategoryId, [MarshalAs(UnmanagedType.Bool)] bool fCreateIfNotExist);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppszCoMemCategoryId);
            [PreserveSig] int GetDataKey(int spdkl, out ISpDataKey ppDataKey);
            [PreserveSig] int EnumTokens([MarshalAs(UnmanagedType.LPWStr)] string pszReqAttribs, [MarshalAs(UnmanagedType.LPWStr)] string pszOptAttribs, out IEnumSpObjectTokens ppEnum);
            [PreserveSig] int SetDefaultTokenId([MarshalAs(UnmanagedType.LPWStr)] string pszTokenId);
            [PreserveSig] int GetDefaultTokenId([MarshalAs(UnmanagedType.LPWStr)] out string ppszCoMemTokenId);
        }

        [ComImport, Guid("06B64F9E-7FDA-11D2-B4F2-00C04F797396"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumSpObjectTokens
        {
            [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out ISpObjectToken pelt, out uint pceltFetched);
            [PreserveSig] int Skip(uint celt);
            [PreserveSig] int Reset();
            [PreserveSig] int Clone(out IEnumSpObjectTokens ppEnum);
            [PreserveSig] int Item(uint index, out ISpObjectToken ppToken);
            [PreserveSig] int GetCount(out uint pCount);
        }

        [ComImport, Guid("14056589-E16C-11D2-BB90-00C04F8EE6C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpObjectToken
        {
            [PreserveSig] int SetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint cbData, IntPtr data);
            [PreserveSig] int GetData([MarshalAs(UnmanagedType.LPWStr)] string valueName, ref uint pcbData, IntPtr data);
            [PreserveSig] int SetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] string value);
            [PreserveSig] int GetStringValue([MarshalAs(UnmanagedType.LPWStr)] string valueName, [MarshalAs(UnmanagedType.LPWStr)] out string value);
            [PreserveSig] int SetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, uint dwValue);
            [PreserveSig] int GetDWORD([MarshalAs(UnmanagedType.LPWStr)] string valueName, out uint pdwValue);
            [PreserveSig] int OpenKey([MarshalAs(UnmanagedType.LPWStr)] string subKeyName, out ISpDataKey ppSubKey);
            [PreserveSig] int CreateKey([MarshalAs(UnmanagedType.LPWStr)] string subKey, out ISpDataKey ppSubKey);
            [PreserveSig] int DeleteKey([MarshalAs(UnmanagedType.LPWStr)] string subKey);
            [PreserveSig] int DeleteValue([MarshalAs(UnmanagedType.LPWStr)] string valueName);
            [PreserveSig] int EnumKeys(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszSubKeyName);
            [PreserveSig] int EnumValues(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string ppszValueName);
            [PreserveSig] int SetId([MarshalAs(UnmanagedType.LPWStr)] string pszCategoryId, [MarshalAs(UnmanagedType.LPWStr)] string pszTokenId, [MarshalAs(UnmanagedType.Bool)] bool fCreateIfNotExist);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppszCoMemTokenId);
            [PreserveSig] int GetCategory(out ISpObjectTokenCategory ppTokenCategory);
            [PreserveSig] int CreateInstance([MarshalAs(UnmanagedType.IUnknown)] object pUnkOuter, uint dwClsContext, [In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
            [PreserveSig] int GetStorageFileName(ref Guid clsidCaller, [MarshalAs(UnmanagedType.LPWStr)] string pszValueName, [MarshalAs(UnmanagedType.LPWStr)] string pszFileNameSpecifier, uint nFolder, [MarshalAs(UnmanagedType.LPWStr)] out string ppszFilePath);
            [PreserveSig] int RemoveStorageFileName(ref Guid clsidCaller, [MarshalAs(UnmanagedType.LPWStr)] string pszKeyName, [MarshalAs(UnmanagedType.Bool)] bool fDeleteFile);
            [PreserveSig] int Remove(IntPtr pclsidCaller);
            [PreserveSig] int IsUISupported([MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, [MarshalAs(UnmanagedType.IUnknown)] object punkObject, [MarshalAs(UnmanagedType.Bool)] out bool pfSupported);
            [PreserveSig] int DisplayUI(IntPtr hwndParent, [MarshalAs(UnmanagedType.LPWStr)] string pszTitle, [MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, [MarshalAs(UnmanagedType.IUnknown)] object punkObject);
            [PreserveSig] int MatchesAttributes([MarshalAs(UnmanagedType.LPWStr)] string pszAttributes, [MarshalAs(UnmanagedType.Bool)] out bool pfMatches);
        }

        [ComImport, Guid("12E3CCA9-7518-44C5-A5E7-BA5A79CB929E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpStream
        {
            [PreserveSig] int Read(IntPtr pv, uint cb, out uint pcbRead);
            [PreserveSig] int Write(IntPtr pv, uint cb, out uint pcbWritten);
            [PreserveSig] int Seek(long dlibMove, uint dwOrigin, out ulong plibNewPosition);
            [PreserveSig] int SetSize(ulong libNewSize);
            [PreserveSig] int CopyTo(IStream pstm, ulong cb, out ulong pcbRead, out ulong pcbWritten);
            [PreserveSig] int Commit(uint grfCommitFlags);
            [PreserveSig] int Revert();
            [PreserveSig] int LockRegion(ulong libOffset, ulong cb, uint dwLockType);
            [PreserveSig] int UnlockRegion(ulong libOffset, ulong cb, uint dwLockType);
            [PreserveSig] int Stat(out System.Runtime.InteropServices.ComTypes.STATSTG pstatstg, uint grfStatFlag);
            [PreserveSig] int Clone(out IStream ppstm);
            [PreserveSig] int GetFormat(out Guid pguidFormatId, out IntPtr ppCoMemWaveFormatEx);
            [PreserveSig] int SetBaseStream(IStream pStream, [In] ref Guid rguidFormat, IntPtr pWaveFormatEx);
            [PreserveSig] int GetBaseStream(out IStream ppStream);
            [PreserveSig] int BindToFile([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int eMode, [In] ref Guid pFormatId, IntPtr pWaveFormatEx, ulong ullEventInterest);
            [PreserveSig] int Close();
        }

        [ComImport, Guid("6C44DF74-72B9-4992-A1EC-EF996E0422D4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISpVoice
        {
            [PreserveSig] int SetNotifySink(IntPtr pNotifySink);
            [PreserveSig] int SetNotifyWindowMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int SetNotifyCallbackFunction(IntPtr pfnCallback, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int SetNotifyCallbackInterface(IntPtr pSpCallback, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int SetNotifyWin32Event();
            [PreserveSig] int WaitForNotifyEvent(uint dwMilliseconds);
            [PreserveSig] int GetNotifyEventHandle(out IntPtr handle);
            [PreserveSig] int SetInterest(ulong ullEventInterest, ulong ullQueuedInterest);
            [PreserveSig] int GetEvents(uint ulCount, IntPtr pEventArray, out uint pulFetched);
            [PreserveSig] int GetInfo(IntPtr pInfo);
            [PreserveSig] int SetOutput([MarshalAs(UnmanagedType.IUnknown)] object pUnkOutput, [MarshalAs(UnmanagedType.Bool)] bool fAllowFormatChanges);
            [PreserveSig] int GetOutputObjectToken(out ISpObjectToken ppObjectToken);
            [PreserveSig] int GetOutputStream(out IntPtr ppStream);
            [PreserveSig] int Pause();
            [PreserveSig] int Resume();
            [PreserveSig] int SetVoice(ISpObjectToken pToken);
            [PreserveSig] int GetVoice(out ISpObjectToken ppToken);
            [PreserveSig] int Speak([MarshalAs(UnmanagedType.LPWStr)] string pwcs, uint dwFlags, out uint pulStreamNumber);
            [PreserveSig] int SpeakStream(IStream pStream, uint dwFlags, out uint pulStreamNumber);
            [PreserveSig] int GetStatus(IntPtr pStatus, [MarshalAs(UnmanagedType.LPWStr)] out string ppszLastBookmark);
            [PreserveSig] int Skip([MarshalAs(UnmanagedType.LPWStr)] string pItemType, int lNumItems, out int pulNumSkipped);
            [PreserveSig] int SetPriority(int ePriority);
            [PreserveSig] int GetPriority(out int pePriority);
            [PreserveSig] int SetAlertBoundary(int eBoundary);
            [PreserveSig] int GetAlertBoundary(out int peBoundary);
            [PreserveSig] int SetRate(int rateAdjust);
            [PreserveSig] int GetRate(out int rateAdjust);
            [PreserveSig] int SetVolume(ushort usVolume);
            [PreserveSig] int GetVolume(out ushort pusVolume);
            [PreserveSig] int WaitUntilDone(uint msTimeout);
            [PreserveSig] int SetSyncSpeakTimeout(uint msTimeout);
            [PreserveSig] int GetSyncSpeakTimeout(out uint pmsTimeout);
            [PreserveSig] int SpeakCompleteEvent(out IntPtr handle);
            [PreserveSig] int IsUISupported([MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, [MarshalAs(UnmanagedType.IUnknown)] object punkObject, [MarshalAs(UnmanagedType.Bool)] out bool pfSupported);
            [PreserveSig] int DisplayUI(IntPtr hwndParent, [MarshalAs(UnmanagedType.LPWStr)] string pszTitle, [MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, [MarshalAs(UnmanagedType.IUnknown)] object punkObject);
        }
#endif
    }
}
