using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Communications;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Sani.Client
{
    /// <summary>Targets marked with a rangefinder, for everyone who has a mortar or is close to one.</summary>
    public static class TargetMarks
    {
        private const float CheckSeconds = 0.5f;
        private const float RepeatSeconds = 1f;

        // One for each player: marking again moves it.
        private static readonly Dictionary<string, (TargetMark Mark, float Until)> Marks = new();

        private static DeployedMortar _mortar;
        private static bool _hasMortar;
        private static float _nextCheck;
        private static float _nextMark;

        internal static PingStyle Style => MortarManager.Network?.PingStyle ??
            new PingStyle { Color = Color.white, Size = 1f, Sound = EUISoundType.QuestSubTrackComplete };

        /// <returns>True when the command was for marking a target.</returns>
        internal static bool OnCommand(ECommand command)
        {
            if (command != ECommand.ToggleShooting)
            {
                return false;
            }

            Player player = GamePlayerOwner.MyPlayer;
            var controller = player != null ? player.HandsController.As<PortableRangeFinderController>() : null;
            if (controller == null || !controller.IsAiming || !player.HealthController.IsAlive)
            {
                return false;
            }

            if (Time.time >= _nextMark)
            {
                _nextMark = Time.time + RepeatSeconds;
                MarkTarget(player, controller._rangeFinderController);
            }

            return true;
        }

        public static void OnMark(TargetMark mark)
        {
            if (Plugin.IsHeadless)
            {
                return;
            }

            MortarManager.UpdateWorld();
            Marks[mark.PlayerId] = (mark, Time.time + SaniSettings.Current.Mortar.MarkSeconds);

            Player player = GamePlayerOwner.MyPlayer;
            if (player == null || mark.PlayerId == player.ProfileId)
            {
                return;
            }

            CheckMortar(player);
            if (CanSee(player))
            {
                Singleton<GUISounds>.Instance.PlayUISound(Style.Sound);
                NotificationManager.DisplayMessageNotification($"{mark.PlayerName} marked a target for the mortar",
                    ENotificationDurationType.Default, ENotificationIconType.Friend);
            }
        }

        internal static void LateUpdate()
        {
            Player player = GamePlayerOwner.MyPlayer;
            if (Marks.Count == 0 || player == null || !Plugin.ShowMarks.Value)
            {
                MarkHud.Hide();
                return;
            }

            if (Time.time >= _nextCheck)
            {
                CheckMortar(player);
                foreach ((string id, var entry) in Marks.ToArray())
                {
                    if (Time.time > entry.Until)
                    {
                        Marks.Remove(id);
                    }
                }
            }

            Camera camera = CameraManager.Exist ? CameraManager.Instance.Camera : null;
            if (camera == null || !CanSee(player) || player.HandsController is { IsAiming: true })
            {
                MarkHud.Hide();
                return;
            }

            Vector3 origin = _mortar?.Origin ?? player.Position;
            MarkHud.Show(camera, Marks.Values.Select(entry => (entry.Mark, Describe(entry.Mark, origin, player))));
        }

        internal static void Clear()
        {
            Marks.Clear();
            _mortar = null;
            _hasMortar = false;
            MarkHud.Hide();
        }

        /// <summary>Marks exactly what the display measures.</summary>
        private static void MarkTarget(Player player, TacticalRangeFinderController device)
        {
            Transform lens = device._boneToCastRay;
            Vector3 direction = lens.forward;
            if (!Physics.Raycast(lens.position + direction * device._rayStartOffset, direction, out RaycastHit hit, device._maxCastDistance, device._mask))
            {
                NotificationManager.DisplayWarningNotification("There is nothing in range to mark");
                return;
            }

            string name = player.Profile.Info.MainProfileNickname;
            var mark = new TargetMark
            {
                PlayerId = player.ProfileId,
                PlayerName = string.IsNullOrEmpty(name) ? player.Profile.Nickname : name,
                Position = hit.point,
                Color = Style.Color
            };
            OnMark(mark);
            MortarManager.Network?.SendMark(mark);

            Singleton<GUISounds>.Instance.PlayUISound(Style.Sound);
            NotificationManager.DisplayMessageNotification($"Target marked at {hit.distance:0} m");
        }

        private static bool CanSee(Player player) => Plugin.ShowMarks.Value && player.HealthController.IsAlive && (_mortar != null || _hasMortar);

        /// <summary>The mortar you are on, the nearest one next to you, or the one you carry.</summary>
        private static void CheckMortar(Player player)
        {
            _nextCheck = Time.time + CheckSeconds;
            _mortar = MortarOperator.Mortar ?? MortarManager.FindNear(player.Position, SaniSettings.Current.Mortar.MarkViewRange);
            _hasMortar = _mortar == null && player.InventoryController.Inventory.Equipment.GetAllItems().Any(item => item.IsMortar());
        }

        private static string Describe(TargetMark mark, Vector3 origin, Player player)
        {
            MortarSettings settings = SaniSettings.Current.Mortar;
            Vector3 way = SaniHud.Flatten(mark.Position - origin);
            float range = way.magnitude;
            string mil = range > settings.MaxRange ? "TOO FAR" : range < settings.MinRange ? "TOO CLOSE" :
                $"MIL {SaniHud.GetMils(DeployedMortar.GetElevation(range))}";
            string name = mark.PlayerId == player.ProfileId ? "" : $"{mark.PlayerName}\n";
            return $"{name}AZ {SaniHud.GetAzimuth(Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg):000.0}°\nRANGE {range:0} m\n{mil}";
        }
    }

    internal enum MarkFont
    {
        Bender,
        BenderBold,
        BenderItalic,
        BenderOutline,
        BenderShadowed,
        Arial,
        ArialBold
    }

    /// <summary>The markers of marked targets, in the look of Fika's pings.</summary>
    internal static class MarkHud
    {
        private const float IconSize = 50f;

        // Keeps a marker and its text on the screen.
        private static readonly Vector2 Margin = new(120f, 150f);

        private static readonly List<(Image Icon, SaniHud.Label Label)> Markers = new();
        private static RectTransform _layer;
        private static TMP_FontAsset _font;
        private static MarkFont _loaded;

        public static void Hide()
        {
            if (_layer != null)
            {
                _layer.gameObject.SetActive(false);
            }
        }

        public static void Show(Camera camera, IEnumerable<(TargetMark Mark, string Text)> marks)
        {
            if (_layer == null)
            {
                Markers.Clear();
                _layer = SaniHud.CreateLayer("Sani marks");
                if (_layer == null)
                {
                    return;
                }
            }

            _layer.gameObject.SetActive(true);
            int count = 0;
            foreach ((TargetMark mark, string text) in marks)
            {
                if (count == Markers.Count)
                {
                    Markers.Add(Create());
                }

                (Image icon, SaniHud.Label label) = Markers[count++];
                bool isVisible = !AimView.IsActive || SaniHud.IsOnScreen(camera, mark.Position);
                icon.gameObject.SetActive(isVisible);
                if (isVisible)
                {
                    // White leaves everyone the colour of their own pings.
                    Color color = Plugin.MarkColor.Value;
                    bool isOwn = color == Color.white;
                    icon.color = isOwn ? mark.Color : color;
                    label.Style(GetFont(), isOwn ? SaniHud.Neutral : color);
                    icon.rectTransform.localScale = Vector3.one * Plugin.MarkScale.Value;
                    icon.rectTransform.anchoredPosition = GetPlace(camera, mark.Position);
                    label.Write(text);
                }
            }

            for (int i = count; i < Markers.Count; i++)
            {
                Markers[i].Icon.gameObject.SetActive(false);
            }
        }

        /// <summary>At the edge of the screen when it is outside your view. The view from above only shows what is on it.</summary>
        private static Vector2 GetPlace(Camera camera, Vector3 position)
        {
            Vector2 place = SaniHud.GetScreenPoint(camera, position, _layer);
            if (AimView.IsActive)
            {
                return place;
            }

            Vector3 local = camera.transform.InverseTransformPoint(position);
            if (local.z <= 0f)
            {
                var way = new Vector2(local.x, local.y);
                place = (way.sqrMagnitude > 0.001f ? way.normalized : Vector2.up) * _layer.rect.size.magnitude;
            }

            Vector2 edge = _layer.rect.size / 2f - Margin * Mathf.Max(1f, Plugin.MarkScale.Value);
            return place * Mathf.Min(1f, edge.x / Mathf.Abs(place.x), edge.y / Mathf.Abs(place.y));
        }

        private static TMP_FontAsset GetFont()
        {
            if (_font == null || _loaded != Plugin.MarkFont.Value)
            {
                _loaded = Plugin.MarkFont.Value;
                _font = Resources.Load<TMP_FontAsset>("UI/Fonts/" + _loaded switch
                {
                    MarkFont.BenderBold => "FontStyles/DON'T USE! Jovanny Lemonad - Bender Bold SDF",
                    MarkFont.BenderItalic => "FontStyles/DON'T USE! Jovanny Lemonad - Bender Italic SDF",
                    MarkFont.BenderOutline => "Jovanny Lemonad - Bender Outline SDF",
                    MarkFont.BenderShadowed => "Jovanny Lemonad - Bender Shadowed SDF",
                    MarkFont.Arial => "Fallbacks/DON'T USE! Arial - Normal SDF",
                    MarkFont.ArialBold => "FontStyles/DON'T USE! Arial - Bold SDF",
                    _ => "Jovanny Lemonad - Bender Normal SDF"
                });
            }

            return _font;
        }

        private static (Image, SaniHud.Label) Create()
        {
            PingStyle style = TargetMarks.Style;
            float size = IconSize * style.Size;
            Image icon = SaniHud.CreateImage(_layer, "Mark", style.Icon != null ? style.Icon : SaniHud.GetDot(), Vector2.one * size);
            icon.preserveAspect = true;
            var label = new SaniHud.Label(icon.transform, "Label", 18f);
            label.Rect.pivot = new Vector2(0.5f, 1f);
            label.Rect.anchoredPosition = new Vector2(0f, -size / 2f - 6f);
            return (icon, label);
        }
    }
}
