using UnityEngine;
using UnityEngine.UI;

namespace MathMentor.UI
{
    // Stitch Math Mentor Dashboard 디자인 토큰 + claymorphism 헬퍼.
    public static class StitchUiTheme
    {
        public static readonly Color Background = Hex("FBF9F1");
        public static readonly Color Surface = Hex("FBF9F1");
        public static readonly Color SurfaceLowest = Hex("FFFFFF");
        public static readonly Color SurfaceContainer = Hex("F0EEE6");
        public static readonly Color SurfaceContainerHigh = Hex("EAE8E0");
        public static readonly Color SurfaceContainerLow = Hex("F5F4EC");
        public static readonly Color OnSurface = Hex("1B1C17");
        public static readonly Color OnSurfaceVariant = Hex("4F4632");
        public static readonly Color OutlineVariant = Hex("D4C5AB");
        public static readonly Color Primary = Hex("785900");
        public static readonly Color PrimaryContainer = Hex("FFC107");
        public static readonly Color OnPrimaryContainer = Hex("6D5100");
        public static readonly Color PrimaryFixed = Hex("FFDF9E");
        public static readonly Color Secondary = Hex("9F4122");
        public static readonly Color SecondaryFixed = Hex("FFDBD0");
        public static readonly Color SecondaryFixedDim = Hex("FFB59E");
        public static readonly Color OnSecondaryContainer = Hex("722104");
        public static readonly Color OnSecondaryFixed = Hex("3A0B00");
        public static readonly Color Tertiary = Hex("006E1C");
        public static readonly Color TertiaryContainer = Hex("7CE17B");
        public static readonly Color TertiaryFixedDim = Hex("78DC77");
        public static readonly Color OnTertiaryContainer = Hex("006419");
        public static readonly Color CameraPlaceholder = Hex("E4E3DB");

        // Figma StudyScreen / HomeScreen teal accents (Math Mate)
        public static readonly Color StudyBackground = Hex("F5F8F7");
        public static readonly Color StudyTeal = Hex("67CFC3");
        public static readonly Color StudyTealDeep = Hex("3EAAA0");
        public static readonly Color StudyTealLight = Hex("DDF6F1");
        public static readonly Color StudyTealSoft = Hex("F1FBF8");
        public static readonly Color StudyInk = Hex("262A2D");
        public static readonly Color StudyMuted = Hex("7A8387");
        public static readonly Color StudyHairline = Hex("E4EAE8");
        public static readonly Color StudyChatUser = Hex("67CFC3");
        public static readonly Color StudyAvatarHole = Hex("EDF1F0");
        public static readonly Color StudySurface = Hex("FFFFFF");

        // claymorphism 그림자 색
        public static readonly Color ClayShadow = new Color(0.42f, 0.32f, 0.18f, 0.20f);
        public static readonly Color ClayHighlight = new Color(1f, 1f, 1f, 0.65f);
        public static readonly Color ClayInset = new Color(0.35f, 0.28f, 0.15f, 0.18f);

        private static Sprite roundedSprite;

        public static Sprite GetRoundedSprite()
        {
            if (roundedSprite != null)
            {
                return roundedSprite;
            }

            const int size = 64;
            const int radius = 18;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;

            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    pixels[y * size + x] = IsInsideRoundedRect(x, y, size, radius)
                        ? new Color32(255, 255, 255, 255)
                        : new Color32(0, 0, 0, 0);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);

            roundedSprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));

            return roundedSprite;
        }

        // Image에 둥근 스프라이트와 이중 그림자를 적용해 clay 느낌을 낸다.
        public static void ApplyClayRaised(Image image, bool emphasize = false)
        {
            if (image == null)
            {
                return;
            }

            image.sprite = GetRoundedSprite();
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = emphasize ? 0.85f : 1f;

            ClearUiEffects(image.gameObject);
            AddShadow(image.gameObject, ClayShadow, new Vector2(5f, -7f));
            AddShadow(image.gameObject, ClayHighlight, new Vector2(-3f, 4f));
        }

        // 오목하게 들어간 입력창/필 스타일.
        public static void ApplyClayInset(Image image)
        {
            if (image == null)
            {
                return;
            }

            image.sprite = GetRoundedSprite();
            image.type = Image.Type.Sliced;

            ClearUiEffects(image.gameObject);
            AddShadow(image.gameObject, ClayInset, new Vector2(-2f, 3f));
            AddShadow(image.gameObject, new Color(1f, 1f, 1f, 0.35f), new Vector2(2f, -2f));
        }

        public static void ApplyClayBorder(Image image, Color borderColor)
        {
            if (image == null)
            {
                return;
            }

            Outline outline = image.GetComponent<Outline>();
            if (outline == null)
            {
                outline = image.gameObject.AddComponent<Outline>();
            }

            outline.effectColor = borderColor;
            outline.effectDistance = new Vector2(3f, -3f);
            outline.useGraphicAlpha = true;
        }

        private static void ClearUiEffects(GameObject target)
        {
            Shadow[] shadows = target.GetComponents<Shadow>();
            for (int i = shadows.Length - 1; i >= 0; i--)
            {
                if (shadows[i] is Outline)
                {
                    continue;
                }

                if (Application.isPlaying)
                {
                    Object.Destroy(shadows[i]);
                }
                else
                {
                    Object.DestroyImmediate(shadows[i]);
                }
            }
        }

        private static void AddShadow(GameObject target, Color color, Vector2 distance)
        {
            Shadow shadow = target.AddComponent<Shadow>();
            shadow.effectColor = color;
            shadow.effectDistance = distance;
            shadow.useGraphicAlpha = true;
        }

        private static bool IsInsideRoundedRect(int x, int y, int size, int radius)
        {
            int max = size - 1;
            int cx = x;
            int cy = y;

            if (cx >= radius && cx <= max - radius)
            {
                return true;
            }

            if (cy >= radius && cy <= max - radius)
            {
                return true;
            }

            int dx = 0;
            int dy = 0;

            if (cx < radius && cy < radius)
            {
                dx = radius - cx;
                dy = radius - cy;
            }
            else if (cx > max - radius && cy < radius)
            {
                dx = cx - (max - radius);
                dy = radius - cy;
            }
            else if (cx < radius && cy > max - radius)
            {
                dx = radius - cx;
                dy = cy - (max - radius);
            }
            else if (cx > max - radius && cy > max - radius)
            {
                dx = cx - (max - radius);
                dy = cy - (max - radius);
            }
            else
            {
                return true;
            }

            return (dx * dx) + (dy * dy) <= radius * radius;
        }

        private static Color Hex(string hex)
        {
            if (ColorUtility.TryParseHtmlString("#" + hex, out Color color))
            {
                return color;
            }

            return Color.white;
        }
    }
}
