using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MathMentor.Managers;
using MathMentor.Utils;
using UnityEngine;

namespace MathMentor.Bridge
{
    /// <summary>
    /// Local MathMentorBridge WebSocket server (ws://127.0.0.1:8765).
    /// Spike: ping/pong, ready, fake tutor.turn / status.phase. No .meta authored by hand.
    /// </summary>
    public sealed class BridgeServer : MonoBehaviour
    {
        public const string DefaultHost = "127.0.0.1";
        public const int DefaultPort = 8765;

        private static BridgeServer instance;

        [Header("Listen")]
        [SerializeField] private string host = DefaultHost;
        [SerializeField] private int port = DefaultPort;
        [SerializeField] private bool autoStart = true;

        [Header("Fake turn (Context Menu / F9)")]
        [SerializeField] private string fakeSpeech = "좋아요! 십의 자리부터 차근차근 생각해볼까요?";
        [SerializeField] private string fakeNote = "Bridge spike: fake tutor.turn";
        [SerializeField] private string fakeEmotion = "teaching";
        [SerializeField] private float thinkingHoldSeconds = 1.2f;

        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool running;
        private readonly List<ClientConnection> clients = new List<ClientConnection>();
        private readonly object clientsLock = new object();
        private readonly ConcurrentQueue<Action> mainThreadActions = new ConcurrentQueue<Action>();
        private int clientCount;

        public static BridgeServer Instance => instance;
        public bool IsListening => running;
        public int ConnectedClients => clientCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInstance()
        {
            if (instance != null)
            {
                return;
            }

            var existing = FindFirstObjectByType<BridgeServer>();
            if (existing != null)
            {
                instance = existing;
                return;
            }

            var go = new GameObject("MathMentorBridge");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<BridgeServer>();
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            Application.runInBackground = true;
        }

        private void Start()
        {
            if (autoStart)
            {
                StartServer();
            }
        }

        private void Update()
        {
            while (mainThreadActions.TryDequeue(out Action action))
            {
                try
                {
                    action?.Invoke();
                }
                catch (Exception ex)
                {
                    MmLog.Error($"[BridgeServer] Main-thread action failed: {ex.Message}");
                }
            }
        }

        private void OnGUI()
        {
            float w = 220f;
            float h = 28f;
            float x = Screen.width - w - 12f;
            float y = 12f;
            GUI.Box(new Rect(x - 8f, y - 8f, w + 16f, 108f), "MathMentorBridge");
            GUI.Label(new Rect(x, y, w, h), running
                ? $"ws://{host}:{port}  clients={clientCount}"
                : "Bridge stopped");
            if (GUI.Button(new Rect(x, y + 28f, w, h), "Fake tutor.turn (P1)"))
            {
                PublishFakeTutorTurn();
            }

            if (GUI.Button(new Rect(x, y + 60f, w, h), "status.phase=thinking"))
            {
                PublishThinkingPhase();
            }
        }

        private void OnDestroy()
        {
            StopServer();
            if (instance == this)
            {
                instance = null;
            }
        }

        private void OnApplicationQuit()
        {
            StopServer();
        }

        [ContextMenu("Start Bridge Server")]
        public void StartServer()
        {
            if (running)
            {
                return;
            }

            try
            {
                listener = new TcpListener(IPAddress.Parse(host), port);
                listener.Start();
                running = true;
                acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "MathMentorBridgeAccept"
                };
                acceptThread.Start();
                MmLog.Log(LogChannel.System, $"[BridgeServer] Listening ws://{host}:{port}");
            }
            catch (Exception ex)
            {
                running = false;
                MmLog.Error($"[BridgeServer] Failed to listen on {host}:{port} — {ex.Message}");
            }
        }

        [ContextMenu("Stop Bridge Server")]
        public void StopServer()
        {
            running = false;
            try
            {
                listener?.Stop();
            }
            catch
            {
                // ignore
            }

            listener = null;

            lock (clientsLock)
            {
                for (int i = 0; i < clients.Count; i++)
                {
                    clients[i].Close();
                }

                clients.Clear();
                clientCount = 0;
            }

            if (acceptThread != null && acceptThread.IsAlive)
            {
                try
                {
                    acceptThread.Join(500);
                }
                catch
                {
                    // ignore
                }
            }

            acceptThread = null;
        }

        [ContextMenu("Publish Fake Tutor Turn")]
        public void PublishFakeTutorTurn()
        {
            StartCoroutine(FakeTutorTurnRoutine());
        }

        [ContextMenu("Publish Status Phase Thinking")]
        public void PublishThinkingPhase()
        {
            BroadcastStatusPhase("thinking");
        }

        public void BroadcastStatusPhase(string phase)
        {
            var payload = new BridgeStatusPhasePayload { phase = phase ?? "idle" };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.StatusPhase, payload);
            Broadcast(json);
            MmLog.Log(LogChannel.System, $"[BridgeServer] → status.phase={payload.phase} clients={clientCount}");
        }

        public void BroadcastTutorTurn(
            string speech,
            string emotion,
            string note = null,
            bool completed = false,
            string summary = null,
            string concept = null)
        {
            var payload = new BridgeTutorTurnPayload
            {
                speech = speech ?? string.Empty,
                note = note ?? string.Empty,
                emotion = string.IsNullOrWhiteSpace(emotion) ? "teaching" : emotion,
                completed = completed,
                summary = summary ?? string.Empty,
                concept = concept ?? string.Empty
            };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.TutorTurn, payload);
            Broadcast(json);
            string speechPreview = payload.speech ?? string.Empty;
            if (speechPreview.Length > 80)
            {
                speechPreview = speechPreview.Substring(0, 80) + "…";
            }

            MmLog.Log(
                LogChannel.System,
                $"[BridgeServer] → tutor.turn emotion={payload.emotion} speechChars={payload.speech?.Length ?? 0} " +
                $"preview={speechPreview} clients={clientCount}");
        }

        public void BroadcastSessionState(BridgeSessionStatePayload payload)
        {
            if (payload == null)
            {
                payload = new BridgeSessionStatePayload { ok = false, error = "empty" };
            }

            if (payload.turns == null)
            {
                payload.turns = System.Array.Empty<BridgeChatTurnDto>();
            }

            string json = BridgeJson.WrapObject(BridgeMessageTypes.SessionState, payload);
            Broadcast(json);
            MmLog.Log(
                LogChannel.System,
                $"[BridgeServer] → session.state ok={payload.ok} id={payload.noteId} turns={payload.turns.Length} clients={clientCount}");
        }

        public void BroadcastStudentTurn(string text, bool fromStt = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var payload = new BridgeStudentTurnPayload
            {
                text = text.Trim(),
                from_stt = fromStt
            };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.StudentTurn, payload);
            Broadcast(json);
            string preview = text.Trim();
            if (preview.Length > 80)
            {
                preview = preview.Substring(0, 80) + "…";
            }

            MmLog.Log(
                LogChannel.System,
                $"[BridgeServer] → student.turn fromStt={fromStt} chars={payload.text.Length} preview={preview} clients={clientCount}");
        }

        public void BroadcastTutorAudio(
            string base64Wav,
            string mime = "audio/wav",
            BridgeVisemeKey[] visemes = null,
            bool interrupt = false)
        {
            if (string.IsNullOrEmpty(base64Wav) && !interrupt &&
                (visemes == null || visemes.Length == 0))
            {
                return;
            }

            var payload = new BridgeTutorAudioPayload
            {
                mime = string.IsNullOrWhiteSpace(mime) ? "audio/wav" : mime,
                data = base64Wav ?? string.Empty,
                interrupt = interrupt,
                visemes = visemes ?? Array.Empty<BridgeVisemeKey>()
            };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.TutorAudio, payload);
            Broadcast(json);
            if (interrupt || mime == null || mime.IndexOf("pcm", StringComparison.OrdinalIgnoreCase) < 0)
            {
                MmLog.Log(
                    LogChannel.System,
                    $"[BridgeServer] → tutor.audio bytes≈{payload.data.Length * 3 / 4} visemes={payload.visemes.Length} interrupt={interrupt} clients={clientCount}");
            }
        }

        public void BroadcastLiveState(
            bool active,
            string error = null,
            string model = null,
            string provider = null,
            bool resumeBlocked = false,
            int historyTurns = 0,
            string sttSource = null,
            bool useSendTtsStack = false)
        {
            var payload = new BridgeLiveStatePayload
            {
                active = active,
                error = error ?? string.Empty,
                model = model ?? string.Empty,
                provider = provider ?? string.Empty,
                resumeBlocked = resumeBlocked,
                historyTurns = historyTurns,
                sttSource = sttSource ?? string.Empty,
                useSendTtsStack = useSendTtsStack
            };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.SessionLiveState, payload);
            Broadcast(json);
            MmLog.Log(
                LogChannel.System,
                $"[BridgeServer] → session.live.state active={active} provider={payload.provider} model={payload.model} " +
                $"error={payload.error} historyTurns={payload.historyTurns} resumeBlocked={payload.resumeBlocked} clients={clientCount}");
        }

        public void BroadcastSessionRecordState(bool recording, bool ready = false, float duration = 0f, string error = null)
        {
            var payload = new BridgeSessionRecordStatePayload
            {
                recording = recording,
                ready = ready,
                duration = duration,
                error = error ?? string.Empty
            };
            string json = BridgeJson.WrapObject(BridgeMessageTypes.SessionRecordState, payload);
            Broadcast(json);
            MmLog.Log(
                LogChannel.System,
                $"[BridgeServer] → session.record.state recording={recording} ready={ready} duration={duration:F1}s clients={clientCount}");
        }

        public void BroadcastNotesChanged()
        {
            string json = BridgeJson.Wrap(BridgeMessageTypes.NotesChanged, "{}");
            Broadcast(json);
            MmLog.Log(LogChannel.System, $"[BridgeServer] → notes.changed clients={clientCount}");
        }

        public void Broadcast(string envelopeJson)
        {
            if (string.IsNullOrEmpty(envelopeJson))
            {
                return;
            }

            byte[] frame = WebSocketFraming.EncodeText(envelopeJson);
            lock (clientsLock)
            {
                for (int i = clients.Count - 1; i >= 0; i--)
                {
                    if (!clients[i].TrySend(frame))
                    {
                        clients[i].Close();
                        clients.RemoveAt(i);
                    }
                }

                clientCount = clients.Count;
            }
        }

        private System.Collections.IEnumerator FakeTutorTurnRoutine()
        {
            BroadcastStatusPhase("thinking");
            if (thinkingHoldSeconds > 0f)
            {
                yield return new WaitForSeconds(thinkingHoldSeconds);
            }

            BroadcastTutorTurn(fakeSpeech, fakeEmotion, fakeNote, completed: false);
            BroadcastStatusPhase("speaking");
        }

        private void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient tcp = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(tcp));
                }
                catch (SocketException)
                {
                    if (!running)
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (running)
                    {
                        EnqueueMain(() => MmLog.Warn(LogChannel.System, $"[BridgeServer] Accept error: {ex.Message}"));
                    }
                }
            }
        }

        private void HandleClient(TcpClient tcp)
        {
            NetworkStream stream = null;
            ClientConnection connection = null;
            try
            {
                tcp.NoDelay = true;
                stream = tcp.GetStream();
                if (!WebSocketHandshake.TryUpgrade(stream))
                {
                    tcp.Close();
                    return;
                }

                connection = new ClientConnection(tcp, stream);
                lock (clientsLock)
                {
                    clients.Add(connection);
                    clientCount = clients.Count;
                }

                EnqueueMain(() => MmLog.Log(LogChannel.System, $"[BridgeServer] Client connected (n={clientCount})"));

                string ready = BridgeJson.WrapObject(BridgeMessageTypes.Ready, new BridgeReadyPayload());
                connection.TrySend(WebSocketFraming.EncodeText(ready));

                while (running && connection.IsOpen)
                {
                    if (!WebSocketFraming.TryReadText(stream, out string message, out bool closed))
                    {
                        if (closed)
                        {
                            break;
                        }

                        Thread.Sleep(5);
                        continue;
                    }

                    HandleIncoming(connection, message);
                }
            }
            catch (Exception ex)
            {
                EnqueueMain(() => MmLog.Warn(LogChannel.System, $"[BridgeServer] Client ended: {ex.Message}"));
            }
            finally
            {
                if (connection != null)
                {
                    lock (clientsLock)
                    {
                        clients.Remove(connection);
                        clientCount = clients.Count;
                    }

                    connection.Close();
                }
                else
                {
                    try
                    {
                        stream?.Close();
                        tcp.Close();
                    }
                    catch
                    {
                        // ignore
                    }
                }

                EnqueueMain(() => MmLog.Log(LogChannel.System, $"[BridgeServer] Client disconnected (n={clientCount})"));
            }
        }

        private void HandleIncoming(ClientConnection connection, string json)
        {
            if (!BridgeJson.TryGetType(json, out string type))
            {
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.Ping, StringComparison.OrdinalIgnoreCase))
            {
                BridgeJson.TryGetId(json, out string id);
                string pong = BridgeJson.Wrap(BridgeMessageTypes.Pong, "{}", id);
                connection.TrySend(WebSocketFraming.EncodeText(pong));
                EnqueueMain(() => MmLog.Log(LogChannel.System, "[BridgeServer] ← ping → pong"));
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionSend, StringComparison.OrdinalIgnoreCase))
            {
                BridgeSessionSendPayload payload = BridgeJson.ParsePayload<BridgeSessionSendPayload>(json);
                string text = payload != null ? payload.text : null;
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, $"[BridgeServer] ← session.send len={(text ?? string.Empty).Length}");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.send: ConversationManager not found");
                        return;
                    }

                    conversation.RequestSendFromBridge(text);
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionResume, StringComparison.OrdinalIgnoreCase))
            {
                BridgeSessionResumePayload payload = BridgeJson.ParsePayload<BridgeSessionResumePayload>(json);
                string noteId = payload != null ? payload.id : null;
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, $"[BridgeServer] ← session.resume id={noteId}");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.resume: ConversationManager not found");
                        return;
                    }

                    conversation.RequestResumeFromBridge(noteId);
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionReset, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.reset");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.reset: ConversationManager not found");
                        return;
                    }

                    conversation.RequestResetFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionRecordStart, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.record.start");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.record.start: ConversationManager not found");
                        return;
                    }

                    conversation.RequestRecordStartFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionRecordStop, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.record.stop");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.record.stop: ConversationManager not found");
                        return;
                    }

                    conversation.RequestRecordStopFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionRecordCancel, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.record.cancel");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.record.cancel: ConversationManager not found");
                        return;
                    }

                    conversation.RequestRecordCancelFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionLiveStart, StringComparison.OrdinalIgnoreCase))
            {
                BridgeLiveStartPayload startPayload = BridgeJson.ParsePayload<BridgeLiveStartPayload>(json);
                string provider = startPayload != null ? startPayload.provider : null;
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, $"[BridgeServer] ← session.live.start provider={provider}");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.live.start: ConversationManager not found");
                        return;
                    }

                    conversation.RequestLiveStartFromBridge(provider);
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionLiveStop, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.live.stop");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.live.stop: ConversationManager not found");
                        return;
                    }

                    conversation.RequestLiveStopFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionLiveAudio, StringComparison.OrdinalIgnoreCase))
            {
                BridgeLiveAudioPayload payload = BridgeJson.ParsePayload<BridgeLiveAudioPayload>(json);
                string data = payload != null ? payload.data : null;
                string mime = payload != null ? payload.mime : null;
                EnqueueMain(() =>
                {
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        return;
                    }

                    conversation.RequestLiveAudioFromBridge(mime, data);
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.SessionLivePlaybackEnd, StringComparison.OrdinalIgnoreCase))
            {
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← session.live.playback.end");
                    ConversationManager conversation = FindFirstObjectByType<ConversationManager>();
                    if (conversation == null)
                    {
                        MmLog.Warn(LogChannel.System, "[BridgeServer] session.live.playback.end: ConversationManager not found");
                        return;
                    }

                    conversation.RequestLivePlaybackEndFromBridge();
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.NotesList, StringComparison.OrdinalIgnoreCase))
            {
                BridgeJson.TryGetId(json, out string requestId);
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, "[BridgeServer] ← notes.list");
                    ReplyNotesList(connection, requestId);
                });
                return;
            }

            if (string.Equals(type, BridgeMessageTypes.NotesGet, StringComparison.OrdinalIgnoreCase))
            {
                BridgeNotesGetPayload payload = BridgeJson.ParsePayload<BridgeNotesGetPayload>(json);
                string noteId = payload != null ? payload.id : null;
                BridgeJson.TryGetId(json, out string requestId);
                EnqueueMain(() =>
                {
                    MmLog.Log(LogChannel.System, $"[BridgeServer] ← notes.get id={noteId}");
                    ReplyNotesDetail(connection, noteId, requestId);
                });
                return;
            }

            EnqueueMain(() => MmLog.Log(LogChannel.System, $"[BridgeServer] ← {type}"));
        }

        private void ReplyNotesList(ClientConnection connection, string requestId)
        {
            if (connection == null || !connection.IsOpen)
            {
                return;
            }

            try
            {
                List<StudyNoteRecord> notes = new StudyNoteStore().ListNotes();
                var summaries = new BridgeNoteSummaryDto[notes.Count];
                for (int i = 0; i < notes.Count; i++)
                {
                    summaries[i] = ToSummaryDto(notes[i]);
                }

                var payload = new BridgeNotesListPayload { notes = summaries };
                string json = BridgeJson.WrapObject(BridgeMessageTypes.NotesList, payload, requestId);
                connection.TrySend(WebSocketFraming.EncodeText(json));
                MmLog.Log(LogChannel.System, $"[BridgeServer] → notes.list count={summaries.Length}");
            }
            catch (Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[BridgeServer] notes.list failed: {ex.Message}");
                var empty = new BridgeNotesListPayload { notes = Array.Empty<BridgeNoteSummaryDto>() };
                connection.TrySend(WebSocketFraming.EncodeText(
                    BridgeJson.WrapObject(BridgeMessageTypes.NotesList, empty, requestId)));
            }
        }

        private void ReplyNotesDetail(ClientConnection connection, string noteId, string requestId)
        {
            if (connection == null || !connection.IsOpen)
            {
                return;
            }

            try
            {
                StudyNoteRecord note = new StudyNoteStore().LoadNote(noteId);
                BridgeNoteDetailPayload payload = ToDetailPayload(note, noteId);
                string json = BridgeJson.WrapObject(BridgeMessageTypes.NotesDetail, payload, requestId);
                connection.TrySend(WebSocketFraming.EncodeText(json));
                MmLog.Log(
                    LogChannel.System,
                    $"[BridgeServer] → notes.detail ok={payload.ok} id={payload.id} turns={payload.turnCount}");
            }
            catch (Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[BridgeServer] notes.get failed: {ex.Message}");
                var fail = new BridgeNoteDetailPayload
                {
                    ok = false,
                    error = "load_failed",
                    id = noteId ?? string.Empty
                };
                connection.TrySend(WebSocketFraming.EncodeText(
                    BridgeJson.WrapObject(BridgeMessageTypes.NotesDetail, fail, requestId)));
            }
        }

        private static BridgeNoteSummaryDto ToSummaryDto(StudyNoteRecord note)
        {
            if (note == null)
            {
                return new BridgeNoteSummaryDto();
            }

            return new BridgeNoteSummaryDto
            {
                id = note.id ?? string.Empty,
                createdAt = note.createdAt ?? string.Empty,
                updatedAt = note.updatedAt ?? string.Empty,
                problemSummary = note.problemSummary ?? string.Empty,
                concept = note.concept ?? string.Empty,
                lastNote = note.lastNote ?? string.Empty,
                finalAnswer = note.finalAnswer ?? string.Empty,
                status = note.status ?? "in_progress",
                turnCount = note.turnCount,
                promptName = note.promptName ?? string.Empty,
                unitCardId = note.unitCardId ?? string.Empty
            };
        }

        private static BridgeNoteDetailPayload ToDetailPayload(StudyNoteRecord note, string requestedId)
        {
            if (note == null)
            {
                return new BridgeNoteDetailPayload
                {
                    ok = false,
                    error = "not_found",
                    id = requestedId ?? string.Empty
                };
            }

            BridgeNoteTurnDto[] turns = Array.Empty<BridgeNoteTurnDto>();
            if (note.turns != null && note.turns.Count > 0)
            {
                turns = new BridgeNoteTurnDto[note.turns.Count];
                for (int i = 0; i < note.turns.Count; i++)
                {
                    StudyNoteTurn t = note.turns[i];
                    turns[i] = new BridgeNoteTurnDto
                    {
                        role = t?.role ?? string.Empty,
                        user = t?.user ?? string.Empty,
                        note = t?.note ?? string.Empty,
                        speech = t?.speech ?? string.Empty,
                        summary = t?.summary ?? string.Empty,
                        paperIncluded = t != null && t.paperIncluded,
                        at = t?.at ?? string.Empty
                    };
                }
            }

            return new BridgeNoteDetailPayload
            {
                ok = true,
                error = string.Empty,
                id = note.id ?? string.Empty,
                createdAt = note.createdAt ?? string.Empty,
                updatedAt = note.updatedAt ?? string.Empty,
                problemSummary = note.problemSummary ?? string.Empty,
                concept = note.concept ?? string.Empty,
                lastNote = note.lastNote ?? string.Empty,
                finalAnswer = note.finalAnswer ?? string.Empty,
                status = note.status ?? "in_progress",
                turnCount = note.turnCount > 0 ? note.turnCount : turns.Length,
                promptName = note.promptName ?? string.Empty,
                unitCardId = note.unitCardId ?? string.Empty,
                turns = turns
            };
        }

        private void EnqueueMain(Action action)
        {
            if (action != null)
            {
                mainThreadActions.Enqueue(action);
            }
        }

        private sealed class ClientConnection
        {
            private readonly TcpClient tcp;
            private readonly NetworkStream stream;
            private readonly object sendLock = new object();
            private volatile bool open = true;

            public ClientConnection(TcpClient tcp, NetworkStream stream)
            {
                this.tcp = tcp;
                this.stream = stream;
            }

            public bool IsOpen => open;

            public bool TrySend(byte[] frame)
            {
                if (!open || frame == null)
                {
                    return false;
                }

                lock (sendLock)
                {
                    try
                    {
                        stream.Write(frame, 0, frame.Length);
                        stream.Flush();
                        return true;
                    }
                    catch
                    {
                        open = false;
                        return false;
                    }
                }
            }

            public void Close()
            {
                open = false;
                try
                {
                    stream?.Close();
                }
                catch
                {
                    // ignore
                }

                try
                {
                    tcp?.Close();
                }
                catch
                {
                    // ignore
                }
            }
        }
    }

    internal static class WebSocketHandshake
    {
        private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        public static bool TryUpgrade(NetworkStream stream)
        {
            stream.ReadTimeout = 5000;
            var request = new StringBuilder();
            var buffer = new byte[1];
            while (true)
            {
                int read = stream.Read(buffer, 0, 1);
                if (read <= 0)
                {
                    return false;
                }

                request.Append((char)buffer[0]);
                if (request.Length >= 4 && request.ToString(request.Length - 4, 4) == "\r\n\r\n")
                {
                    break;
                }

                if (request.Length > 8192)
                {
                    return false;
                }
            }

            string raw = request.ToString();
            string key = null;
            using (var reader = new StringReader(raw))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    {
                        key = line.Substring("Sec-WebSocket-Key:".Length).Trim();
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            string accept;
            using (var sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(key + WsGuid));
                accept = Convert.ToBase64String(hash);
            }

            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";

            byte[] responseBytes = Encoding.ASCII.GetBytes(response);
            stream.Write(responseBytes, 0, responseBytes.Length);
            stream.Flush();
            stream.ReadTimeout = Timeout.Infinite;
            return true;
        }
    }

    internal static class WebSocketFraming
    {
        public static byte[] EncodeText(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x81); // FIN + text
                if (payload.Length < 126)
                {
                    ms.WriteByte((byte)payload.Length);
                }
                else if (payload.Length <= ushort.MaxValue)
                {
                    ms.WriteByte(126);
                    ms.WriteByte((byte)((payload.Length >> 8) & 0xFF));
                    ms.WriteByte((byte)(payload.Length & 0xFF));
                }
                else
                {
                    ms.WriteByte(127);
                    for (int i = 7; i >= 0; i--)
                    {
                        ms.WriteByte((byte)((payload.LongLength >> (8 * i)) & 0xFF));
                    }
                }

                ms.Write(payload, 0, payload.Length);
                return ms.ToArray();
            }
        }

        public static bool TryReadText(NetworkStream stream, out string text, out bool closed)
        {
            text = null;
            closed = false;

            if (!stream.DataAvailable)
            {
                return false;
            }

            int b0 = stream.ReadByte();
            if (b0 < 0)
            {
                closed = true;
                return false;
            }

            int b1 = stream.ReadByte();
            if (b1 < 0)
            {
                closed = true;
                return false;
            }

            int opcode = b0 & 0x0F;
            bool masked = (b1 & 0x80) != 0;
            long length = b1 & 0x7F;

            if (length == 126)
            {
                int hi = stream.ReadByte();
                int lo = stream.ReadByte();
                if (hi < 0 || lo < 0)
                {
                    closed = true;
                    return false;
                }

                length = (hi << 8) | lo;
            }
            else if (length == 127)
            {
                length = 0;
                for (int i = 0; i < 8; i++)
                {
                    int part = stream.ReadByte();
                    if (part < 0)
                    {
                        closed = true;
                        return false;
                    }

                    length = (length << 8) | (byte)part;
                }
            }

            byte[] mask = null;
            if (masked)
            {
                mask = new byte[4];
                if (!ReadExact(stream, mask, 0, 4))
                {
                    closed = true;
                    return false;
                }
            }

            if (length > 1024 * 1024)
            {
                closed = true;
                return false;
            }

            var payload = new byte[length];
            if (length > 0 && !ReadExact(stream, payload, 0, (int)length))
            {
                closed = true;
                return false;
            }

            if (masked)
            {
                for (int i = 0; i < payload.Length; i++)
                {
                    payload[i] = (byte)(payload[i] ^ mask[i % 4]);
                }
            }

            if (opcode == 0x8)
            {
                closed = true;
                return false;
            }

            if (opcode == 0x9)
            {
                // ping → pong
                byte[] pong = EncodeControl(0xA, payload);
                try
                {
                    stream.Write(pong, 0, pong.Length);
                }
                catch
                {
                    closed = true;
                }

                return false;
            }

            if (opcode != 0x1)
            {
                return false;
            }

            text = Encoding.UTF8.GetString(payload);
            return true;
        }

        private static byte[] EncodeControl(int opcode, byte[] payload)
        {
            payload = payload ?? Array.Empty<byte>();
            using (var ms = new MemoryStream())
            {
                ms.WriteByte((byte)(0x80 | (opcode & 0x0F)));
                ms.WriteByte((byte)payload.Length);
                if (payload.Length > 0)
                {
                    ms.Write(payload, 0, payload.Length);
                }

                return ms.ToArray();
            }
        }

        private static bool ReadExact(NetworkStream stream, byte[] buffer, int offset, int count)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n = stream.Read(buffer, offset + readTotal, count - readTotal);
                if (n <= 0)
                {
                    return false;
                }

                readTotal += n;
            }

            return true;
        }
    }
}
