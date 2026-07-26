using System;
using System.IO;
using UnityEngine;

namespace MathMentor.Utils
{
    // GCP 서비스 계정 키 JSON (Secrets/google_cloud_tts.json)의 필요한 필드만 매핑한다.
    // JsonUtility는 필드명을 그대로 매칭하므로 snake_case를 유지한다.
    [Serializable]
    public class GoogleCloudServiceAccount
    {
        public string type;
        public string project_id;
        public string private_key;
        public string client_email;
        public string token_uri;

        public bool IsValid =>
            type == "service_account"
            && !string.IsNullOrWhiteSpace(private_key)
            && !string.IsNullOrWhiteSpace(client_email);
    }

    // 프로젝트 루트의 Secrets 폴더에서 GCP 서비스 계정 키를 로드한다.
    // GeminiConfigLoader와 동일한 탐색 순서: Secrets/ / StreamingAssets/
    public static class GoogleCloudCredentialLoader
    {
        private const string SecretsFolderName = "Secrets";
        private const string CredentialFileName = "google_cloud_tts.json";
        private const string DefaultTokenUri = "https://oauth2.googleapis.com/token";

        public static GoogleCloudServiceAccount Load()
        {
            string json = ReadCredentialFile();
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            GoogleCloudServiceAccount account;
            try
            {
                account = JsonUtility.FromJson<GoogleCloudServiceAccount>(json);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[GoogleCloudCredentialLoader] Failed to parse credential JSON: {ex.Message}");
                return null;
            }

            if (account == null || !account.IsValid)
            {
                Debug.LogError(
                    "[GoogleCloudCredentialLoader] Credential JSON is not a valid service account key. " +
                    "Expected fields: type=service_account, private_key, client_email.");
                return null;
            }

            if (string.IsNullOrWhiteSpace(account.token_uri))
            {
                account.token_uri = DefaultTokenUri;
            }

            return account;
        }

        private static string ReadCredentialFile()
        {
            string projectSecretsPath = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", SecretsFolderName, CredentialFileName));

            if (File.Exists(projectSecretsPath))
            {
                return File.ReadAllText(projectSecretsPath);
            }

            string streamingAssetsPath = Path.Combine(Application.streamingAssetsPath, CredentialFileName);
            if (File.Exists(streamingAssetsPath))
            {
                return File.ReadAllText(streamingAssetsPath);
            }

            Debug.LogError(
                "[GoogleCloudCredentialLoader] Service account key not found. " +
                $"Place the JSON key at {SecretsFolderName}/{CredentialFileName} in the project root.");
            return null;
        }
    }
}
