# MathMentorAI

An AI-powered virtual math tutor built with **Unity 6** and **UniVRM** that recognizes handwritten math problems via dual cameras and provides step-by-step Socratic tutoring through an interactive 3D avatar.

## Overview

- **Multimodal Tutoring Pipeline**: Combines handwritten note capture (paper ROI/SSIM change detection), facial engagement signals (MediaPipe Face Landmarker), speech-to-text, LLM reasoning (Gemini / OpenAI), and neural TTS.
- **Realtime Voice Tutoring**: Supports both **Gemini Live** and **OpenAI Realtime** voice sessions with Korean jamo-based viseme lipsync.
- **Dual-Camera Input**: Separates student face tracking and desk/paper capture (`CameraRole`, `DualCameraManager`).
- **3D VRM Avatar**: Runs VRM 1.0 tutor models with Mixamo animations, expression/emotion feedback, and custom eye material / texture patching utilities.
- **Local Bridge Server**: Exposes a lightweight `MathMentorBridge` server (`BridgeServer`) for connecting external web UI shells and streaming TTS/session state.

## Tech Stack

- **Engine**: Unity `6000.3.10f1` (URP 17.3)
- **Avatar & Animation**: UniVRM (`com.vrmc.gltf`, `com.vrmc.vrm`), Mixamo FBX animations
- **Vision**: MediaPipe Face Landmarker (`face_landmarker_v2.bytes`)
- **AI / Voice**: Google Gemini API, OpenAI API (Chat & Realtime), Google Cloud Text-to-Speech
- **UI**: Unity UI (uGUI), TextMesh Pro, Input System

## Project Structure

```text
Assets/
  Scripts/
    AI/          # GeminiManager, OpenAiTutorClient, OpenAiRealtimeManager, TutorPromptCatalog
    Audio/       # AudioInputManager, AudioOutputController, GoogleCloudTtsManager, GeminiTTSManager
    Avatar/      # AvatarController, VrmAnimLabController, TutorEyeMaterialFix, AvatarClipSet
    Bridge/      # BridgeServer, BridgeMessages (external web shell bridge)
    Camera/      # CameraManager, DualCameraManager, CameraRole
    Editor/      # MainSceneBuilder, HomeSceneAutoRebuild, TutorVrmTexturePatcher, diagnostics
    Managers/    # ConversationManager
    PromptLab/   # PromptLabController
    UI/          # HomeScreenController, UIManager, StitchUiTheme
    Utils/       # StudyNoteStore, PaperChangeDetector, TurnDiagnostics, CredentialLoader, etc.
    Vision/      # FaceSignalAnalyzer
  Scenes/        # HomeScene, MainScene, PromptLabScene, TtsCompareScene, VrmAnimLabScene, ModelTeest
  Models/        # Active VRM tutor models, baked textures, Mixamo animations
  Model_MV/      # Showcase VRM models (0_sample, 3_tutor_fin)
  StreamingAssets/MediaPipe/
Packages/        # manifest.json, packages-lock.json, vendored UniVRM packages
ProjectSettings/ # Unity project settings
```

## Local Setup

1. **Unity Version**: Open the repository with **Unity `6000.3.10f1`**.
2. **MediaPipe Package (gitignored)**: Download `com.github.homuler.mediapipe-0.16.3.tgz` from the MediaPipeUnityPlugin releases and place it at:
   ```text
   Packages/com.github.homuler.mediapipe-0.16.3.tgz
   ```
3. **API Keys & Credentials (never commit)**: Create a `Secrets/` folder at the repository root and add only the keys you use:
   - `Secrets/gemini_api_key.txt` (or `gemini_api_key_paid.txt`)
   - `Secrets/openai_api_key.txt`
   - `Secrets/google_cloud_tts.json` (GCP service account JSON for Cloud TTS)
4. **Scenes**: Build order starts at `Assets/Scenes/HomeScene.unity` and `Assets/Scenes/MainScene.unity` (testing/lab scenes: `PromptLabScene`, `ModelTeest`, `VrmAnimLabScene`).

## License & Third-Party Assets

- `Packages/com.vrmc.gltf` and `Packages/com.vrmc.vrm` retain their upstream licenses (see `Packages/com.vrmc.gltf/LICENSE.md`).
- Bundled TextMesh Pro font/sprite notices remain under `Assets/TextMesh Pro/`.
