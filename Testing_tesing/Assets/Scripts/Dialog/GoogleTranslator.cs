using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Dialog
{
    // ITranslator over UnityWebRequest. All callbacks run on the main thread.
    public class GoogleTranslator : ITranslator
    {
        readonly TranslatorSettings settings;
        readonly string key;

        public GoogleTranslator(TranslatorSettings settings, string key)
        {
            this.settings = settings;
            this.key = key;
        }

        public static string KeyPath => Path.GetFullPath(Path.Combine(Application.persistentDataPath, GoogleTranslateProtocol.KeyFile));

        // null = no key on this computer.
        public static string ReadKey(string path)
        {
            string key = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            return key.Length > 0 ? key : null;
        }

        public ILlmCall Translate(IReadOnlyList<string> texts, string from, string to, Action<List<string>> onDone, Action<string> onError)
        {
            var web = new UnityWebRequest(settings.Url, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(GoogleTranslateProtocol.BuildRequest(texts, from, to))),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = settings.TimeoutSeconds,
            };
            web.SetRequestHeader("Content-Type", "application/json");
            web.SetRequestHeader(GoogleTranslateProtocol.KeyHeader, key);

            var call = new Call { Web = web };
            web.SendWebRequest().completed += _ =>
            {
                call.Web = null;
                string error = web.error;
                List<string> results = null;
                // No body at all means it was never reached; web.error says why.
                if (web.result != UnityWebRequest.Result.ConnectionError && !string.IsNullOrEmpty(web.downloadHandler.text))
                    results = GoogleTranslateProtocol.ParseReply(web.downloadHandler.text, texts.Count, out error);
                web.Dispose();
                if (call.Aborted)
                    return;
                if (results != null)
                    onDone(results);
                else
                    onError(error);
            };
            return call;
        }

        class Call : ILlmCall
        {
            public UnityWebRequest Web;
            public bool Aborted { get; private set; }

            public void Abort()
            {
                Aborted = true;
                Web?.Abort();
            }
        }
    }
}
