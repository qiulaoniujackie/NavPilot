using System;
using System.Collections.Generic;
using System.Globalization;
using KSP.UI.Screens;
using UnityEngine;

namespace NavPilot
{
    /// <summary>
    /// Flight-scene entry point: toolbar button, Chinese planning window, and the
    /// executor / body-mission pumps.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class NavPilotAddon : MonoBehaviour
    {
        private const int WindowId = 0x4E50; // "NP"
        private const float ContentWidth = 425f;

        private readonly NodeExecutor _executor = new NodeExecutor();

        // Mode 0: current-body circular orbit. Mode 1: trip to another body.
        private int _mode;
        private MissionPlan _plan;               // mode 0
        private BodyTransferPlan _bodyPlan;      // mode 1, first leg before execution
        private BodyRoute _bodyRoute;            // mode 1, full route
        private double _bodyFinalAltitude;
        private bool _bodyAutoLand;
        private bool _bodyPlanAutoLand;
        private bool _autoStage = true;
        private BodyRouteMissionController _bodyMission;
        private LandingController _landing;

        private string _altitudeText = "100";
        private string _targetAltitudeText = "30";
        private CelestialBody _selectedTarget;
        private string _routePreview = "";
        private CelestialBody _routePreviewSource;
        private CelestialBody _routePreviewTarget;
        private int _routePreviewMode = -1;
        private CelestialBody _targetListSource;
        private int _targetListBodyCount = -1;
        private List<CelestialBody> _targetBodies = new List<CelestialBody>();
        private Vector2 _bodyScroll;

        private string _status = "选择模式并填写目标高度，然后点击“规划”。";
        private bool _showWindow;
        private bool _toolbarAdded;
        private bool _toolbarFailed;
        private Texture2D _icon;
        private ApplicationLauncherButton _button;
        private Rect _windowRect = new Rect(260f, 110f, 460f, 0f);
        private Vessel _lastVessel;

        // Chinese-capable IMGUI styles.
        private Font _font;
        private bool _fontTried;
        private GUISkin _stylesSkin;
        private GUIStyle _labelStyle;
        private GUIStyle _wrapStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _toggleStyle;
        private GUIStyle _textFieldStyle;
        private GUIStyle _windowStyle;

        private void Start()
        {
            _lastVessel = FlightGlobals.ActiveVessel;
            GameEvents.onVesselChange.Add(OnVesselChange);
            EnsureTargetList(_lastVessel);
            TryAddToolbarButton();
            Debug.Log("[NavPilot] Addon started. Vessel=" +
                      (_lastVessel != null ? _lastVessel.vesselName : "none") +
                      ", source=" + BodyTransferPlanner.DisplayName(_lastVessel != null ? _lastVessel.mainBody : null) +
                      ", targets=" + _targetBodies.Count);
        }

        private void OnDestroy()
        {
            GameEvents.onVesselChange.Remove(OnVesselChange);
            if (_bodyMission != null)
            {
                _bodyMission.Stop("NavPilot 已关闭。");
                _bodyMission = null;
            }
            if (_landing != null)
            {
                _landing.Stop("NavPilot 已关闭。");
                _landing = null;
            }
            _executor.Abort("NavPilot 已关闭。");
            if (_button != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveApplication(_button);
            }
            if (_icon != null)
            {
                Destroy(_icon);
            }
            if (_font != null)
            {
                Destroy(_font);
            }
        }

        private void Update()
        {
            TryAddToolbarButton();

            Vessel active = FlightGlobals.ActiveVessel;
            if (active != _lastVessel)
            {
                OnVesselChange(active);
            }
            EnsureTargetList(active);

            _executor.Update();
            if (_bodyMission != null)
            {
                _bodyMission.Update(active);
            }
            if (_landing != null)
            {
                _landing.Update(active);
            }
        }

        private void FixedUpdate()
        {
            _executor.FixedUpdate();
            if (_bodyMission != null)
            {
                _bodyMission.FixedUpdate();
            }
            if (_landing != null)
            {
                _landing.FixedUpdate();
            }
        }

        private void OnVesselChange(Vessel vessel)
        {
            if (vessel == _lastVessel)
            {
                return;
            }
            _executor.Abort("活动飞船已切换，原计划已取消。");
            if (_bodyMission != null)
            {
                _bodyMission.Stop("活动飞船已切换。");
                _bodyMission = null;
            }
            if (_landing != null)
            {
                _landing.Stop("活动飞船已切换，自动着陆已停止。");
                _landing = null;
            }
            _plan = null;
            _bodyPlan = null;
            ClearBodyRouteState();
            _selectedTarget = null;
            _targetListSource = null;
            _targetBodies.Clear();
            _lastVessel = vessel;
            EnsureTargetList(vessel);
            Debug.Log("[NavPilot] Vessel changed. Source=" +
                      BodyTransferPlanner.DisplayName(vessel != null ? vessel.mainBody : null) +
                      ", targets=" + _targetBodies.Count);
        }

        private void OnToolbarTrue()
        {
            _showWindow = true;
        }

        private void OnToolbarFalse()
        {
            _showWindow = false;
        }

        private void TryAddToolbarButton()
        {
            if (_toolbarAdded || _toolbarFailed || ApplicationLauncher.Instance == null)
            {
                return;
            }
            try
            {
                _icon = BuildIcon();
                _button = ApplicationLauncher.Instance.AddApplication(
                    OnToolbarTrue, OnToolbarFalse, null, null, null, null, _icon);
                _toolbarAdded = true;
            }
            catch (Exception ex)
            {
                _toolbarFailed = true;
                if (_icon != null)
                {
                    Destroy(_icon);
                    _icon = null;
                }
                Debug.Log("[NavPilot] Could not add toolbar button: " + ex.Message);
            }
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
                    Color32 color = new Color32(20, 34, 58, 255);
                    if (d > 12.2 && d < 14.6)
                    {
                        color = new Color32(120, 200, 255, 255);
                    }
                    if (d < 3.2)
                    {
                        color = new Color32(255, 205, 80, 255);
                    }
                    double sx = dx - 9.5;
                    double sy = dy - 9.5;
                    if (Math.Sqrt(sx * sx + sy * sy) < 2.3)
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
            if (!_fontTried)
            {
                _fontTried = true;
                try
                {
                    _font = Font.CreateDynamicFontFromOSFont(new string[]
                    {
                        "Microsoft YaHei UI",
                        "Microsoft YaHei",
                        "SimHei",
                        "SimSun",
                        "Noto Sans CJK SC",
                        "WenQuanYi Micro Hei",
                        "Arial Unicode MS"
                    }, 14);
                    if (_font == null)
                    {
                        Debug.LogWarning("[NavPilot] No CJK system font was found; Chinese labels may not render.");
                    }
                }
                catch (Exception ex)
                {
                    _font = null;
                    Debug.LogWarning("[NavPilot] Could not create a CJK font: " + ex.Message);
                }
            }

            if (_windowStyle != null && ReferenceEquals(_stylesSkin, GUI.skin))
            {
                return;
            }
            _stylesSkin = GUI.skin;
            _labelStyle = new GUIStyle(GUI.skin.label);
            _wrapStyle = new GUIStyle(GUI.skin.label);
            _buttonStyle = new GUIStyle(GUI.skin.button);
            _toggleStyle = new GUIStyle(GUI.skin.toggle);
            _textFieldStyle = new GUIStyle(GUI.skin.textField);
            _windowStyle = new GUIStyle(GUI.skin.window);
            _wrapStyle.wordWrap = true;
            if (_font != null)
            {
                _labelStyle.font = _font;
                _wrapStyle.font = _font;
                _buttonStyle.font = _font;
                _toggleStyle.font = _font;
                _textFieldStyle.font = _font;
                _windowStyle.font = _font;
            }
        }

        private void OnGUI()
        {
            if (!_showWindow)
            {
                return;
            }
            EnsureStyles();
            _windowRect = GUILayout.Window(WindowId, _windowRect, DrawWindow,
                "NavPilot 导航领航 0.5.2", _windowStyle, GUILayout.MinWidth(460f));
        }

        private bool Busy()
        {
            return _executor.IsActive || (_bodyMission != null && _bodyMission.IsActive) ||
                   (_landing != null && _landing.IsActive);
        }

        private void DrawWindow(int windowId)
        {
            GUILayout.BeginVertical();
            Vessel vessel = FlightGlobals.ActiveVessel;

            if (vessel == null || vessel.mainBody == null)
            {
                GUILayout.Label("没有活动的飞船。", _labelStyle);
            }
            else if (vessel.orbit == null)
            {
                GUILayout.Label("当前飞船没有轨道。请先发射并进入环绕轨道。", _labelStyle);
            }
            else
            {
                bool busy = Busy();
                GUILayout.Label(string.Format("当前轨道：{0:0.0} × {1:0.0} km（{2}）",
                    vessel.orbit.PeA / 1000.0, vessel.orbit.ApA / 1000.0,
                    BodyTransferPlanner.DisplayName(vessel.mainBody)), _labelStyle);

                GUILayout.BeginHorizontal();
                GUI.enabled = !busy;
                Color oldBackground = GUI.backgroundColor;
                GUI.backgroundColor = _mode == 0 ? new Color(0.55f, 0.9f, 0.6f, 1f) : Color.white;
                if (GUILayout.Button((_mode == 0 ? ">> " : "") + "当前天体轨道", _buttonStyle))
                {
                    SwitchMode(vessel, 0);
                }
                GUI.backgroundColor = _mode == 1 ? new Color(0.55f, 0.9f, 0.6f, 1f) : Color.white;
                if (GUILayout.Button((_mode == 1 ? ">> " : "") + "飞往目标天体", _buttonStyle))
                {
                    SwitchMode(vessel, 1);
                }
                GUI.backgroundColor = _mode == 2 ? new Color(0.55f, 0.9f, 0.6f, 1f) : Color.white;
                if (GUILayout.Button((_mode == 2 ? ">> " : "") + "自动着陆", _buttonStyle))
                {
                    SwitchMode(vessel, 2);
                }
                GUI.backgroundColor = oldBackground;
                GUI.enabled = true;
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUI.enabled = !busy;
                _autoStage = GUILayout.Toggle(_autoStage, " 引擎耗尽时自动分级", _toggleStyle);
                GUI.enabled = true;
                GUILayout.EndHorizontal();

                if (_mode == 0)
                {
                    DrawCurrentBodyControls(vessel, busy);
                }
                else if (_mode == 1)
                {
                    DrawTargetBodyControls(vessel, busy);
                }
                else
                {
                    DrawLandingControls(vessel, busy);
                }

                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                GUI.enabled = !busy;
                if (GUILayout.Button(_mode == 2 ? "检查" : "规划", _buttonStyle))
                {
                    DoPlan(vessel);
                }
                GUI.enabled = !busy && (_mode == 0 ? CanExecuteCurrent(vessel) :
                    (_mode == 1 ? CanExecuteBody(vessel) : CanExecuteLanding(vessel)));
                if (GUILayout.Button("执行", _buttonStyle))
                {
                    DoExecute(vessel);
                }
                GUI.enabled = busy;
                if (GUILayout.Button("停止", _buttonStyle))
                {
                    DoStop();
                }
                GUI.enabled = !busy;
                if (GUILayout.Button("清空", _buttonStyle))
                {
                    DoClear(vessel);
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();

                if (_mode == 0)
                {
                    DrawCurrentPlan();
                }
                else if (_mode == 1)
                {
                    DrawBodyPlan();
                }
                else
                {
                    DrawLandingPlan();
                }

                GUILayout.Space(4f);
                GUILayout.Label("状态：" + CurrentStatus(), _wrapStyle, GUILayout.Width(ContentWidth));
            }

            GUILayout.Space(2f);
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("隐藏", _buttonStyle, GUILayout.Width(70f)))
            {
                _showWindow = false;
                if (_button != null)
                {
                    _button.SetFalse(false);
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private void DrawCurrentBodyControls(Vessel vessel, bool busy)
        {
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("目标高度（km）", _labelStyle, GUILayout.Width(140f));
            GUI.enabled = !busy;
            _altitudeText = GUILayout.TextField(_altitudeText, _textFieldStyle, GUILayout.Width(90f));
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUILayout.Label("在当前天体的同一轨道面内规划圆轨道。规划会清除现有全部机动节点。",
                _wrapStyle, GUILayout.Width(ContentWidth));
        }

        private void DrawTargetBodyControls(Vessel vessel, bool busy)
        {
            GUILayout.Space(4f);
            bool sourceIsStar = vessel != null && vessel.mainBody != null && vessel.mainBody.isStar;
            GUILayout.Label("目标天体（任意行星/卫星）：", _labelStyle);
            if (sourceIsStar)
            {
                GUILayout.Label("当前版本不支持从恒星轨道出发；请先进入行星或卫星的环绕轨道。",
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else if (_targetBodies.Count == 0)
            {
                GUILayout.Label("当前没有可选的非恒星目标天体。",
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else
            {
                _bodyScroll = GUILayout.BeginScrollView(_bodyScroll, false, true,
                    GUILayout.Height(140f), GUILayout.Width(ContentWidth));
                for (int i = 0; i < _targetBodies.Count; i += 2)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = i; j < Math.Min(i + 2, _targetBodies.Count); j++)
                    {
                        CelestialBody body = _targetBodies[j];
                        bool selected = body == _selectedTarget;
                        GUI.enabled = !busy;
                        Color oldBackground = GUI.backgroundColor;
                        GUI.backgroundColor = selected ? new Color(0.55f, 0.9f, 0.6f, 1f) : Color.white;
                        string label = (selected ? ">> " : "") + BodyTransferPlanner.DisplayName(body);
                        if (GUILayout.Button(label, _buttonStyle, GUILayout.Width(195f)))
                        {
                            SelectTarget(vessel, body);
                        }
                        GUI.backgroundColor = oldBackground;
                        GUI.enabled = true;
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("最终目标轨道高度（km）", _labelStyle, GUILayout.Width(185f));
            GUI.enabled = !busy;
            _targetAltitudeText = GUILayout.TextField(_targetAltitudeText, _textFieldStyle, GUILayout.Width(90f));
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = !busy;
            _bodyAutoLand = GUILayout.Toggle(_bodyAutoLand, " 抵达后自动着陆（仅无大气天体）", _toggleStyle);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (_bodyAutoLand && _selectedTarget != null)
            {
                string landError;
                if (!LandingController.IsSupportedBody(_selectedTarget, out landError))
                {
                    GUILayout.Label(landError, _wrapStyle, GUILayout.Width(ContentWidth));
                }
            }

            string routeText = "";
            if (_bodyRoute != null && _bodyRoute.Bodies.Count > 0)
            {
                routeText = "航线：" + _bodyRoute.DisplayPath() + "（共 " + _bodyRoute.LegCount + " 段）";
            }
            else if (!string.IsNullOrEmpty(_routePreview))
            {
                routeText = _routePreview;
            }
            if (!string.IsNullOrEmpty(routeText))
            {
                GUILayout.Label(routeText, _wrapStyle, GUILayout.Width(ContentWidth));
            }
            GUILayout.Label("支持任意行星/卫星。自动航线会经停中间天体（自动选择停泊轨道）；规划只写入第 1 段节点，执行后自动继续。规划会清除现有全部机动节点。",
                _wrapStyle, GUILayout.Width(ContentWidth));
        }

        private void DrawLandingControls(Vessel vessel, bool busy)
        {
            GUILayout.Space(4f);
            GUILayout.Label("自动着陆（独立模式，仅当前天体）", _labelStyle);
            if (vessel == null || vessel.mainBody == null)
            {
                return;
            }
            GUILayout.Label("着陆目标：" + BodyTransferPlanner.DisplayName(vessel.mainBody), _labelStyle);
            string landError;
            if (!LandingController.IsSupportedBody(vessel.mainBody, out landError))
            {
                GUILayout.Label(landError, _wrapStyle, GUILayout.Width(ContentWidth));
                return;
            }
            if (!vessel.IsControllable)
            {
                GUILayout.Label("飞船当前不可控，无法自动着陆。", _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else if (vessel.Landed || vessel.Splashed)
            {
                GUILayout.Label("飞船已经着陆，无需再次执行。", _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else if (vessel.Autopilot == null)
            {
                GUILayout.Label("飞船没有可用的 SAS 自动驾驶。", _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else if (vessel.situation != Vessel.Situations.ORBITING &&
                     vessel.situation != Vessel.Situations.SUB_ORBITAL)
            {
                GUILayout.Label("自动着陆需要飞船处于环绕或亚轨道状态。", _wrapStyle, GUILayout.Width(ContentWidth));
            }
            else
            {
                GUILayout.Label("流程：全推力逆行制动 → 反推软着陆（持续对准表面逆行方向，按安全速度包络调节推力）→ 触地。",
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            GUILayout.Label("条件：处于环绕或亚轨道、发动机可用且着陆级推重比 > 1、燃料足够。仅支持无大气天体；建议在低轨道使用，会消耗较多燃料。执行会清除现有全部机动节点。",
                _wrapStyle, GUILayout.Width(ContentWidth));
        }

        private void DrawLandingPlan()
        {
            if (_landing == null)
            {
                return;
            }
            GUILayout.Space(4f);
            GUILayout.Label("独立自动着陆：" + LandingPhaseName(_landing.Phase),
                _wrapStyle, GUILayout.Width(ContentWidth));
        }

        private static string LandingPhaseName(LandingPhase phase)
        {
            switch (phase)
            {
                case LandingPhase.Preparing:
                    return "准备发动机级";
                case LandingPhase.Braking:
                    return "动力制动";
                case LandingPhase.PoweredDescent:
                    return "反推软着陆";
                case LandingPhase.Done:
                    return "已着陆";
                case LandingPhase.Failed:
                    return "已中止";
                default:
                    return "空闲";
            }
        }

        private void DrawCurrentPlan()
        {
            if (_plan == null)
            {
                return;
            }
            GUILayout.Space(4f);
            GUILayout.Label(string.Format("计划：{0} {1:0.0} km 圆轨道", _plan.BodyName,
                _plan.TargetAltitude / 1000.0), _wrapStyle, GUILayout.Width(ContentWidth));
            GUILayout.Label(string.Format("所需 Δv：{0:0.0} m/s", _plan.TotalDv),
                _wrapStyle, GUILayout.Width(ContentWidth));
            if (_plan.HasDeltaVInfo)
            {
                GUILayout.Label(string.Format("飞船真空 Δv 余量：{0:0.0} m/s{1}",
                    _plan.AvailableDv, _plan.InsufficientDeltaV ? "  （警告：Δv 可能不足）" : ""),
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }

            double now = Planetarium.GetUniversalTime();
            for (int i = 0; i < _plan.Burns.Count; i++)
            {
                PlannedBurn burn = _plan.Burns[i];
                GUILayout.Label(string.Format("{0}. {1:0.0} m/s @ T-{2} — {3}", i + 1, burn.Magnitude,
                    AstroMath.FormatDuration(burn.Ut - now), burn.Label), _wrapStyle, GUILayout.Width(ContentWidth));
            }
            for (int i = 0; i < _plan.Notes.Count; i++)
            {
                GUILayout.Label("· " + _plan.Notes[i], _wrapStyle, GUILayout.Width(ContentWidth));
            }
        }

        private void DrawBodyPlan()
        {
            BodyTransferPlan plan = _bodyPlan;
            int legIndex = 0;
            if (_bodyMission != null)
            {
                if (_bodyMission.CurrentLegPlan != null)
                {
                    plan = _bodyMission.CurrentLegPlan;
                }
                legIndex = _bodyMission.CurrentLegIndex;
            }
            if (plan == null)
            {
                return;
            }
            GUILayout.Space(4f);
            if (_bodyRoute != null && _bodyRoute.LegCount > 0)
            {
                GUILayout.Label("航线：" + _bodyRoute.DisplayPath() + "（共 " + _bodyRoute.LegCount + " 段）",
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            string legLabel;
            if (_bodyRoute != null && _bodyRoute.LegCount > 1)
            {
                legLabel = "第 " + (legIndex + 1) + "/" + _bodyRoute.LegCount + " 段";
                if (legIndex >= _bodyRoute.LegCount - 1)
                {
                    legLabel += "（最终航段）";
                }
            }
            else
            {
                legLabel = "计划";
            }
            GUILayout.Label(string.Format("{0}：{1} → {2} 的 {3:0.0} km 圆轨道",
                legLabel, plan.SourceBodyName, plan.TargetBodyName, plan.TargetAltitude / 1000.0),
                _wrapStyle, GUILayout.Width(ContentWidth));
            double now = Planetarium.GetUniversalTime();
            GUILayout.Label(string.Format("注入点火：T-{0}；飞行时间约 {1}",
                AstroMath.FormatDuration(plan.DepartureUt - now),
                AstroMath.FormatDuration(plan.TransferTime)),
                _wrapStyle, GUILayout.Width(ContentWidth));
            GUILayout.Label(string.Format("注入 Δv：{0:0.0} m/s；中途修正约 {1:0.0} m/s；节点总 Δv：{2:0.0} m/s",
                plan.InjectionDv, plan.CorrectionDv, plan.TotalNodeDv),
                _wrapStyle, GUILayout.Width(ContentWidth));

            for (int i = 0; i < plan.Nodes.Count; i++)
            {
                ManeuverNode node = plan.Nodes[i];
                if (node == null)
                {
                    continue;
                }
                string label = i == 0 ? "注入" : "修正";
                GUILayout.Label(string.Format("{0}. {1}：{2:0.0} m/s @ T-{3}", i + 1, label,
                    node.DeltaV.magnitude, AstroMath.FormatDuration(node.UT - now)),
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            if (_bodyRoute != null && _bodyRoute.LegCount > 1)
            {
                GUILayout.Label(string.Format("最终目标：{0}，最终轨道高度 {1:0.0} km",
                    BodyTransferPlanner.DisplayName(_bodyRoute.Bodies[_bodyRoute.Bodies.Count - 1]),
                    _bodyFinalAltitude / 1000.0),
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            if (_bodyPlanAutoLand)
            {
                GUILayout.Label("最终目标抵达并圆化后：自动着陆（仅无大气天体）。",
                    _wrapStyle, GUILayout.Width(ContentWidth));
            }
            for (int i = 0; i < plan.Notes.Count; i++)
            {
                GUILayout.Label("· " + plan.Notes[i], _wrapStyle, GUILayout.Width(ContentWidth));
            }
        }

        private void SwitchMode(Vessel vessel, int newMode)
        {
            if (Busy() || _mode == newMode)
            {
                return;
            }
            _mode = newMode;
            bool invalidated = InvalidatePlans();
            _executor.ResetStatus();
            if (invalidated)
            {
                _status = newMode == 2
                    ? "已切换为独立自动着陆模式；之前的计划或自动任务已停止。"
                    : "模式已更改，原计划已失效。请重新规划（规划会清除现有节点）。";
            }
            else
            {
                if (newMode == 0)
                {
                    _status = "当前天体轨道模式。";
                }
                else if (newMode == 1)
                {
                    _status = "目标天体模式：选择任意行星/卫星并填写最终轨道高度。";
                }
                else
                {
                    _status = "自动着陆模式：直接在当前天体执行动力下降。请先点击“检查”，再点击“执行”。";
                }
            }
            if (newMode == 1)
            {
                EnsureTargetList(vessel);
            }
        }

        private void SelectTarget(Vessel vessel, CelestialBody body)
        {
            if (Busy() || body == null || body == _selectedTarget)
            {
                return;
            }
            _selectedTarget = body;
            _targetAltitudeText = FormatKm(BodyTransferPlanner.DefaultTargetAltitude(body));
            bool invalidated = InvalidatePlans();
            _executor.ResetStatus();
            if (invalidated)
            {
                _status = "目标已更改，原计划已失效。请重新规划（规划会清除现有节点）。";
            }
            else
            {
                _status = "已选择目标天体：" + BodyTransferPlanner.DisplayName(body) + "。";
            }
            UpdateRoutePreview(vessel);
        }

        /// <summary>
        /// Invalidates the plan/mission state but leaves maneuver nodes in place.
        /// A subsequent PLAN clears and replaces all nodes.
        /// </summary>
        private bool InvalidatePlans()
        {
            bool hadPlan = _plan != null || _bodyPlan != null || _bodyMission != null ||
                           _bodyRoute != null || _landing != null;
            _plan = null;
            _bodyPlan = null;
            ClearBodyRouteState();
            if (_bodyMission != null)
            {
                _bodyMission.Stop("计划已失效。");
                _bodyMission = null;
            }
            if (_landing != null)
            {
                _landing.Stop("计划已失效，自动着陆已停止。");
                _landing = null;
            }
            return hadPlan;
        }

        private void ClearBodyRouteState()
        {
            _bodyRoute = null;
            _bodyFinalAltitude = 0.0;
            _bodyPlanAutoLand = false;
            InvalidateRoutePreview();
        }

        private void InvalidateRoutePreview()
        {
            _routePreview = "";
            _routePreviewSource = null;
            _routePreviewTarget = null;
            _routePreviewMode = -1;
        }

        private void DoPlan(Vessel vessel)
        {
            if (Busy())
            {
                return;
            }
            // A completed/failed body mission must not mask a new validation
            // message or be restartable by the EXECUTE button.
            if (_bodyMission != null)
            {
                _bodyMission.Stop("计划已替换。");
                _bodyMission = null;
                _bodyPlan = null;
                ClearBodyRouteState();
            }

            if (_mode == 0)
            {
                DoPlanCurrent(vessel);
            }
            else if (_mode == 1)
            {
                DoPlanBody(vessel);
            }
            else
            {
                DoCheckLanding(vessel);
            }
        }

        private void DoCheckLanding(Vessel vessel)
        {
            if (_landing != null && !_landing.IsActive)
            {
                _landing = null;
            }
            if (vessel == null || vessel.mainBody == null || vessel.orbit == null)
            {
                SetIdleStatus("没有可用的飞船、轨道或天体。");
                return;
            }
            string landError;
            if (!LandingController.IsSupportedBody(vessel.mainBody, out landError))
            {
                SetIdleStatus("无法自动着陆：" + (landError ?? "当前天体不支持自动着陆。"));
                return;
            }
            if (!vessel.IsControllable)
            {
                SetIdleStatus("飞船当前不可控，无法自动着陆。");
                return;
            }
            if (vessel.Landed || vessel.Splashed)
            {
                SetIdleStatus("飞船已经着陆。");
                return;
            }
            if (vessel.Autopilot == null)
            {
                SetIdleStatus("飞船没有可用的 SAS 自动驾驶，无法自动着陆。");
                return;
            }
            if (vessel.situation != Vessel.Situations.ORBITING &&
                vessel.situation != Vessel.Situations.SUB_ORBITAL)
            {
                SetIdleStatus("自动着陆需要飞船处于环绕或亚轨道状态（当前：" +
                              MissionPlanner.DescribeSituation(vessel.situation) + "）。");
                return;
            }
            _status = string.Format(
                "基本条件满足：将在 {0} 当前轨道/亚轨道直接开始动力下降。执行时还会检查着陆级推重比和制动高度；需要足够燃料。点击“执行”会清除现有全部机动节点。",
                BodyTransferPlanner.DisplayName(vessel.mainBody));
        }

        private void DoPlanCurrent(Vessel vessel)
        {
            double altitudeMeters;
            if (!TryParseKm(_altitudeText, out altitudeMeters))
            {
                SetIdleStatus("请输入有效的目标高度（km）。");
                return;
            }
            string error;
            MissionPlan plan;
            try
            {
                plan = MissionPlanner.PlanCircularOrbit(vessel, altitudeMeters, out error);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                SetIdleStatus("规划时出错：" + ex.Message);
                return;
            }
            if (plan == null)
            {
                SetIdleStatus("规划失败：" + (error ?? "未知原因"));
                return;
            }

            try
            {
                KspNodeUtil.ClearAllNodes(vessel);
                KspNodeUtil.InstallBurns(vessel, plan.Burns);
                _plan = plan;
                _bodyPlan = null;
                ClearBodyRouteState();
                _executor.ResetStatus();
                if (plan.Burns.Count == 0)
                {
                    _status = plan.AlreadyInTargetOrbit
                        ? "无需点火：已经在目标高度的圆轨道上。"
                        : "无需点火。";
                }
                else
                {
                    _status = string.Format(
                        "计划已生成：{0} 个节点，共 {1:0.0} m/s。请在地图上检查节点，然后点击“执行”。",
                        plan.Burns.Count, plan.TotalDv);
                }
            }
            catch (Exception ex)
            {
                try
                {
                    KspNodeUtil.ClearAllNodes(vessel);
                }
                catch
                {
                }
                _plan = null;
                _executor.ResetStatus();
                _status = "生成机动节点时出错：" + ex.Message;
                Debug.LogException(ex);
            }
        }

        private void DoPlanBody(Vessel vessel)
        {
            if (_selectedTarget == null)
            {
                SetIdleStatus("请先选择目标天体。");
                return;
            }
            double altitudeMeters;
            if (!TryParseKm(_targetAltitudeText, out altitudeMeters))
            {
                SetIdleStatus("请输入有效的目标轨道高度（km）。");
                return;
            }
            if (vessel == null || vessel.mainBody == null || vessel.orbit == null)
            {
                SetIdleStatus("没有可用的飞船或轨道。");
                return;
            }
            string error;
            BodyRoute route;
            try
            {
                route = BodyRoutePlanner.BuildRoute(vessel.mainBody, _selectedTarget, out error);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                SetIdleStatus("规划航线时出错：" + ex.Message);
                return;
            }
            if (route == null || route.LegCount < 1)
            {
                SetIdleStatus(error ?? "无法规划到该目标天体的航线。");
                return;
            }
            if (!MissionPlanner.ValidateOrbitAltitude(_selectedTarget, altitudeMeters, out error))
            {
                SetIdleStatus(error ?? "最终轨道高度无效。");
                return;
            }
            if (_bodyAutoLand)
            {
                string landError;
                if (!LandingController.IsSupportedBody(_selectedTarget, out landError))
                {
                    SetIdleStatus("无法启用自动着陆：" + (landError ?? "目标天体不支持自动着陆。"));
                    return;
                }
            }
            if (vessel.situation != Vessel.Situations.ORBITING)
            {
                SetIdleStatus("需要飞船处于闭合环绕轨道。请先入轨并圆化。");
                return;
            }
            if (vessel.orbit.eccentricity >= 1.0)
            {
                SetIdleStatus("当前轨迹不是闭合轨道。");
                return;
            }

            CelestialBody firstLegTarget = route.Bodies[1];
            double firstLegAltitude = BodyRoutePlanner.GetLegAltitude(route, 1, altitudeMeters);

            // The stock finalization/intercept code inspects the current flight
            // plan patch, so the old nodes must be removed before planning.
            KspNodeUtil.ClearAllNodes(vessel);
            _plan = null;
            _bodyPlan = null;
            _bodyRoute = null;
            _bodyFinalAltitude = 0.0;
            _bodyPlanAutoLand = false;
            _executor.ResetStatus();
            _status = "正在计算第 1 段转移窗口…";

            BodyTransferPlan plan;
            try
            {
                plan = BodyTransferPlanner.Plan(vessel, firstLegTarget, firstLegAltitude, out error);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                _bodyPlan = null;
                KspNodeUtil.ClearAllNodes(vessel);
                SetIdleStatus("第 1 段规划时出错：" + ex.Message);
                return;
            }
            if (plan == null)
            {
                SetIdleStatus("第 1 段规划失败：" + (error ?? "未找到可用的转移窗口。"));
                return;
            }
            if (!plan.InstallNodes(vessel, out error))
            {
                KspNodeUtil.ClearAllNodes(vessel);
                _bodyPlan = null;
                SetIdleStatus("第 1 段生成机动节点失败：" + (error ?? "未知原因"));
                return;
            }
            _bodyPlan = plan;
            _bodyRoute = route;
            _bodyFinalAltitude = altitudeMeters;
            _bodyPlanAutoLand = _bodyAutoLand;
            _plan = null;
            _executor.ResetStatus();
            if (route.LegCount > 1)
            {
                _status = string.Format(
                    "航线已生成：{0}（共 {1} 段，最终目标 {2}）。第 1 段节点已写入；点击“执行”后会自动经停并继续。",
                    route.DisplayPath(), route.LegCount, BodyTransferPlanner.DisplayName(_selectedTarget));
                if (_bodyPlanAutoLand)
                {
                    _status += "最终目标圆化后将自动着陆。";
                }
            }
            else
            {
                _status = string.Format(
                    "转移计划已生成：{0} 个节点，总 Δv 约 {1:0.0} m/s。请在地图上检查节点，然后点击“执行”。",
                    plan.Nodes.Count, plan.TotalNodeDv);
                if (_bodyPlanAutoLand)
                {
                    _status += "抵达并圆化后将自动着陆于 " +
                               BodyTransferPlanner.DisplayName(_selectedTarget) + "。";
                }
            }
        }

        private bool CanExecuteCurrent(Vessel vessel)
        {
            return !Busy() && _mode == 0 && _plan != null && _bodyMission == null &&
                   KspNodeUtil.HasFutureNodes(vessel);
        }

        private bool CanExecuteBody(Vessel vessel)
        {
            return !Busy() && _mode == 1 && _bodyPlan != null && _bodyRoute != null &&
                   _bodyRoute.LegCount >= 1 && _bodyMission == null &&
                   KspNodeUtil.HasFutureNodes(vessel);
        }

        private bool CanExecuteLanding(Vessel vessel)
        {
            if (Busy() || _mode != 2 || vessel == null || vessel.mainBody == null ||
                vessel.orbit == null)
            {
                return false;
            }
            if (_landing != null && _landing.IsComplete)
            {
                return false;
            }
            string landError;
            if (!LandingController.IsSupportedBody(vessel.mainBody, out landError))
            {
                return false;
            }
            if (!vessel.IsControllable || vessel.Autopilot == null ||
                vessel.Landed || vessel.Splashed)
            {
                return false;
            }
            return vessel.situation == Vessel.Situations.ORBITING ||
                   vessel.situation == Vessel.Situations.SUB_ORBITAL;
        }

        private void DoExecute(Vessel vessel)
        {
            if (Busy())
            {
                return;
            }
            if (_mode == 0)
            {
                if (_plan == null)
                {
                    SetIdleStatus("请先规划。");
                    return;
                }
                _executor.AutoStage = _autoStage;
                _executor.ResetStatus();
                _executor.Begin(vessel);
                return;
            }
            if (_mode == 2)
            {
                DoExecuteLanding(vessel);
                return;
            }

            if (_bodyPlan == null || _bodyRoute == null)
            {
                SetIdleStatus("请先规划转移。");
                return;
            }
            if (_bodyRoute.Bodies.Count < 2 || vessel.mainBody != _bodyRoute.Bodies[0])
            {
                SetIdleStatus("当前天体已改变，请重新规划航线。");
                return;
            }
            double typedFinalAltitude;
            if (!TryParseKm(_targetAltitudeText, out typedFinalAltitude) ||
                Math.Abs(typedFinalAltitude - _bodyFinalAltitude) > 0.5)
            {
                SetIdleStatus("最终轨道高度已更改，请重新规划。");
                return;
            }
            if (_bodyAutoLand != _bodyPlanAutoLand)
            {
                SetIdleStatus("自动着陆选项已更改，请重新规划。");
                return;
            }
            if (_bodyPlanAutoLand)
            {
                string landError;
                if (!LandingController.IsSupportedBody(_bodyRoute.Bodies[_bodyRoute.Bodies.Count - 1],
                        out landError))
                {
                    SetIdleStatus("无法启用自动着陆：" + (landError ?? "目标天体不支持自动着陆。"));
                    return;
                }
            }
            try
            {
                _executor.AutoStage = _autoStage;
                _bodyMission = new BodyRouteMissionController(vessel, _bodyRoute.Bodies,
                    _bodyFinalAltitude, _executor, _bodyPlanAutoLand);
                _bodyMission.StartWithPreparedFirstLeg(_bodyPlan);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                _bodyMission = null;
                SetIdleStatus("启动航线任务时出错：" + ex.Message);
            }
        }

        private void DoExecuteLanding(Vessel vessel)
        {
            if (!CanExecuteLanding(vessel))
            {
                SetIdleStatus("当前状态不满足自动着陆条件，请先点击“检查”查看原因。");
                return;
            }
            if (_landing != null)
            {
                _landing.Stop("自动着陆重新开始。");
                _landing = null;
            }
            try
            {
                KspNodeUtil.ClearAllNodes(vessel);
                _plan = null;
                _bodyPlan = null;
                ClearBodyRouteState();
                _executor.ResetStatus();
                _landing = new LandingController(vessel, _autoStage);
                _landing.Start();
                Debug.Log("[NavPilot] Standalone auto-landing requested on " +
                          BodyTransferPlanner.DisplayName(vessel.mainBody) +
                          "; autoStage=" + _autoStage);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                _landing = null;
                SetIdleStatus("启动自动着陆时出错：" + ex.Message);
            }
        }

        private void DoStop()
        {
            if (_landing != null && _landing.IsActive)
            {
                _landing.Stop("已停止。");
                _landing = null;
                _executor.ResetStatus();
                _status = "自动着陆已停止，剩余机动节点已保留。";
                return;
            }
            bool hadBodyMission = _bodyMission != null;
            if (hadBodyMission)
            {
                _bodyMission.Stop("已停止。");
                _bodyMission = null;
            }
            if (hadBodyMission)
            {
                // Stopping an automatic inter-body mission is terminal; remaining
                // nodes are left in the flight plan for manual use or a re-plan.
                _bodyPlan = null;
                ClearBodyRouteState();
            }
            _executor.Abort("已停止；剩余机动节点已保留。");
        }

        private void DoClear(Vessel vessel)
        {
            if (Busy())
            {
                return;
            }
            if (_bodyMission != null)
            {
                _bodyMission.Stop("计划已清除。");
                _bodyMission = null;
            }
            if (_landing != null)
            {
                _landing.Stop("计划已清除。");
                _landing = null;
            }
            KspNodeUtil.ClearAllNodes(vessel);
            _plan = null;
            _bodyPlan = null;
            ClearBodyRouteState();
            _executor.ResetStatus();
            _status = "已清除全部机动节点与计划。";
        }

        private void SetIdleStatus(string message)
        {
            if (!_executor.IsActive)
            {
                _executor.ResetStatus();
            }
            _status = message;
        }

        private string CurrentStatus()
        {
            if (_bodyMission != null)
            {
                return _bodyMission.Status;
            }
            if (_landing != null)
            {
                return _landing.Status;
            }
            if (_executor.Status.Length > 0)
            {
                return _executor.Status;
            }
            return _status;
        }

        private void EnsureTargetList(Vessel vessel)
        {
            CelestialBody source = vessel != null ? vessel.mainBody : null;
            int bodyCount = 0;
            FlightGlobals globals = FlightGlobals.fetch;
            if (globals != null && globals.bodies != null)
            {
                bodyCount = globals.bodies.Count;
            }
            if (source != _targetListSource || bodyCount != _targetListBodyCount)
            {
                _targetListSource = source;
                _targetListBodyCount = bodyCount;
                _targetBodies = BodyRoutePlanner.GetAllDestinations(source);
                InvalidateRoutePreview();
            }

            if (_selectedTarget != null && _targetBodies.IndexOf(_selectedTarget) < 0)
            {
                _selectedTarget = null;
            }
            bool hasBodyState = _bodyMission != null || _bodyPlan != null || _bodyRoute != null;
            if (_selectedTarget == null && _targetBodies.Count > 0 && !Busy() && !hasBodyState)
            {
                _selectedTarget = _targetBodies[0];
                _targetAltitudeText = FormatKm(BodyTransferPlanner.DefaultTargetAltitude(_selectedTarget));
            }
            UpdateRoutePreview(vessel);
        }

        private void UpdateRoutePreview(Vessel vessel)
        {
            CelestialBody source = vessel != null ? vessel.mainBody : null;
            if (_mode == _routePreviewMode && source == _routePreviewSource &&
                _selectedTarget == _routePreviewTarget)
            {
                return;
            }
            _routePreviewMode = _mode;
            _routePreviewSource = source;
            _routePreviewTarget = _selectedTarget;
            _routePreview = "";
            if (_mode != 1 || source == null || _selectedTarget == null)
            {
                return;
            }
            if (source.isStar)
            {
                _routePreview = "当前版本不支持从恒星轨道出发。";
                return;
            }
            string error;
            BodyRoute route = BodyRoutePlanner.BuildRoute(source, _selectedTarget, out error);
            if (route == null)
            {
                _routePreview = "航线不可用：" + (error ?? "未知原因");
                return;
            }
            _routePreview = "航线：" + route.DisplayPath() + "（共 " + route.LegCount + " 段）";
        }

        private static bool TryParseKm(string text, out double meters)
        {
            meters = 0.0;
            if (text == null)
            {
                return false;
            }
            string cleaned = text.Trim().Replace(',', '.');
            double km;
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out km) ||
                double.IsNaN(km) || double.IsInfinity(km) || km <= 0.0)
            {
                return false;
            }
            meters = km * 1000.0;
            return true;
        }

        private static string FormatKm(double meters)
        {
            return (meters / 1000.0).ToString("0.#", CultureInfo.InvariantCulture);
        }
    }
}
