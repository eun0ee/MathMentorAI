using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace MathMentor.UI
{
    // Figma 43:111 LoginScreen. Hierarchy의 LoginCanvas를 씬에 저장해 에디터에서 수정한다.
    // 메뉴: MathMentor / Rebuild Home UI Into Scene
    public class HomeScreenController : MonoBehaviour
    {
        private const string RootName = "LoginCanvas";
        private const string MainSceneName = "MainScene";
        private const float RefW = 1440f;
        private const float RefH = 900f;
        private const float SidebarW = 60f;
        private const float CardW = 460f;

        [Header("Scene UI (Hierarchy에서 수정)")]
        [SerializeField] private Canvas loginCanvas;
        [SerializeField] private Button startButton;
        [SerializeField] private List<Button> profileButtons = new List<Button>();
        [SerializeField] private TMP_InputField idField;
        [SerializeField] private TMP_InputField passwordField;

        [Header("Config")]
        [SerializeField] private TMP_FontAsset uiFont;
        [SerializeField] private string mainSceneName = MainSceneName;
        [Tooltip("true면 Play마다 UI를 다시 만든다. 씬에 LoginCanvas가 있으면 false 권장.")]
        [SerializeField] private bool rebuildOnAwake;

        private Texture2D _logoBook;
        private Texture2D _iconLogin;
        private Texture2D _navHome;
        private Texture2D _navBook;
        private Texture2D _navHistory;
        private Texture2D _navSettings;
        private Texture2D _navAstra;
        private bool _wired;

        private void Awake()
        {
            LoadTextures();
            EnsureEventSystem();

            if (rebuildOnAwake || loginCanvas == null)
            {
                RebuildUi();
            }

            WireButtons();
        }

        private void OnDestroy()
        {
            UnwireButtons();
        }

        public void StartStudy()
        {
            string scene = string.IsNullOrWhiteSpace(mainSceneName) ? MainSceneName : mainSceneName.Trim();
            SceneManager.LoadScene(scene);
        }

        /// <summary>
        /// 에디터 메뉴용: LoginCanvas를 Hierarchy에 다시 만들고 SerializeField를 채운다.
        /// </summary>
        public void RebuildUi()
        {
            LoadTextures();
            UnwireButtons();

            Transform existing = transform.Find(RootName);
            if (existing != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(existing.gameObject);
                }
                else
                {
                    DestroyImmediate(existing.gameObject);
                }
            }

            profileButtons.Clear();
            startButton = null;
            idField = null;
            passwordField = null;
            loginCanvas = null;

            GameObject canvasGo = new GameObject(RootName, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            Canvas canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 20;
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(RefW, RefH);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            RectTransform canvasRt = canvasGo.GetComponent<RectTransform>();
            Stretch(canvasRt);

            Image page = canvasGo.AddComponent<Image>();
            page.color = Hex("F1FBF8");
            page.raycastTarget = false;

            BuildSidebar(canvasRt);
            BuildMain(canvasRt);

            loginCanvas = canvas;
            _wired = false;
        }

        private void WireButtons()
        {
            if (_wired)
            {
                return;
            }

            if (startButton != null)
            {
                startButton.onClick.RemoveListener(StartStudy);
                startButton.onClick.AddListener(StartStudy);
            }

            if (profileButtons != null)
            {
                for (int i = 0; i < profileButtons.Count; i++)
                {
                    if (profileButtons[i] == null)
                    {
                        continue;
                    }

                    profileButtons[i].onClick.RemoveListener(StartStudy);
                    profileButtons[i].onClick.AddListener(StartStudy);
                }
            }

            _wired = true;
        }

        private void UnwireButtons()
        {
            if (!_wired)
            {
                return;
            }

            if (startButton != null)
            {
                startButton.onClick.RemoveListener(StartStudy);
            }

            if (profileButtons != null)
            {
                for (int i = 0; i < profileButtons.Count; i++)
                {
                    if (profileButtons[i] != null)
                    {
                        profileButtons[i].onClick.RemoveListener(StartStudy);
                    }
                }
            }

            _wired = false;
        }

        private void BuildSidebar(RectTransform parent)
        {
            RectTransform side = CreatePanel("Sidebar", parent);
            side.anchorMin = new Vector2(0f, 0f);
            side.anchorMax = new Vector2(0f, 1f);
            side.pivot = new Vector2(0f, 0.5f);
            side.sizeDelta = new Vector2(SidebarW, 0f);
            side.anchoredPosition = Vector2.zero;

            Image bg = side.gameObject.AddComponent<Image>();
            bg.color = Color.white;
            Outline border = side.gameObject.AddComponent<Outline>();
            border.effectColor = new Color(0f, 0f, 0f, 0.15f);
            border.effectDistance = new Vector2(1f, 0f);

            RectTransform astra = CreatePanel("Astra", side);
            astra.anchorMin = new Vector2(0.5f, 1f);
            astra.anchorMax = new Vector2(0.5f, 1f);
            astra.pivot = new Vector2(0.5f, 1f);
            astra.sizeDelta = new Vector2(32f, 32f);
            astra.anchoredPosition = new Vector2(0f, -12f);
            AddIcon(astra, _navAstra);

            string[] navIds = { "Home", "Book", "History" };
            Texture2D[] navTextures = { _navHome, _navBook, _navHistory };
            for (int i = 0; i < navIds.Length; i++)
            {
                bool active = i == 0;
                RectTransform btn = CreatePanel("Nav_" + navIds[i], side);
                btn.anchorMin = new Vector2(0.5f, 1f);
                btn.anchorMax = new Vector2(0.5f, 1f);
                btn.pivot = new Vector2(0.5f, 1f);
                btn.sizeDelta = new Vector2(48f, 48f);
                btn.anchoredPosition = new Vector2(0f, -(56f + i * 56f));

                Image btnBg = btn.gameObject.AddComponent<Image>();
                btnBg.sprite = StitchUiTheme.GetRoundedSprite();
                btnBg.type = Image.Type.Sliced;
                btnBg.color = active ? Hex("DDF6F1") : new Color(1f, 1f, 1f, 0.01f);

                RectTransform icon = CreatePanel("Icon", btn);
                icon.anchorMin = icon.anchorMax = new Vector2(0.5f, 0.5f);
                icon.sizeDelta = new Vector2(24f, 24f);
                icon.anchoredPosition = Vector2.zero;
                RawImage iconImg = AddIcon(icon, navTextures[i]);
                if (iconImg != null)
                {
                    iconImg.color = active ? new Color(1f, 1f, 1f, 0.85f) : new Color(1f, 1f, 1f, 0.5f);
                }
            }

            RectTransform settings = CreatePanel("Settings", side);
            settings.anchorMin = new Vector2(0.5f, 0f);
            settings.anchorMax = new Vector2(0.5f, 0f);
            settings.pivot = new Vector2(0.5f, 0f);
            settings.sizeDelta = new Vector2(48f, 48f);
            settings.anchoredPosition = new Vector2(0f, 52f);
            Image settingsBg = settings.gameObject.AddComponent<Image>();
            settingsBg.color = new Color(1f, 1f, 1f, 0.01f);
            RectTransform settingsIcon = CreatePanel("Icon", settings);
            settingsIcon.anchorMin = settingsIcon.anchorMax = new Vector2(0.5f, 0.5f);
            settingsIcon.sizeDelta = new Vector2(24f, 24f);
            AddIcon(settingsIcon, _navSettings);

            RectTransform avatar = CreatePanel("AvatarGW", side);
            avatar.anchorMin = new Vector2(0.5f, 0f);
            avatar.anchorMax = new Vector2(0.5f, 0f);
            avatar.pivot = new Vector2(0.5f, 0f);
            avatar.sizeDelta = new Vector2(32f, 32f);
            avatar.anchoredPosition = new Vector2(0f, 12f);
            Image avBg = avatar.gameObject.AddComponent<Image>();
            avBg.sprite = StitchUiTheme.GetRoundedSprite();
            avBg.type = Image.Type.Sliced;
            avBg.pixelsPerUnitMultiplier = 0.35f;
            avBg.color = Hex("67CFC3");
            AddLabel(avatar, "GW", 14f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
        }

        private void BuildMain(RectTransform parent)
        {
            RectTransform main = CreatePanel("Main", parent);
            main.anchorMin = new Vector2(0f, 0f);
            main.anchorMax = new Vector2(1f, 1f);
            main.offsetMin = new Vector2(SidebarW, 0f);
            main.offsetMax = Vector2.zero;

            float brandH = 120f;
            float cardH = 600f;
            float stackH = brandH + cardH;
            float cardTopFromCenter = stackH * 0.5f - brandH;

            RectTransform brand = CreatePanel("Brand", main);
            brand.anchorMin = brand.anchorMax = new Vector2(0.5f, 0.5f);
            brand.pivot = new Vector2(0.5f, 1f);
            brand.sizeDelta = new Vector2(200f, brandH);
            brand.anchoredPosition = new Vector2(0f, stackH * 0.5f);

            RectTransform logoBox = CreatePanel("LogoBox", brand);
            logoBox.anchorMin = logoBox.anchorMax = new Vector2(0.5f, 1f);
            logoBox.pivot = new Vector2(0.5f, 1f);
            logoBox.sizeDelta = new Vector2(52f, 52f);
            logoBox.anchoredPosition = new Vector2(0f, 0f);
            Image logoBg = logoBox.gameObject.AddComponent<Image>();
            logoBg.sprite = StitchUiTheme.GetRoundedSprite();
            logoBg.type = Image.Type.Sliced;
            logoBg.pixelsPerUnitMultiplier = 0.7f;
            logoBg.color = Hex("67CFC3");
            RectTransform logoIcon = CreatePanel("LogoIcon", logoBox);
            logoIcon.anchorMin = logoIcon.anchorMax = new Vector2(0.5f, 0.5f);
            logoIcon.sizeDelta = new Vector2(26f, 26f);
            AddIcon(logoIcon, _logoBook);

            RectTransform title = CreatePanel("Title", brand);
            title.anchorMin = title.anchorMax = new Vector2(0.5f, 1f);
            title.pivot = new Vector2(0.5f, 1f);
            title.sizeDelta = new Vector2(200f, 33f);
            title.anchoredPosition = new Vector2(0f, -64f);
            AddLabel(title, "Math Mate", 22f, FontStyles.Bold, Hex("262A2D"), TextAlignmentOptions.Center);

            RectTransform tagline = CreatePanel("Tagline", brand);
            tagline.anchorMin = tagline.anchorMax = new Vector2(0.5f, 1f);
            tagline.pivot = new Vector2(0.5f, 1f);
            tagline.sizeDelta = new Vector2(220f, 20f);
            tagline.anchoredPosition = new Vector2(0f, -100f);
            AddLabel(tagline, "버추얼 AI 수학 튜터", 13f, FontStyles.Normal, Hex("7A8387"), TextAlignmentOptions.Center);

            RectTransform card = CreatePanel("LoginCard", main);
            card.anchorMin = card.anchorMax = new Vector2(0.5f, 0.5f);
            card.pivot = new Vector2(0.5f, 1f);
            card.sizeDelta = new Vector2(CardW, cardH);
            card.anchoredPosition = new Vector2(0f, cardTopFromCenter - 12f);

            Image cardBg = card.gameObject.AddComponent<Image>();
            cardBg.sprite = StitchUiTheme.GetRoundedSprite();
            cardBg.type = Image.Type.Sliced;
            cardBg.pixelsPerUnitMultiplier = 0.55f;
            cardBg.color = Color.white;
            Shadow shadow = card.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(103f / 255f, 207f / 255f, 195f / 255f, 0.18f);
            shadow.effectDistance = new Vector2(0f, -3f);

            float y = -36f;
            float contentW = CardW - 72f;
            float left = 36f;

            y = PlaceText(card, "로그인", 20f, FontStyles.Bold, Hex("262A2D"), left, y, contentW, 30f);
            y -= 6f;
            y = PlaceText(card, "오늘도 함께 수학 문제를 풀어볼까요?", 13f, FontStyles.Normal, Hex("7A8387"), left, y, contentW, 20f);
            y -= 28f;

            y = PlaceField(card, "학생 아이디", "아이디를 입력하세요", left, y, contentW, false, out idField);
            y -= 16f;
            y = PlaceField(card, "비밀번호", "비밀번호를 입력하세요", left, y, contentW, true, out passwordField);
            y -= 24f;

            RectTransform startBtn = CreatePanel("StartButton", card);
            startBtn.anchorMin = startBtn.anchorMax = new Vector2(0f, 1f);
            startBtn.pivot = new Vector2(0f, 1f);
            startBtn.sizeDelta = new Vector2(contentW, 40f);
            startBtn.anchoredPosition = new Vector2(left, y);
            Image startBg = startBtn.gameObject.AddComponent<Image>();
            startBg.sprite = StitchUiTheme.GetRoundedSprite();
            startBg.type = Image.Type.Sliced;
            startBg.pixelsPerUnitMultiplier = 0.25f;
            startBg.color = Hex("67CFC3");
            startButton = startBtn.gameObject.AddComponent<Button>();
            startButton.targetGraphic = startBg;

            RectTransform startIcon = CreatePanel("Icon", startBtn);
            startIcon.anchorMin = startIcon.anchorMax = new Vector2(0.5f, 0.5f);
            startIcon.sizeDelta = new Vector2(16f, 16f);
            startIcon.anchoredPosition = new Vector2(-42f, 0f);
            AddIcon(startIcon, _iconLogin);

            RectTransform startLabel = CreatePanel("Label", startBtn);
            startLabel.anchorMin = new Vector2(0f, 0f);
            startLabel.anchorMax = new Vector2(1f, 1f);
            startLabel.offsetMin = new Vector2(24f, 0f);
            startLabel.offsetMax = new Vector2(-8f, 0f);
            AddLabel(startLabel, "시작하기", 16f, FontStyles.Normal, Color.white, TextAlignmentOptions.Center);

            y -= 40f + 28f;

            y = PlaceText(card, "최근 사용한 프로필", 12f, FontStyles.Normal, Hex("7A8387"), left, y, contentW, 18f);
            y -= 12f;

            float profileW = (contentW - 24f) / 3f;
            string[] initials = { "GW", "JH", "MS" };
            string[] names = { "가원", "지호", "민서" };
            string[] grades = { "3학년", "4학년", "2학년" };
            for (int i = 0; i < 3; i++)
            {
                RectTransform profile = CreatePanel("Profile_" + initials[i], card);
                profile.anchorMin = profile.anchorMax = new Vector2(0f, 1f);
                profile.pivot = new Vector2(0f, 1f);
                profile.sizeDelta = new Vector2(profileW, 120f);
                profile.anchoredPosition = new Vector2(left + i * (profileW + 12f), y);

                Image pBg = profile.gameObject.AddComponent<Image>();
                pBg.sprite = StitchUiTheme.GetRoundedSprite();
                pBg.type = Image.Type.Sliced;
                pBg.pixelsPerUnitMultiplier = 0.75f;
                pBg.color = Hex("F1FBF8");
                Outline pOutline = profile.gameObject.AddComponent<Outline>();
                pOutline.effectColor = Hex("E4EAE8");
                pOutline.effectDistance = new Vector2(1f, -1f);

                Button pBtn = profile.gameObject.AddComponent<Button>();
                pBtn.targetGraphic = pBg;
                profileButtons.Add(pBtn);

                RectTransform circle = CreatePanel("Circle", profile);
                circle.anchorMin = circle.anchorMax = new Vector2(0.5f, 1f);
                circle.pivot = new Vector2(0.5f, 1f);
                circle.sizeDelta = new Vector2(40f, 40f);
                circle.anchoredPosition = new Vector2(0f, -16f);
                Image cBg = circle.gameObject.AddComponent<Image>();
                cBg.sprite = StitchUiTheme.GetRoundedSprite();
                cBg.type = Image.Type.Sliced;
                cBg.pixelsPerUnitMultiplier = 0.3f;
                cBg.color = Hex("67CFC3");
                AddLabel(circle, initials[i], 14f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);

                RectTransform nameRt = CreatePanel("Name", profile);
                nameRt.anchorMin = nameRt.anchorMax = new Vector2(0.5f, 1f);
                nameRt.pivot = new Vector2(0.5f, 1f);
                nameRt.sizeDelta = new Vector2(profileW - 8f, 22f);
                nameRt.anchoredPosition = new Vector2(0f, -64f);
                AddLabel(nameRt, names[i], 14f, FontStyles.Bold, Hex("262A2D"), TextAlignmentOptions.Center);

                RectTransform gradeRt = CreatePanel("Grade", profile);
                gradeRt.anchorMin = gradeRt.anchorMax = new Vector2(0.5f, 1f);
                gradeRt.pivot = new Vector2(0.5f, 1f);
                gradeRt.sizeDelta = new Vector2(profileW - 8f, 18f);
                gradeRt.anchoredPosition = new Vector2(0f, -86f);
                AddLabel(gradeRt, grades[i], 11f, FontStyles.Normal, Hex("7A8387"), TextAlignmentOptions.Center);
            }

            y -= 120f + 20f;

            RectTransform guardian = CreatePanel("Guardian", card);
            guardian.anchorMin = guardian.anchorMax = new Vector2(0.5f, 1f);
            guardian.pivot = new Vector2(0.5f, 1f);
            guardian.sizeDelta = new Vector2(contentW, 32f);
            guardian.anchoredPosition = new Vector2(0f, y);
            AddLabel(guardian, "보호자 / 교사 접속", 12f, FontStyles.Normal, Hex("67CFC3"), TextAlignmentOptions.Center);
        }

        private float PlaceText(
            RectTransform parent,
            string text,
            float size,
            FontStyles style,
            Color color,
            float left,
            float y,
            float width,
            float height)
        {
            RectTransform rt = CreatePanel("Text", parent);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(width, height);
            rt.anchoredPosition = new Vector2(left, y);
            AddLabel(rt, text, size, style, color, TextAlignmentOptions.Left);
            return y - height;
        }

        private float PlaceField(
            RectTransform parent,
            string label,
            string placeholder,
            float left,
            float y,
            float width,
            bool password,
            out TMP_InputField field)
        {
            y = PlaceText(parent, label, 14f, FontStyles.Normal, new Color(0f, 0f, 0f, 0.85f), left, y, width, 20f);
            y -= 6f;

            RectTransform fieldRt = CreatePanel("Field_" + label, parent);
            fieldRt.anchorMin = fieldRt.anchorMax = new Vector2(0f, 1f);
            fieldRt.pivot = new Vector2(0f, 1f);
            fieldRt.sizeDelta = new Vector2(width, 42f);
            fieldRt.anchoredPosition = new Vector2(left, y);

            Image fieldBg = fieldRt.gameObject.AddComponent<Image>();
            fieldBg.sprite = StitchUiTheme.GetRoundedSprite();
            fieldBg.type = Image.Type.Sliced;
            fieldBg.pixelsPerUnitMultiplier = 0.9f;
            fieldBg.color = new Color(0f, 0f, 0f, 0.05f);

            field = fieldRt.gameObject.AddComponent<TMP_InputField>();
            RectTransform textArea = CreatePanel("TextArea", fieldRt);
            Stretch(textArea);
            textArea.offsetMin = new Vector2(12f, 8f);
            textArea.offsetMax = new Vector2(-12f, -8f);

            TextMeshProUGUI text = AddLabel(textArea, string.Empty, 16f, FontStyles.Normal, Hex("262A2D"), TextAlignmentOptions.Left);
            text.raycastTarget = true;
            TextMeshProUGUI ph = AddLabel(textArea, placeholder, 16f, FontStyles.Normal, new Color(0f, 0f, 0f, 0.45f), TextAlignmentOptions.Left);
            ph.raycastTarget = false;

            field.textViewport = textArea;
            field.textComponent = text;
            field.placeholder = ph;
            field.fontAsset = uiFont;
            field.contentType = password ? TMP_InputField.ContentType.Password : TMP_InputField.ContentType.Standard;
            field.pointSize = 16f;

            return y - 42f;
        }

        private void LoadTextures()
        {
            _logoBook = Resources.Load<Texture2D>("MathMate/Login/logo-book");
            _iconLogin = Resources.Load<Texture2D>("MathMate/Login/icon-login");
            _navHome = Resources.Load<Texture2D>("MathMate/Login/nav-home");
            _navBook = Resources.Load<Texture2D>("MathMate/Login/nav-book");
            _navHistory = Resources.Load<Texture2D>("MathMate/Login/nav-history");
            _navSettings = Resources.Load<Texture2D>("MathMate/Login/nav-settings");
            _navAstra = Resources.Load<Texture2D>("MathMate/Login/nav-astra");
        }

        private static RawImage AddIcon(RectTransform parent, Texture2D texture)
        {
            RawImage img = parent.gameObject.GetComponent<RawImage>();
            if (img == null)
            {
                img = parent.gameObject.AddComponent<RawImage>();
            }

            img.texture = texture;
            img.color = Color.white;
            img.raycastTarget = false;
            return img;
        }

        private TextMeshProUGUI AddLabel(
            RectTransform parent,
            string text,
            float fontSize,
            FontStyles style,
            Color color,
            TextAlignmentOptions align)
        {
            GameObject go = new GameObject("TMP", typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            Stretch(rt);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (uiFont != null)
            {
                tmp.font = uiFont;
            }

            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static RectTransform CreatePanel(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go.GetComponent<RectTransform>();
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.localScale = Vector3.one;
        }

        private static Color Hex(string hex)
        {
            if (ColorUtility.TryParseHtmlString("#" + hex, out Color c))
            {
                return c;
            }

            return Color.white;
        }

        private static void EnsureEventSystem()
        {
            if (Object.FindFirstObjectByType<EventSystem>() != null)
            {
                return;
            }

            GameObject go = new GameObject("EventSystem");
            go.AddComponent<EventSystem>();
            go.AddComponent<InputSystemUIInputModule>();
        }
    }
}
