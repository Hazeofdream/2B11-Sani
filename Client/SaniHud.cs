using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.Settings;
using EFT.Settings.Control;
using EFT.UI;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Sani.Client
{
    public enum ImpactMark
    {
        Timer,
        Icon,
        Off
    }

    /// <summary>The text and markers on the screen while you place something, or man or aim a mortar.</summary>
    internal static class SaniHud
    {
        private const int RingPixels = 512;

        public static readonly Color Neutral = new(0.85f, 0.83f, 0.78f);
        private static readonly Color Good = new(0.56f, 0.83f, 0.42f);
        private static readonly Color Busy = new(0.95f, 0.75f, 0.3f);
        private static readonly Color Bad = new(0.9f, 0.33f, 0.27f);

        private static readonly List<(Image Dot, Label Time, RectTransform Cross)> Shells = new();

        private static RectTransform _root;
        private static Label _panel;
        private static RectTransform _map;
        private static Image _blast;
        private static RectTransform _cursor;
        private static Image[] _lines;
        private static Label _label;
        private static Image _barrel;
        private static Image _mortar;
        private static Sprite _ring;
        private static Sprite _dot;

        public static Vector3 North =>
            Singleton<LevelSettings>.Instantiated ? Singleton<LevelSettings>.Instance.NorthVector : Vector3.forward;

        public static void Hide()
        {
            if (_root != null)
            {
                _root.gameObject.SetActive(false);
            }
        }

        /// <param name="line">What is wrong with the spot, or what to do when nothing is.</param>
        /// <param name="isGood">Nothing is wrong with it.</param>
        public static void ShowPlacing(string line, bool isGood)
        {
            if (!Plugin.ControlHints.Value)
            {
                Hide();
            }
            else if (Show(false))
            {
                _panel.Write($"{Paint(line, isGood ? Good : Bad)}\n{GetKey(EGameKey.Shoot)} " +
                             $"{(Plugin.HoldToSetUp.Value ? "Hold to set up" : "Set up")}    Draw a weapon to put it away");
            }
        }

        public static void ShowCarrying()
        {
            if (!Plugin.ControlHints.Value)
            {
                Hide();
            }
            else if (Show(false))
            {
                _panel.Write($"{GetKey(EGameKey.Shoot)} Pick a spot    Draw a weapon to put it away");
            }
        }

        public static void ShowOperator()
        {
            if (!Show(AimView.IsActive))
            {
                return;
            }

            DeployedMortar mortar = MortarOperator.Mortar;
            string crates = MortarOperator.RoundsInCrates > 0 ? $" + {MortarOperator.RoundsInCrates} IN CRATES" : "";
            string rounds = SaniSettings.Current.Mortar.UnlimitedRounds ? "∞" : $"{MortarOperator.RoundsLeft}{crates}";
            bool isHold = Plugin.HoldToAim.Value;
            string zoom = $"[{Plugin.ZoomIn.Value}] [{Plugin.ZoomOut.Value}]".ToUpper();
            string view = !SaniSettings.Current.Mortar.AllowAiming ? "" :
                AimView.IsActive ? $"{GetKey(EGameKey.Aim)} {(isHold ? "Let go to go back" : "Back")}    {zoom} Zoom    " :
                $"{GetKey(EGameKey.Aim)} {(isHold ? "Hold to aim from above" : "Aim from above")}    ";
            string mouse = MortarOperator.HasMouse && !AimView.IsActive ? "Mouse Fine aim    " : "";
            Write($"AZ {GetAzimuth(mortar.Yaw):000.0}°    MIL {GetMils(mortar.Elevation)}    " +
                  $"RANGE {DeployedMortar.GetRange(mortar.Elevation):0} m    ROUNDS {rounds}    {GetStatus()}",
                $"{GetKey(EGameKey.Shoot)} Fire    {view}{mouse}" +
                $"{GetKeys(EAxis.MoveX)} Turn    {GetKeys(EAxis.MoveY)} Raise / lower    " +
                $"{GetKey(EGameKey.Interact)} Get off");
        }

        /// <summary>Puts the markers over the view from above.</summary>
        public static void ShowAim(Camera camera)
        {
            if (!Show(true))
            {
                return;
            }

            DeployedMortar mortar = MortarOperator.Mortar;
            Trajectory path = AimView.Path;
            Color color = !AimView.IsClear ? Bad : mortar.IsLaid && Time.time >= MortarOperator.ReadyAt ? Good : Busy;

            // The ring shows where the blast reaches, on whatever the round hits first.
            float radius = SaniSettings.Current.Explosion.Radius;
            _blast.rectTransform.anchoredPosition = GetScreenPoint(camera, path.End);
            _blast.rectTransform.sizeDelta = Vector2.one *
                (2f * Vector2.Distance(GetScreenPoint(camera, path.End), GetScreenPoint(camera, path.End + camera.transform.right * radius)));
            _blast.color = color;

            _cursor.anchoredPosition = GetScreenPoint(camera, AimView.Cursor);
            foreach (Image line in _lines)
            {
                line.color = color;
            }

            float range = Vector3.Distance(Flatten(AimView.Cursor), Flatten(mortar.Origin));
            _label.Write($"{range:0} m\nAZ {GetAzimuth(mortar.TargetYaw):000.0}°\n{path.Duration:0.0} s");

            Vector3 laid = mortar.GetPoint(Vector3.forward * DeployedMortar.GetRange(mortar.Elevation));
            laid.y = path.End.y;
            _barrel.rectTransform.anchoredPosition = GetScreenPoint(camera, laid);
            _barrel.gameObject.SetActive(!mortar.IsLaid);
            _mortar.rectTransform.anchoredPosition = GetScreenPoint(camera, mortar.Origin);
            ShowShells(camera);
        }

        private static void ShowShells(Camera camera)
        {
            int count = 0;
            foreach (MortarShell shell in MortarManager.Shells)
            {
                if (!shell.IsFlying)
                {
                    continue;
                }

                if (count == Shells.Count)
                {
                    Image dot = CreateImage(_map, "Shell", GetDot(), Vector2.one * 9f);
                    Shells.Add((dot, new Label(_map, "Time", 22f), CreateCross(_map)));
                }

                (Image marker, Label time, RectTransform cross) = Shells[count++];
                // Rounds fly higher than the camera, so this marks the ground below them.
                Vector3 below = shell.Position;
                below.y = shell.Target.y;
                marker.gameObject.SetActive(IsOnScreen(camera, below));
                marker.color = Busy;
                marker.rectTransform.anchoredPosition = GetScreenPoint(camera, below);
                bool isMarked = shell.IsMine && IsOnScreen(camera, shell.Target);
                Vector2 target = GetScreenPoint(camera, shell.Target);
                time.Rect.gameObject.SetActive(isMarked && Plugin.ImpactMark.Value == ImpactMark.Timer);
                time.Write($"{shell.SecondsLeft:0.0}");
                time.Rect.anchoredPosition = target + Vector2.up * 40f;
                cross.gameObject.SetActive(isMarked && Plugin.ImpactMark.Value == ImpactMark.Icon);
                cross.anchoredPosition = target;
            }

            for (int i = count; i < Shells.Count; i++)
            {
                Shells[i].Dot.gameObject.SetActive(false);
                Shells[i].Time.Rect.gameObject.SetActive(false);
                Shells[i].Cross.gameObject.SetActive(false);
            }
        }

        private static void Write(string status, string hints)
        {
            _panel.Write(Plugin.ControlHints.Value ? $"{status}\n{hints}" : status);
        }

        private static string GetStatus()
        {
            if (MortarOperator.IsLoading)
            {
                return Paint("LOADING", Busy);
            }

            float wait = MortarOperator.ReadyAt - Time.time;
            if (wait > 0f)
            {
                return Paint($"RELOADING {wait:0.0}", Busy);
            }

            if (MortarOperator.RoundsLeft + MortarOperator.RoundsInCrates == 0 && !SaniSettings.Current.Mortar.UnlimitedRounds)
            {
                return Paint("NO ROUNDS", Bad);
            }

            if (AimView.IsActive && !AimView.IsClear)
            {
                return Paint("BLOCKED", Bad);
            }

            return MortarOperator.Mortar.IsLaid ? Paint("READY", Good) : Paint("LAYING", Busy);
        }

        /// <summary>By the compass, to a tenth of a degree.</summary>
        public static float GetAzimuth(float yaw)
        {
            float azimuth = Vector3.SignedAngle(Flatten(North), Quaternion.Euler(0f, yaw, 0f) * Vector3.forward, Vector3.up);
            return Mathf.Floor(Mathf.Repeat(azimuth, 360f) * 10f) / 10f;
        }

        /// <summary>NATO mils: 6400 to a full circle.</summary>
        public static int GetMils(float degrees) => Mathf.RoundToInt(degrees * 6400f / 360f);

        public static Vector3 Flatten(Vector3 vector) => new(vector.x, 0f, vector.z);

        private static string Paint(string text, Color color) => $"<color=#{ColorUtility.ToHtmlStringRGB(color)}>{text}</color>";

        private static string GetKey(EGameKey key)
        {
            ControlSettingsGroup settings = Singleton<SettingsManager>.Instance.Control.Settings;
            return $"[{settings.GetKeyName(key, true).ToUpper()}]";
        }

        private static string GetKeys(EAxis axis)
        {
            ControlSettingsGroup settings = Singleton<SettingsManager>.Instance.Control.Settings;
            foreach (AxisGroup group in settings.UserAxisBindings.Value)
            {
                if (group.axisName == axis && group.pairs.Count > 0)
                {
                    AxisGroup.AxisPair pair = group.pairs[0];
                    return $"[{pair.negative.ToShortString()}] [{pair.positive.ToShortString()}]".ToUpper();
                }
            }

            return "";
        }

        public static bool IsOnScreen(Camera camera, Vector3 point)
        {
            Vector3 view = camera.WorldToViewportPoint(point);
            return view.z > 0f && view.x is >= 0f and <= 1f && view.y is >= 0f and <= 1f;
        }

        private static Vector2 GetScreenPoint(Camera camera, Vector3 point) => GetScreenPoint(camera, point, _root);

        /// <summary>From the middle of a layer that fills the screen.</summary>
        public static Vector2 GetScreenPoint(Camera camera, Vector3 point, RectTransform layer)
        {
            // The viewport is the same for any render scale.
            Vector3 view = camera.WorldToViewportPoint(point);
            return Vector2.Scale(new Vector2(view.x - 0.5f, view.y - 0.5f), layer.rect.size);
        }

        private static bool Show(bool hasMap)
        {
            if (_root == null && !Create())
            {
                return false;
            }

            _root.gameObject.SetActive(true);
            _map.gameObject.SetActive(hasMap);
            return true;
        }

        /// <summary>Fills the battle screen, so that menus and the inventory cover it. Null while there is no such screen.</summary>
        public static RectTransform CreateLayer(string name)
        {
            EftBattleUIScreen screen = MonoBehaviourSingleton<CommonUI>.Instantiated
                ? MonoBehaviourSingleton<CommonUI>.Instance.EftBattleUIScreen
                : null;
            if (screen == null)
            {
                return null;
            }

            RectTransform layer = CreateRect(screen.transform, name, Vector2.zero);
            Stretch(layer);
            return layer;
        }

        private static bool Create()
        {
            _root = CreateLayer("Sani");
            if (_root == null)
            {
                return false;
            }

            Shells.Clear();
            _map = CreateRect(_root, "Map", Vector2.zero);
            Stretch(_map);

            _blast = CreateImage(_map, "Blast", GetRing(), Vector2.zero);
            _mortar = CreateImage(_map, "Mortar", GetDot(), Vector2.one * 14f);
            _mortar.color = Neutral;
            _barrel = CreateImage(_map, "Barrel", GetDot(), Vector2.one * 8f);
            _barrel.color = Busy;

            _cursor = CreateRect(_map, "Cursor", Vector2.zero);
            _lines = new Image[5];
            for (int i = 0; i < 4; i++)
            {
                Vector2 direction = i switch { 0 => Vector2.up, 1 => Vector2.right, 2 => Vector2.down, _ => Vector2.left };
                _lines[i] = CreateImage(_cursor, "Line", null, direction.x == 0f ? new Vector2(2f, 16f) : new Vector2(16f, 2f));
                _lines[i].rectTransform.anchoredPosition = direction * 16f;
            }

            _lines[4] = CreateImage(_cursor, "Dot", GetDot(), Vector2.one * 5f);
            _label = new Label(_cursor, "Label", 20f);
            _label.Rect.pivot = new Vector2(0f, 0.5f);
            _label.Rect.anchoredPosition = new Vector2(32f, 0f);

            _panel = new Label(_root, "Panel", 20f);
            _panel.Rect.anchorMin = _panel.Rect.anchorMax = new Vector2(0.5f, 0f);
            _panel.Rect.anchoredPosition = new Vector2(0f, 170f);
            return true;
        }

        public static RectTransform CreateRect(Transform parent, string name, Vector2 size)
        {
            var rect = new GameObject(name, Il2CppType.Of<RectTransform>()).GetComponent<RectTransform>();
            rect.gameObject.layer = parent.gameObject.layer;
            rect.SetParent(parent, false);
            rect.sizeDelta = size;
            return rect;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        public static Image CreateImage(Transform parent, string name, Sprite sprite, Vector2 size)
        {
            var image = CreateRect(parent, name, size).gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>Diagonal, unlike the cursor, with a dark edge so it stands out on any ground.</summary>
        private static RectTransform CreateCross(Transform parent)
        {
            RectTransform cross = CreateRect(parent, "Impact", Vector2.zero);
            foreach ((Color color, Vector2 size) in new[] { (new Color(0f, 0f, 0f, 0.7f), new Vector2(28f, 7f)), (Busy, new Vector2(25f, 3f)) })
            {
                foreach (float angle in new[] { 45f, -45f })
                {
                    Image line = CreateImage(cross, "Line", null, size);
                    line.color = color;
                    line.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
                }
            }

            return cross;
        }

        private static Sprite GetRing() => _ring != null ? _ring : _ring = CreateCircle(RingPixels, RingPixels / 2f - 6f);

        public static Sprite GetDot() => _dot != null ? _dot : _dot = CreateCircle(32, 0f);

        /// <summary>A white ring with smooth edges, or a disc when the hole has no size.</summary>
        private static Sprite CreateCircle(int size, float hole)
        {
            float outer = size / 2f - 1f;
            var pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                float distance = Vector2.Distance(new Vector2(i % size + 0.5f, i / size + 0.5f), Vector2.one * (size / 2f));
                float alpha = Mathf.Clamp01(outer - distance + 0.5f) * (hole > 0f ? Mathf.Clamp01(distance - hole + 0.5f) : 1f);
                pixels[i] = new Color32(255, 255, 255, (byte)(alpha * 255f));
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            texture.SetPixels32(new Il2CppStructArray<Color32>(pixels));
            texture.Apply(true, true);
            Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), Vector2.one / 2f);
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return sprite;
        }

        /// <summary>Text on a dark backing that fits it.</summary>
        internal sealed class Label
        {
            private static readonly Vector2 Padding = new(24f, 12f);

            public readonly RectTransform Rect;
            private readonly TextMeshProUGUI _text;
            private string _written;

            public Label(Transform parent, string name, float fontSize)
            {
                Image backing = CreateImage(parent, name, null, Vector2.zero);
                backing.color = new Color(0f, 0f, 0f, 0.6f);
                Rect = backing.rectTransform;
                _text = CreateRect(Rect, "Text", Vector2.zero).gameObject.AddComponent<TextMeshProUGUI>();
                Stretch(_text.rectTransform);
                _text.font = MonoBehaviourSingleton<GameUI>.Instance.BattleUiPanelExtraction._extractionLabel.font;
                _text.fontSize = fontSize;
                _text.color = Neutral;
                _text.alignment = TextAlignmentOptions.Center;
                _text.raycastTarget = false;
            }

            public void Style(TMP_FontAsset font, Color color)
            {
                _text.color = color;
                if (font != null && _text.font != font)
                {
                    _text.font = font;
                    // It takes up another width now.
                    _written = null;
                }
            }

            public void Write(string text)
            {
                if (text == _written)
                {
                    return;
                }

                _written = text;
                _text.text = text;
                Rect.sizeDelta = new Vector2(_text.preferredWidth, _text.preferredHeight) + Padding;
            }
        }
    }
}
