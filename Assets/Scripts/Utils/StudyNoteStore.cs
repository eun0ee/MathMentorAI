using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MathMentor.Utils
{
    // 학습노트 한 세션(=한 문제 풀이 흐름) 스냅샷.
    // Face/Paper Base64 원문은 저장하지 않는다.
    [Serializable]
    public class StudyNoteRecord
    {
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string updatedAt = string.Empty;
        public string problemSummary = string.Empty;
        public string concept = string.Empty;
        public string lastNote = string.Empty;
        public string finalAnswer = string.Empty;
        public string status = "in_progress"; // in_progress | completed
        public int turnCount;
        public string thumbnailPath = string.Empty;
        public string promptName = string.Empty;
        public string unitCardId = string.Empty;
        // 런타임용. JsonUtility는 List를 직렬화하지 않으므로 디스크에는 DTO 배열로 저장한다.
        [NonSerialized] public List<StudyNoteTurn> turns = new List<StudyNoteTurn>();
    }

    [Serializable]
    public class StudyNoteTurn
    {
        public string role = string.Empty; // user | model
        public string user = string.Empty;
        public string note = string.Empty;
        public string speech = string.Empty;
        public string summary = string.Empty;
        public bool paperIncluded;
        public string at = string.Empty;
    }

    [Serializable]
    internal class StudyNoteRecordDto
    {
        public string id = string.Empty;
        public string createdAt = string.Empty;
        public string updatedAt = string.Empty;
        public string problemSummary = string.Empty;
        public string concept = string.Empty;
        public string lastNote = string.Empty;
        public string finalAnswer = string.Empty;
        public string status = "in_progress";
        public int turnCount;
        public string thumbnailPath = string.Empty;
        public string promptName = string.Empty;
        public string unitCardId = string.Empty;
        public StudyNoteTurn[] turns = Array.Empty<StudyNoteTurn>();
    }

    [Serializable]
    internal class StudyNoteListFile
    {
        public StudyNoteRecordDto[] notes = Array.Empty<StudyNoteRecordDto>();
    }

    // Application.persistentDataPath/study_notes/ 에 JSON으로 저장/로드.
    public class StudyNoteStore
    {
        private const string FolderName = "study_notes";
        private const string IndexFileName = "notes_index.json";

        private readonly string folderPath;
        private readonly string indexPath;

        public StudyNoteStore()
        {
            folderPath = Path.Combine(Application.persistentDataPath, FolderName);
            indexPath = Path.Combine(folderPath, IndexFileName);
            EnsureFolder();
        }

        public string FolderPath => folderPath;

        public List<StudyNoteRecord> ListNotes()
        {
            EnsureFolder();
            List<StudyNoteRecord> result = new List<StudyNoteRecord>();
            if (!File.Exists(indexPath))
            {
                return result;
            }

            try
            {
                string json = File.ReadAllText(indexPath);
                StudyNoteListFile file = JsonUtility.FromJson<StudyNoteListFile>(json);
                if (file?.notes == null)
                {
                    return result;
                }

                for (int i = 0; i < file.notes.Length; i++)
                {
                    result.Add(FromDto(file.notes[i], includeTurns: false));
                }

                result.Sort((a, b) => string.CompareOrdinal(b.updatedAt, a.updatedAt));
                return result;
            }
            catch (Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[StudyNoteStore] ListNotes failed: {ex.Message}");
                return result;
            }
        }

        public StudyNoteRecord LoadNote(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            string path = NotePath(id);
            if (!File.Exists(path))
            {
                List<StudyNoteRecord> all = ListNotes();
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].id == id)
                    {
                        return all[i];
                    }
                }

                return null;
            }

            try
            {
                StudyNoteRecordDto dto = JsonUtility.FromJson<StudyNoteRecordDto>(File.ReadAllText(path));
                return FromDto(dto, includeTurns: true);
            }
            catch (Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[StudyNoteStore] LoadNote failed: {ex.Message}");
                return null;
            }
        }

        public void SaveNote(StudyNoteRecord note)
        {
            if (note == null || string.IsNullOrWhiteSpace(note.id))
            {
                return;
            }

            EnsureFolder();
            if (note.turns == null)
            {
                note.turns = new List<StudyNoteTurn>();
            }

            note.updatedAt = NowIso();
            note.turnCount = note.turns.Count;
            if (string.IsNullOrEmpty(note.createdAt))
            {
                note.createdAt = note.updatedAt;
            }

            try
            {
                StudyNoteRecordDto dto = ToDto(note, includeTurns: true);
                File.WriteAllText(NotePath(note.id), JsonUtility.ToJson(dto, prettyPrint: true));
                UpsertIndex(note);
                MmLog.Log(
                    LogChannel.System,
                    $"[StudyNoteStore] Saved note id={note.id} turns={note.turnCount} status={note.status}");
            }
            catch (Exception ex)
            {
                MmLog.Warn(LogChannel.System, $"[StudyNoteStore] SaveNote failed: {ex.Message}");
            }
        }

        public static StudyNoteRecord CreateNew(
            string problemSummary,
            string concept,
            string promptName = "",
            string unitCardId = "")
        {
            string now = NowIso();
            return new StudyNoteRecord
            {
                id = Guid.NewGuid().ToString("N"),
                createdAt = now,
                updatedAt = now,
                problemSummary = problemSummary ?? string.Empty,
                concept = concept ?? string.Empty,
                promptName = promptName ?? string.Empty,
                unitCardId = unitCardId ?? string.Empty,
                status = "in_progress",
                turns = new List<StudyNoteTurn>()
            };
        }

        public static string NowIso()
        {
            return DateTime.UtcNow.ToString("o");
        }

        public static string FormatDisplayDate(string iso)
        {
            if (string.IsNullOrEmpty(iso))
            {
                return string.Empty;
            }

            if (DateTime.TryParse(iso, out DateTime dt))
            {
                return dt.ToLocalTime().ToString("yyyy.MM.dd");
            }

            return iso;
        }

        private void UpsertIndex(StudyNoteRecord note)
        {
            List<StudyNoteRecord> notes = ListNotes();
            bool found = false;
            for (int i = 0; i < notes.Count; i++)
            {
                if (notes[i].id == note.id)
                {
                    notes[i] = CloneSummary(note);
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                notes.Add(CloneSummary(note));
            }

            notes.Sort((a, b) => string.CompareOrdinal(b.updatedAt, a.updatedAt));
            StudyNoteRecordDto[] dtos = new StudyNoteRecordDto[notes.Count];
            for (int i = 0; i < notes.Count; i++)
            {
                dtos[i] = ToDto(notes[i], includeTurns: false);
            }

            StudyNoteListFile file = new StudyNoteListFile { notes = dtos };
            File.WriteAllText(indexPath, JsonUtility.ToJson(file, prettyPrint: true));
        }

        private static StudyNoteRecord CloneSummary(StudyNoteRecord note)
        {
            return new StudyNoteRecord
            {
                id = note.id,
                createdAt = note.createdAt,
                updatedAt = note.updatedAt,
                problemSummary = note.problemSummary,
                concept = note.concept,
                lastNote = note.lastNote,
                finalAnswer = note.finalAnswer,
                status = note.status,
                turnCount = note.turnCount,
                thumbnailPath = note.thumbnailPath,
                promptName = note.promptName,
                unitCardId = note.unitCardId,
                turns = new List<StudyNoteTurn>()
            };
        }

        private static StudyNoteRecordDto ToDto(StudyNoteRecord note, bool includeTurns)
        {
            StudyNoteTurn[] turns = Array.Empty<StudyNoteTurn>();
            if (includeTurns && note.turns != null && note.turns.Count > 0)
            {
                turns = note.turns.ToArray();
            }

            return new StudyNoteRecordDto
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
                thumbnailPath = note.thumbnailPath ?? string.Empty,
                promptName = note.promptName ?? string.Empty,
                unitCardId = note.unitCardId ?? string.Empty,
                turns = turns
            };
        }

        private static StudyNoteRecord FromDto(StudyNoteRecordDto dto, bool includeTurns)
        {
            if (dto == null)
            {
                return null;
            }

            List<StudyNoteTurn> turns = new List<StudyNoteTurn>();
            if (includeTurns && dto.turns != null)
            {
                turns.AddRange(dto.turns);
            }

            return new StudyNoteRecord
            {
                id = dto.id ?? string.Empty,
                createdAt = dto.createdAt ?? string.Empty,
                updatedAt = dto.updatedAt ?? string.Empty,
                problemSummary = dto.problemSummary ?? string.Empty,
                concept = dto.concept ?? string.Empty,
                lastNote = dto.lastNote ?? string.Empty,
                finalAnswer = dto.finalAnswer ?? string.Empty,
                status = dto.status ?? "in_progress",
                turnCount = dto.turnCount,
                thumbnailPath = dto.thumbnailPath ?? string.Empty,
                promptName = dto.promptName ?? string.Empty,
                unitCardId = dto.unitCardId ?? string.Empty,
                turns = turns
            };
        }

        private string NotePath(string id)
        {
            return Path.Combine(folderPath, id + ".json");
        }

        private void EnsureFolder()
        {
            if (string.IsNullOrEmpty(folderPath))
            {
                return;
            }

            if (!Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }
        }
    }
}
