using System;
using KSP.UI.Screens;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// VAB helper used together with the optional KSPShipGenerator companion.
    /// It configures stock custom action groups 1..3 on the craft currently on
    /// the editor floor. It deliberately edits only Custom01..Custom10 bits so
    /// built-in groups (Gear, Abort, ...) stay under the player's control.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class VabActionGroupAddon : MonoBehaviour
    {
        private const int WindowId = 0x4E41; // "NA"
        private ApplicationLauncherButton _button;
        private bool _show;
        private Rect _rect = new Rect(620f, 120f, 420f, 0f);
        private Texture2D _icon;
        private string _status = "点击“自动配置动作组”写入当前飞船。";
        private GUIStyle _labelStyle;
        private GUIStyle _wrapStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _windowStyle;
        private bool _stylesReady;

        private void Start()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(TryAddButton);
            TryAddButton();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(TryAddButton);
            if (_button != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(_button);
                _button = null;
            }
            if (_icon != null)
            {
                Destroy(_icon);
                _icon = null;
            }
        }

        private void Update()
        {
            TryAddButton();
        }

        private void TryAddButton()
        {
            if (_button != null || ApplicationLauncher.Instance == null)
            {
                return;
            }
            _icon = BuildIcon();
            _button = ApplicationLauncher.Instance.AddModApplication(
                delegate { _show = true; },
                delegate { _show = false; },
                null, null, null, null, ApplicationLauncher.AppScenes.VAB, _icon);
        }

        private static Texture2D BuildIcon()
        {
            const int size = 38;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color32[] pixels = new Color32[size * size];
            double center = (size - 1) / 2.0;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = x - center;
                    double dy = y - center;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    Color32 color = new Color32(25, 45, 70, 255);
                    if (d > 11.0 && d < 14.0)
                    {
                        color = new Color32(255, 190, 70, 255);
                    }
                    if (d < 4.5)
                    {
                        color = new Color32(120, 210, 255, 255);
                    }
                    // Three small dots suggest custom action groups 1..3.
                    double d1 = Math.Sqrt((dx - 8.0) * (dx - 8.0) + (dy - 8.0) * (dy - 8.0));
                    double d2 = Math.Sqrt((dx - 10.5) * (dx - 10.5) + (dy - 1.0) * (dy - 1.0));
                    double d3 = Math.Sqrt((dx - 8.0) * (dx - 8.0) + (dy + 6.0) * (dy + 6.0));
                    if (d1 < 2.2 || d2 < 2.2 || d3 < 2.2)
                    {
                        color = new Color32(255, 255, 255, 255);
                    }
                    pixels[y * size + x] = color;
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }
            _stylesReady = true;
            Font font = null;
            try
            {
                font = Font.CreateDynamicFontFromOSFont(new string[]
                {
                    "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "SimSun",
                    "Noto Sans CJK SC", "WenQuanYi Micro Hei", "Arial Unicode MS"
                }, 14);
            }
            catch (Exception)
            {
                font = null;
            }
            _labelStyle = new GUIStyle(GUI.skin.label);
            _wrapStyle = new GUIStyle(GUI.skin.label);
            _buttonStyle = new GUIStyle(GUI.skin.button);
            _windowStyle = new GUIStyle(GUI.skin.window);
            _wrapStyle.wordWrap = true;
            if (font != null)
            {
                _labelStyle.font = font;
                _wrapStyle.font = font;
                _buttonStyle.font = font;
                _windowStyle.font = font;
            }
        }

        private void OnGUI()
        {
            if (!_show || !HighLogic.LoadedSceneIsEditor)
            {
                return;
            }
            EnsureStyles();
            _rect = GUILayout.Window(WindowId, _rect, DrawWindow,
                "NavPilot 动作组自动配置", _windowStyle, GUILayout.Width(420f));
        }

        private void DrawWindow(int windowId)
        {
            GUILayout.BeginVertical();
            GUILayout.Label("为当前 VAB 飞船自动填写原版自定义动作组 1–3。", _labelStyle);
            GUILayout.Label("自定义 1（引擎总开关）：所有发动机的开/关切换。\n" +
                            "自定义 2（展开设备）：太阳能板、散热器、可展开天线的展开动作。\n" +
                            "自定义 3（降落伞）：所有降落伞的展开动作。",
                _wrapStyle);
            GUILayout.Label("不会改变内置的 Gear/Abort 等动作组。自动配置会先清除当前飞船所有动作上原先的自定义 1–10 组分配。",
                _wrapStyle);
            GUILayout.Space(4f);
            if (GUILayout.Button("自动配置动作组", _buttonStyle))
            {
                ApplyActionGroups(false);
            }
            if (GUILayout.Button("仅清除自定义 1–10 组", _buttonStyle))
            {
                ApplyActionGroups(true);
            }
            GUILayout.Space(4f);
            GUILayout.Label("状态：" + _status, _wrapStyle);
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("隐藏", _buttonStyle, GUILayout.Width(70f)))
            {
                _show = false;
                if (_button != null)
                {
                    _button.SetFalse(false);
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private void ApplyActionGroups(bool clearOnly)
        {
            try
            {
                EditorLogic editor = EditorLogic.fetch;
                if (editor == null || editor.ship == null || editor.ship.parts == null)
                {
                    _status = "当前没有可用的 VAB/SPH 飞船。";
                    return;
                }
                const KSPActionGroup customMask =
                    KSPActionGroup.Custom01 | KSPActionGroup.Custom02 | KSPActionGroup.Custom03 |
                    KSPActionGroup.Custom04 | KSPActionGroup.Custom05 | KSPActionGroup.Custom06 |
                    KSPActionGroup.Custom07 | KSPActionGroup.Custom08 | KSPActionGroup.Custom09 |
                    KSPActionGroup.Custom10;
                int cleared = 0;
                int engines = 0;
                int deployables = 0;
                int parachutes = 0;
                int partsWithActions = 0;
                for (int p = 0; p < editor.ship.parts.Count; p++)
                {
                    Part part = editor.ship.parts[p];
                    if (part == null || part.Modules == null)
                    {
                        continue;
                    }
                    for (int m = 0; m < part.Modules.Count; m++)
                    {
                        PartModule module = part.Modules[m];
                        if (module == null || module.Actions == null)
                        {
                            continue;
                        }
                        BaseActionList actions = module.Actions;
                        for (int i = 0; i < actions.Count; i++)
                        {
                            BaseAction action = actions[i];
                            if (action == null)
                            {
                                continue;
                            }
                            if ((action.actionGroup & customMask) != 0)
                            {
                                action.actionGroup &= ~customMask;
                                cleared++;
                            }
                        }
                        partsWithActions++;
                        if (clearOnly)
                        {
                            continue;
                        }

                        string typeName = module.GetType().Name;
                        if (module is ModuleEngines || typeName.StartsWith("ModuleEngines", StringComparison.Ordinal))
                        {
                            BaseAction toggle = actions["OnAction"];
                            if (toggle != null)
                            {
                                toggle.actionGroup = (toggle.actionGroup & ~customMask) | KSPActionGroup.Custom01;
                                engines++;
                            }
                        }
                        if (typeName.StartsWith("ModuleDeployable", StringComparison.Ordinal))
                        {
                            BaseAction extend = actions["ExtendAction"];
                            if (extend != null)
                            {
                                extend.actionGroup = (extend.actionGroup & ~customMask) | KSPActionGroup.Custom02;
                                deployables++;
                            }
                        }
                        if (module is ModuleParachute)
                        {
                            BaseAction deploy = actions["DeployAction"];
                            if (deploy != null)
                            {
                                deploy.actionGroup = (deploy.actionGroup & ~customMask) | KSPActionGroup.Custom03;
                                parachutes++;
                            }
                        }
                    }
                }
                if (clearOnly)
                {
                    _status = string.Format("已清除 {0} 个动作上的自定义 1–10 组分配（检查了 {1} 个模块）。",
                        cleared, partsWithActions);
                }
                else
                {
                    _status = string.Format(
                        "已配置：发动机 {0} 个→自定义1；可展开设备 {1} 个→自定义2；降落伞 {2} 个→自定义3。清理旧分配 {3} 项。",
                        engines, deployables, parachutes, cleared);
                }
                Debug.Log("[NavPilot] " + _status);
            }
            catch (Exception ex)
            {
                _status = "动作组配置失败：" + ex.Message;
                Debug.LogWarning("[NavPilot] Auto action groups failed: " + ex);
            }
        }
    }
}
