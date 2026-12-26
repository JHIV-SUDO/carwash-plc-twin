using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace CarWashTwin
{
    /// <summary>
    /// Binds CarWashHUD.uxml to CarWashPLCSimulator and CarWashCameraRig.
    /// Dynamically creates a Microsoft YaHei SDF FontAsset at runtime so all Chinese glyphs
    /// render crisply in both Unity Editor and standalone Windows builds with zero missing boxes.
    /// </summary>
    [DefaultExecutionOrder(60)]
    public class CarWashHUDController : MonoBehaviour
    {
        public UIDocument uiDocument;
        public CarWashPLCSimulator plc;
        public CarWashCameraRig cameraRig;

        public VisualElement Root { get; private set; }

        private VisualElement _topBar;
        private VisualElement _bottomDock;
        private VisualElement _toastBox;
        private VisualElement _stepBadge;
        private VisualElement _strokeFill;

        private Label _lblStepCode;
        private Label _lblStepTitle;
        private Label _lblStepDetail;
        private Label _lblStrokePct;
        private Label _lblCycleTime;
        private Label _lblWashCount;
        private Label _lblSurfaceState;
        private Label _lblToast;

        private VisualElement _ledQ01, _ledQ02, _ledQ03, _ledQ04, _ledQ05, _ledQ07;
        private VisualElement _ledSq1, _ledSq2, _ledHome, _ledSafe, _ledAlarm;

        private Button _btnStart, _btnStop, _btnEStop, _btnAck, _btnHome;
        private Button _btnMode, _btnJogLeft, _btnJogRight, _btnJogBrush, _btnCar;
        private Button _btnFaultOvl, _btnFaultJam;
        private Button _btnSound, _btnSpeed, _btnHideHud, _btnShowHud;
        private Button[] _camBtns;

        private bool _jogLeftHeld;
        private bool _jogRightHeld;
        private bool _jogBrushToggle;
        private bool _hudHidden;
        private float _toastTimer = 8f;
        private FontAsset _runtimeChineseFont;
        private Font _osFont;

        private void OnEnable()
        {
            if (uiDocument == null) uiDocument = GetComponent<UIDocument>();
            if (plc != null) plc.OnStatusToast += ShowToast;
            BindUI();
        }

        private void OnDisable()
        {
            if (plc != null) plc.OnStatusToast -= ShowToast;
        }

        private void BindUI()
        {
            if (uiDocument == null) return;
            Root = uiDocument.rootVisualElement;
            if (Root == null) return;

            ApplyChineseOSFont(Root);

            _topBar = Root.Q<VisualElement>("top-bar");
            _bottomDock = Root.Q<VisualElement>("bottom-dock");
            _toastBox = Root.Q<VisualElement>("toast-box");
            _stepBadge = Root.Q<VisualElement>("step-badge");
            _strokeFill = Root.Q<VisualElement>("stroke-fill");

            _lblStepCode = Root.Q<Label>("lbl-step-code");
            _lblStepTitle = Root.Q<Label>("lbl-step-title");
            _lblStepDetail = Root.Q<Label>("lbl-step-detail");
            _lblStrokePct = Root.Q<Label>("lbl-stroke-pct");
            _lblCycleTime = Root.Q<Label>("lbl-cycle-time");
            _lblWashCount = Root.Q<Label>("lbl-wash-count");
            _lblSurfaceState = Root.Q<Label>("lbl-surface-state");
            _lblToast = Root.Q<Label>("lbl-toast");

            _ledQ01 = Root.Q<VisualElement>("led-q01");
            _ledQ02 = Root.Q<VisualElement>("led-q02");
            _ledQ03 = Root.Q<VisualElement>("led-q03");
            _ledQ04 = Root.Q<VisualElement>("led-q04");
            _ledQ05 = Root.Q<VisualElement>("led-q05");
            _ledQ07 = Root.Q<VisualElement>("led-q07");
            _ledSq1 = Root.Q<VisualElement>("led-sq1");
            _ledSq2 = Root.Q<VisualElement>("led-sq2");
            _ledHome = Root.Q<VisualElement>("led-home");
            _ledSafe = Root.Q<VisualElement>("led-safe");
            _ledAlarm = Root.Q<VisualElement>("led-alarm");

            _btnStart = Root.Q<Button>("btn-start");
            _btnStop = Root.Q<Button>("btn-stop");
            _btnEStop = Root.Q<Button>("btn-estop");
            _btnAck = Root.Q<Button>("btn-ack");
            _btnHome = Root.Q<Button>("btn-home");

            _btnMode = Root.Q<Button>("btn-mode");
            _btnJogLeft = Root.Q<Button>("btn-jog-left");
            _btnJogRight = Root.Q<Button>("btn-jog-right");
            _btnJogBrush = Root.Q<Button>("btn-jog-brush");
            _btnCar = Root.Q<Button>("btn-car");
            _btnFaultOvl = Root.Q<Button>("btn-fault-ovl");
            _btnFaultJam = Root.Q<Button>("btn-fault-jam");

            _btnSound = Root.Q<Button>("btn-sound");
            if (_btnSound != null) _btnSound.clicked += CarWashProcessAudio.ToggleMute;
            _btnSpeed = Root.Q<Button>("btn-speed");
            _btnHideHud = Root.Q<Button>("btn-hide-hud");
            _btnShowHud = Root.Q<Button>("btn-show-hud");

            _camBtns = new Button[5];
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                _camBtns[i] = Root.Q<Button>($"btn-cam-{i}");
                if (_camBtns[i] != null)
                {
                    _camBtns[i].clicked += () => SelectCameraPreset(idx);
                }
            }

            if (_btnStart != null) _btnStart.clicked += () => plc?.PressStartSB1();
            if (_btnStop != null) _btnStop.clicked += () => plc?.PressStopSB2();
            if (_btnEStop != null) _btnEStop.clicked += () => plc?.ToggleEStopSB0();
            if (_btnAck != null) _btnAck.clicked += () => plc?.PressFaultAck();
            if (_btnHome != null) _btnHome.clicked += () => plc?.PressHomeResetSB3();

            if (_btnMode != null)
            {
                _btnMode.clicked += () =>
                {
                    _jogLeftHeld = false;
                    _jogRightHeld = false;
                    _jogBrushToggle = false;
                    plc?.ToggleAutoManualMode();
                };
            }

            if (_btnJogLeft != null)
            {
                _btnJogLeft.RegisterCallback<PointerDownEvent>(_ => { _jogLeftHeld = true; PushManualJog(); });
                _btnJogLeft.RegisterCallback<PointerUpEvent>(_ => { _jogLeftHeld = false; PushManualJog(); });
                _btnJogLeft.RegisterCallback<PointerLeaveEvent>(_ => { _jogLeftHeld = false; PushManualJog(); });
            }
            if (_btnJogRight != null)
            {
                _btnJogRight.RegisterCallback<PointerDownEvent>(_ => { _jogRightHeld = true; PushManualJog(); });
                _btnJogRight.RegisterCallback<PointerUpEvent>(_ => { _jogRightHeld = false; PushManualJog(); });
                _btnJogRight.RegisterCallback<PointerLeaveEvent>(_ => { _jogRightHeld = false; PushManualJog(); });
            }
            if (_btnJogBrush != null)
            {
                _btnJogBrush.clicked += () =>
                {
                    _jogBrushToggle = !_jogBrushToggle;
                    PushManualJog();
                };
            }
            if (_btnCar != null) _btnCar.clicked += () => plc?.ToggleCarPresentB1();
            if (_btnFaultOvl != null) _btnFaultOvl.clicked += () => plc?.InjectFault(FaultKind.MotorOverload);
            if (_btnFaultJam != null) _btnFaultJam.clicked += () => plc?.InjectFault(FaultKind.TravelTimeout30s);

            if (_btnSpeed != null)
            {
                _btnSpeed.clicked += () =>
                {
                    if (plc == null) return;
                    float next = plc.simSpeed < 1.5f ? 2.0f : (plc.simSpeed < 2.5f ? 3.0f : 1.0f);
                    plc.SetSimSpeed(next);
                };
            }

            if (_btnHideHud != null) _btnHideHud.clicked += () => SetHudHidden(true);
            if (_btnShowHud != null) _btnShowHud.clicked += () => SetHudHidden(false);
        }

        private void ApplyChineseOSFont(VisualElement targetRoot)
        {
            if (_runtimeChineseFont == null)
            {
                _osFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "DengXian", "Arial" }, 64);
                if (_osFont != null)
                {
                    _runtimeChineseFont = FontAsset.CreateFontAsset(
                        _osFont, 64, 6, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 2048, 2048);
                    if (_runtimeChineseFont != null)
                    {
                        _runtimeChineseFont.atlasPopulationMode = AtlasPopulationMode.Dynamic;
                    }
                }
            }
            if (_runtimeChineseFont != null && targetRoot != null)
            {
                targetRoot.style.unityFontDefinition = FontDefinition.FromSDFFont(_runtimeChineseFont);
            }
        }

        private void PushManualJog()
        {
            plc?.SetManualJog(_jogLeftHeld, _jogRightHeld, _jogBrushToggle);
        }

        public void SelectCameraPreset(int idx)
        {
            cameraRig?.ApplyPreset(idx);
            UpdateCameraButtons(idx);
        }

        public void SetHudHidden(bool hidden)
        {
            _hudHidden = hidden;
            if(cameraRig!=null) cameraRig.PanelHidden=hidden;
            DisplayStyle vis = hidden ? DisplayStyle.None : DisplayStyle.Flex;
            if (_topBar != null) _topBar.style.display = vis;
            if (_bottomDock != null) _bottomDock.style.display = vis;
            if (_toastBox != null && hidden) _toastBox.style.display = DisplayStyle.None;
            if (_btnShowHud != null) _btnShowHud.style.display = hidden ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public void ShowToast(string msg, bool isWarning)
        {
            if (_lblToast != null) _lblToast.text = msg;
            if (_toastBox != null)
            {
                _toastBox.EnableInClassList("toast-warn", isWarning);
                if (!_hudHidden) _toastBox.style.display = DisplayStyle.Flex;
            }
            _toastTimer = isWarning ? 5.0f : 3.2f;
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.H))
            {
                SetHudHidden(!_hudHidden);
            }
            if (Input.GetKeyDown(KeyCode.Space) && plc != null)
            {
                if (plc.Snapshot.Auto_Run) plc.PressStopSB2();
                else plc.PressStartSB1();
            }

            if (_toastTimer > 0f)
            {
                _toastTimer -= Time.unscaledDeltaTime;
                if (_toastTimer <= 0f && _toastBox != null)
                {
                    _toastBox.style.display = DisplayStyle.None;
                }
            }

            if (plc == null || Root == null) return;
            RefreshTelemetry(plc.Snapshot);
        }

        private void RefreshTelemetry(CarWashSnapshot s)
        {
            if (_lblStepCode != null) _lblStepCode.text = s.StepCode;
            if (_lblStepTitle != null) _lblStepTitle.text = s.StepTitle;
            if (_lblStepDetail != null) _lblStepDetail.text = s.StepDetail;

            if (_stepBadge != null)
            {
                _stepBadge.EnableInClassList("step-badge-fault", s.Fault_Latch || !s.Safety_OK);
                _stepBadge.EnableInClassList("step-badge-amber", !s.Fault_Latch && (s.Homing_Active || !s.DI_AutoMode));
            }

            float pct = Mathf.Clamp01(s.GantryNorm) * 100f;
            if (_lblStrokePct != null) _lblStrokePct.text = $"{pct:0}%";
            if (_strokeFill != null) _strokeFill.style.width = Length.Percent(pct);

            if (_lblCycleTime != null) _lblCycleTime.text = $"{s.CycleTimeSec:00.0} s";
            if (_lblWashCount != null) _lblWashCount.text = $"{s.TotalWashedCars} 台";
            if (_lblSurfaceState != null)
            {
                if (!s.DI_CarPresent) _lblSurfaceState.text = "无车";
                else if (s.CarFoam > 0.20f) _lblSurfaceState.text = $"泡沫 {s.CarFoam * 100f:0}%";
                else if (s.CarWetness > 0.15f) _lblSurfaceState.text = $"水膜 {s.CarWetness * 100f:0}%";
                else if (s.CarCleanliness >= 0.95f) _lblSurfaceState.text = "洁净干亮";
                else _lblSurfaceState.text = "待洗";
            }

            SetLed(_ledQ01, s.DO_MoveRight, "led-on-cyan");
            SetLed(_ledQ02, s.DO_MoveLeft, "led-on-cyan");
            SetLed(_ledQ03, s.DO_BrushRun, "led-on-amber");
            SetLed(_ledQ04, s.DO_BlowerRun, "led-on-cyan");
            SetLed(_ledQ05, s.DO_WaterPump, "led-on-cyan");
            SetLed(_ledQ07, s.DO_DetSpray, "led-on-green");
            SetLed(_ledSq1, s.DI_LimitL, "led-on-green");
            SetLed(_ledSq2, s.DI_LimitR, "led-on-amber");
            SetLed(_ledHome, s.Home_Ready, "led-on-green");
            SetLed(_ledSafe, s.Safety_OK, "led-on-green");
            SetLed(_ledAlarm, s.DO_AlarmLamp, "led-on-red");

            if (_btnEStop != null)
            {
                _btnEStop.text = s.DI_EStop_NC ? "⏻ 急停 (SB0)" : "⏻ 旋出急停 (SB0)";
                _btnEStop.EnableInClassList("btn-estop-latched", !s.DI_EStop_NC);
            }
            if (_btnMode != null)
            {
                _btnMode.text = s.DI_AutoMode ? "SA1: 自动" : "SA1: 手动";
                _btnMode.EnableInClassList("sub-btn-active", s.DI_AutoMode);
            }
            bool manualEnabled = !s.DI_AutoMode && s.Safety_OK;
            _btnJogLeft?.SetEnabled(manualEnabled);
            _btnJogRight?.SetEnabled(manualEnabled);
            _btnJogBrush?.SetEnabled(manualEnabled);
            _btnJogBrush?.EnableInClassList("sub-btn-active", manualEnabled && _jogBrushToggle);

            if (_btnCar != null)
            {
                _btnCar.text = s.DI_CarPresent ? "B1: 车辆到位" : "B1: 车辆驶离";
                _btnCar.EnableInClassList("sub-btn-active", s.DI_CarPresent);
            }
            if (_btnSound != null)
            {
                _btnSound.text = CarWashProcessAudio.IsMuted ? "静音 M" : "有声 M";
                _btnSound.EnableInClassList("pill-btn-active", !CarWashProcessAudio.IsMuted);
            }
            if (_btnSpeed != null)
            {
                _btnSpeed.text = $"{s.TimeScale:0.#}× 速";
                _btnSpeed.EnableInClassList("pill-btn-active", s.TimeScale > 1.2f);
            }
            if (cameraRig != null)
            {
                UpdateCameraButtons(cameraRig.ActivePresetIndex);
            }
        }

        private void UpdateCameraButtons(int activeIdx)
        {
            if (_camBtns == null) return;
            for (int i = 0; i < _camBtns.Length; i++)
            {
                _camBtns[i]?.EnableInClassList("pill-btn-active", i == activeIdx);
            }
        }

        private void SetLed(VisualElement el, bool active, string onClass)
        {
            if (el == null) return;
            el.EnableInClassList(onClass, active);
        }
    }
}
