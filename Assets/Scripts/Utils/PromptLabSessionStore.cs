using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MathMentor.Utils
{
    // Prompt Lab 세션 스냅샷. 모델·리즈닝·프롬프트·대화 전체를 로컬 JSON으로 남긴다.
    // Face/Paper Base64는 저장하지 않는다.
    [Serializable]
    public class PromptLabTurn
    {
        public string role = string.Empty; // user | model
        public string user = string.Empty;
        public string summary = string.Empty;
        public string concept = string.Empty;
        public string note = string.Empty;
        public string speech = string.Empty;
        public string emotion = string.Empty;
        public bool completed;
        public bool paperIncluded;
        public string paperStatus = string.Empty;
        public string faceSignal = string.Empty;
        public string at = string.Empty;
    }

    [Serializable]
    public class PromptLabSession
    {
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string endedAt = string.Empty;
        public string promptName = string.Empty;
        public string promptBaseText = string.Empty;
        public string unitCardText = string.Empty;
        public string unitCardId = string.Empty;
        public string promptText = string.Empty; // merged system prompt actually sent
        public string provider = string.Empty;
        public string modelName = string.Empty;
        public string reasoningEffort = string.Empty;
        public string endReason = string.Empty; // completed | manual
        public int turnCount;
        [NonSerialized] public List<PromptLabTurn> turns = new List<PromptLabTurn>();
    }

    [Serializable]
    internal class PromptLabSessionDto
    {
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string endedAt = string.Empty;
        public string promptName = string.Empty;
        public string promptBaseText = string.Empty;
        public string unitCardText = string.Empty;
        public string unitCardId = string.Empty;
        public string promptText = string.Empty;
        public string provider = string.Empty;
        public string modelName = string.Empty;
        public string reasoningEffort = string.Empty;
        public string endReason = string.Empty;
        public int turnCount;
        public PromptLabTurn[] turns = Array.Empty<PromptLabTurn>();
    }

    [Serializable]
    internal class PromptLabIndexFile
    {
        public PromptLabSessionDto[] sessions = Array.Empty<PromptLabSessionDto>();
    }

    public class PromptLabSessionStore
    {
        private const string FolderName = "prompt_lab_sessions";
        private const string IndexFileName = "sessions_index.json";

        private readonly string folderPath;
        private readonly string indexPath;

        public PromptLabSessionStore()
        {
            folderPath = Path.Combine(Application.persistentDataPath, FolderName);
            indexPath = Path.Combine(folderPath, IndexFileName);
            EnsureFolder();
        }

        public string FolderPath => folderPath;

        public string SaveSession(PromptLabSession session)
        {
            if (session == null)
            {
                return string.Empty;
            }

            EnsureFolder();

            if (string.IsNullOrWhiteSpace(session.id))
            {
                session.id = "plab_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            }

            if (string.IsNullOrWhiteSpace(session.endedAt))
            {
                session.endedAt = DateTime.UtcNow.ToString("o");
            }

            session.turnCount = session.turns != null ? session.turns.Count : 0;

            var dto = ToDto(session);
            string path = Path.Combine(folderPath, session.id + ".json");
            File.WriteAllText(path, JsonUtility.ToJson(dto, true));
            UpsertIndex(dto);
            return path;
        }

        private void UpsertIndex(PromptLabSessionDto dto)
        {
            PromptLabIndexFile index = LoadIndex();
            var list = new List<PromptLabSessionDto>();
            if (index.sessions != null)
            {
                for (int i = 0; i < index.sessions.Length; i++)
                {
                    if (index.sessions[i] != null && index.sessions[i].id != dto.id)
                    {
                        // index에는 프롬프트 전문을 넣지 않아 목록을 가볍게 유지
                        var slim = CloneSlim(index.sessions[i]);
                        list.Add(slim);
                    }
                }
            }

            list.Insert(0, CloneSlim(dto));
            index.sessions = list.ToArray();
            File.WriteAllText(indexPath, JsonUtility.ToJson(index, true));
        }

        private static PromptLabSessionDto CloneSlim(PromptLabSessionDto src)
        {
            return new PromptLabSessionDto
            {
                id = src.id,
                createdAt = src.createdAt,
                endedAt = src.endedAt,
                promptName = src.promptName,
                promptBaseText = string.Empty,
                unitCardText = string.Empty,
                unitCardId = string.Empty,
                promptText = string.Empty,
                provider = src.provider,
                modelName = src.modelName,
                reasoningEffort = src.reasoningEffort,
                endReason = src.endReason,
                turnCount = src.turnCount,
                turns = Array.Empty<PromptLabTurn>()
            };
        }

        private PromptLabIndexFile LoadIndex()
        {
            if (!File.Exists(indexPath))
            {
                return new PromptLabIndexFile();
            }

            try
            {
                return JsonUtility.FromJson<PromptLabIndexFile>(File.ReadAllText(indexPath))
                       ?? new PromptLabIndexFile();
            }
            catch
            {
                return new PromptLabIndexFile();
            }
        }

        private static PromptLabSessionDto ToDto(PromptLabSession session)
        {
            return new PromptLabSessionDto
            {
                id = session.id,
                createdAt = session.createdAt,
                endedAt = session.endedAt,
                promptName = session.promptName,
                promptBaseText = session.promptBaseText,
                unitCardText = session.unitCardText,
                unitCardId = session.unitCardId,
                promptText = session.promptText,
                provider = session.provider,
                modelName = session.modelName,
                reasoningEffort = session.reasoningEffort,
                endReason = session.endReason,
                turnCount = session.turnCount,
                turns = session.turns != null ? session.turns.ToArray() : Array.Empty<PromptLabTurn>()
            };
        }

        private void EnsureFolder()
        {
            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }
        }
    }
}
