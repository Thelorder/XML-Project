using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Dialog
{
    // ILlmClient over UnityWebRequest. Streams the reply token by token so text appears
    // as soon as the model starts generating. All callbacks run on the main thread.
    public class OllamaClient : ILlmClient
    {
        string baseUrl;
        readonly string keepAlive;
        readonly int timeoutSeconds;

        public OllamaClient(string baseUrl, string keepAlive, int timeoutSeconds)
        {
            this.baseUrl = baseUrl;
            this.keepAlive = keepAlive;
            this.timeoutSeconds = timeoutSeconds;
        }

        // From now on another Ollama answers.
        public void UseServer(string url)
        {
            baseUrl = url;
        }

        // Loads the model into VRAM ahead of time; the first load can take 30+ seconds.
        public void Warmup(ModelRole role, Action<bool> onDone)
        {
            string json = OllamaProtocol.BuildChatRequest(new LlmRequest { Role = role }, keepAlive, false);
            UnityWebRequest web = CreatePost(json, new DownloadHandlerBuffer());
            web.SendWebRequest().completed += _ =>
            {
                bool ok = web.result == UnityWebRequest.Result.Success;
                if (!ok)
                    Debug.LogWarning($"[Ollama] Warm-up of '{role.Model}' failed: {web.error} {web.downloadHandler.text}. Is Ollama running at {baseUrl}?");
                web.Dispose();
                onDone?.Invoke(ok);
            };
        }

        // Takes the model out of the graphics card's memory; nothing happens if it is not there.
        public void Unload(string model, Action onDone)
        {
            UnityWebRequest web = CreatePost(OllamaProtocol.GeneratePath, OllamaProtocol.BuildUnloadRequest(model), new DownloadHandlerBuffer(), 10);
            web.SendWebRequest().completed += _ =>
            {
                web.Dispose();
                onDone();
            };
        }

        // Names of the installed models (GET /api/tags). onDone(null, error) if Ollama did not answer.
        public void ListModels(Action<System.Collections.Generic.List<string>, string> onDone)
        {
            var web = UnityWebRequest.Get(baseUrl + StartupChecks.TagsPath);
            web.timeout = 5;
            web.SendWebRequest().completed += _ =>
            {
                System.Collections.Generic.List<string> models = null;
                string error = web.error;
                if (web.result == UnityWebRequest.Result.Success)
                {
                    models = StartupChecks.ParseTags(web.downloadHandler.text);
                    if (models == null)
                        error = "unexpected answer from /api/tags";
                }
                web.Dispose();
                onDone(models, error);
            };
        }

        // Downloads a model (POST /api/pull) and keeps progress up to date. onDone(null) when it is there,
        // otherwise what went wrong; not called after Abort.
        public ILlmCall Pull(string model, PullProgress progress, Action<string> onDone)
        {
            // Takes as long as it takes.
            var call = new Call { Web = CreatePost(PullProgress.Path, PullProgress.BuildRequest(model), new LineStreamHandler(progress.Read), 0) };
            call.Web.SendWebRequest().completed += _ =>
            {
                UnityWebRequest web = call.Web;
                string error = progress.Error ?? (web.result != UnityWebRequest.Result.Success ? web.error : progress.Succeeded ? null : "no answer from Ollama");
                bool aborted = call.Aborted;
                web.Dispose();
                if (!aborted)
                    onDone(error);
            };
            return call;
        }

        public ILlmCall Chat(LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError)
        {
            var call = new Call();
            Send(call, request, onToken, onComplete, onError, true);
            return call;
        }

        // mayRepeat = ask once more if the model crashes: Ollama starts it again with the next request.
        void Send(Call call, LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError, bool mayRepeat)
        {
            var reply = new StringBuilder();
            string streamError = null;
            var handler = new LineStreamHandler(line =>
            {
                if (!OllamaProtocol.TryParseChunk(line, out string content, out _, out string error))
                    return;
                OllamaProtocol.ReadTokenChances(line, request);
                if (!string.IsNullOrEmpty(error))
                    streamError = error;
                else if (!string.IsNullOrEmpty(content))
                {
                    reply.Append(content);
                    onToken?.Invoke(content);
                }
            });

            UnityWebRequest web = CreatePost(OllamaProtocol.BuildChatRequest(request, keepAlive, true), handler);
            call.Web = web;
            web.SendWebRequest().completed += _ =>
            {
                bool ok = web.result == UnityWebRequest.Result.Success && streamError == null;
                bool crashed = streamError != null || web.responseCode >= 500;
                // What has been passed on cannot be taken back.
                bool passedOn = reply.Length > 0 && (onToken != null || request.OnTokenChance != null);
                string error = streamError ?? $"{web.error} ({baseUrl})";
                web.Dispose();
                if (call.Aborted)
                    return;
                if (ok)
                    onComplete?.Invoke(reply.ToString());
                else if (crashed && mayRepeat && !passedOn)
                {
                    Debug.LogWarning($"[Ollama] {error}. Asking once more.");
                    Send(call, request, onToken, onComplete, onError, false);
                }
                else
                    onError?.Invoke(error);
            };
        }

        UnityWebRequest CreatePost(string json, DownloadHandler download)
        {
            return CreatePost(OllamaProtocol.ChatPath, json, download, timeoutSeconds);
        }

        UnityWebRequest CreatePost(string path, string json, DownloadHandler download, int timeout)
        {
            var web = new UnityWebRequest(baseUrl + path, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)),
                downloadHandler = download,
                // Covers the whole request, not just the wait for the first token.
                timeout = timeout,
            };
            web.SetRequestHeader("Content-Type", "application/json");
            return web;
        }

        class Call : ILlmCall
        {
            public UnityWebRequest Web;
            public bool Aborted { get; private set; }

            public void Abort()
            {
                if (Aborted)
                    return;
                Aborted = true;
                Web.Abort();
            }
        }

        // Ollama streams newline-delimited JSON. Buffers raw bytes so a UTF-8 character
        // split across two network chunks is decoded correctly.
        class LineStreamHandler : DownloadHandlerScript
        {
            readonly Action<string> onLine;
            readonly MemoryStream pending = new MemoryStream();

            public LineStreamHandler(Action<string> onLine) : base(new byte[4096])
            {
                this.onLine = onLine;
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                for (int i = 0; i < dataLength; i++)
                {
                    if (data[i] == (byte)'\n')
                        FlushLine();
                    else
                        pending.WriteByte(data[i]);
                }
                return true;
            }

            protected override void CompleteContent()
            {
                FlushLine();
            }

            void FlushLine()
            {
                if (pending.Length == 0)
                    return;
                string line = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length);
                pending.SetLength(0);
                onLine(line);
            }
        }
    }
}
