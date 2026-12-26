using System;
using UnityEngine;

namespace CarWashTwin
{
    /// <summary>
    /// 1:1 faithful software digital twin of the Siemens S7-1200 G2 Car Wash PLC program:
    /// OB1 scan order: FC1 (Safety &amp; Mode) -> FC2 (12-Step Sequence) -> FC70 (Drive Output Interlock).
    /// </summary>
    public class CarWashPLCSimulator : MonoBehaviour
    {
        [Header("Process Timing Parameters (Matching TIA Portal V20 Project)")]
        [Tooltip("Full rail travel SQ1 <-> SQ2 nominal time at 1x speed (seconds).")]
        public float fullTravelSeconds = 8.5f;
        [Tooltip("V20 inverter acceleration/deceleration ramp (seconds).")]
        public float vfdRampSeconds = 0.45f;
        [Tooltip("Reversal deadband between opposite gantry directions (seconds).")]
        public float reverseDeadbandSeconds = 0.30f;
        [Tooltip("Intermittent scrubbing move duration (S5/S7).")]
        public float scrubMoveSeconds = 3.0f;
        [Tooltip("Intermittent scrubbing stationary dwell duration (S6/S8).")]
        public float scrubDwellSeconds = 5.0f;
        [Tooltip("Unidirectional travel timeout watchdog (seconds).")]
        public float watchdogTimeoutSeconds = 30.0f;

        [Header("Demo Convenience")]
        [Range(0.5f, 4.0f)]
        public float simSpeed = 1.0f;
        public bool startHomedForDemo = true;

        public event Action<string, bool> OnStatusToast;

        // Inputs (%I)
        private bool _diEStopNc = true;
        private bool _diOverloadNc = true;
        private bool _diVfdFaultNc = true;
        private bool _diAutoMode = true;
        private bool _diCarPresent = true;
        private bool _jamInjected = false;

        // Manual jog requests (active only in Manual mode)
        private bool _manualJogLeft = false;
        private bool _manualJogRight = false;
        private bool _manualBrushTest = false;

        // Internal Markers (%M)
        private bool _homeReady = true;
        private bool _autoRun = false;
        private bool _homingActive = false;
        private bool _safetyOk = true;
        private bool _faultLatch = false;
        private FaultKind _activeFault = FaultKind.None;

        // Sequence Machine (FC2)
        private WashStep _step = WashStep.S0_Standby;
        private float _stepTimer = 0f;
        private float _deadbandTimer = 0f;
        private int _lastMoveDir = 0; // -1 left, +1 right, 0 idle
        private int _scrubDwellCount = 0;
        private int _dryPassCount = 0;
        private float _cycleTime = 0f;
        private float _watchdogTimer = 0f;
        private int _totalWashedCars = 0;

        // Kinematics (0 = SQ1 left home, 1 = SQ2 right limit)
        private float _gantryNorm = 0f;
        private float _gantryVelNorm = 0f;

        // Surface cleanliness simulation (0..1)
        private float _carWetness = 0f;
        private float _carFoam = 0f;
        private float _carCleanliness = 0.25f;

        // Physical outputs after FC70 (%Q)
        private bool _doVfdEnable;
        private bool _doMoveRight;
        private bool _doMoveLeft;
        private bool _doBrushRun;
        private bool _doBlowerRun;
        private bool _doWaterPump;
        private bool _doStartLamp;
        private bool _doDetSpray;
        private bool _doHomeLamp;
        private bool _doAlarmLamp;

        public CarWashSnapshot Snapshot { get; private set; }

        private void Awake()
        {
            _homeReady = startHomedForDemo;
            _gantryNorm = 0f;
            _carCleanliness = 0.25f;
            EvaluateScan(0f);
        }

        private void Update()
        {
            float dt = Mathf.Min(Time.deltaTime, 0.05f) * simSpeed;
            EvaluateScan(dt);
        }

        // ==================== Operator Commands (HMI / Pushbuttons) ====================

        public void PressStartSB1()
        {
            if (!_safetyOk || _faultLatch)
            {
                RaiseToast("安全链未就绪或存在未确认故障，无法启动！", true);
                return;
            }
            if (!_diAutoMode)
            {
                RaiseToast("当前为手动模式 (SA1)，请先切换至自动模式。", true);
                return;
            }
            if (!_diCarPresent)
            {
                RaiseToast("光电传感器 B1 未检测到车辆到位，请先令车辆进位。", true);
                return;
            }
            if (!_homeReady || _gantryNorm > 0.015f)
            {
                RaiseToast("未回零拒启：原点许可 Home_Ready=0，请先按下强制回零 (SB3)！", true);
                return;
            }
            if (_homingActive)
            {
                RaiseToast("正在执行强制回零，请待到达左原点 SQ1 后再启动。", true);
                return;
            }
            if (_autoRun)
            {
                RaiseToast("自动洗车循环已在运行中。", false);
                return;
            }

            _autoRun = true;
            _step = WashStep.S1_PreWashRight;
            _stepTimer = 0f;
            _scrubDwellCount = 0;
            _dryPassCount = 0;
            _cycleTime = 0f;
            _watchdogTimer = 0f;
            _carCleanliness = 0.20f;
            EvaluateScan(0f);
            RaiseToast("启动自动洗车：进入 S1 高压预洗（喷水 + 滚刷右行）", false);
        }

        public void PressStopSB2()
        {
            if (_autoRun || _homingActive)
            {
                _autoRun = false;
                _homingActive = false;
                _step = WashStep.S0_Standby;
                _stepTimer = 0f;
                _watchdogTimer = 0f;
                // Stopping away from SQ1 invalidates Home_Ready per interlock spec
                if (_gantryNorm > 0.015f)
                {
                    _homeReady = false;
                    RaiseToast("已执行正常停止 (SB2)：龙门未在原点，重启前需强制回零。", false);
                }
                else
                {
                    RaiseToast("已执行正常停止 (SB2)，回到 S0 待机状态。", false);
                }
                EvaluateScan(0f);
            }
            else
            {
                RaiseToast("系统当前处于 S0 待机状态。", false);
            }
        }

        public void TriggerEStopSB0(bool engaged)
        {
            _diEStopNc = !engaged;
            if (engaged)
            {
                LatchFault(FaultKind.EStop, "急停触发 (SB0)：安全链断开，全路输出立即封锁并清除原点许可！");
            }
            else
            {
                EvaluateScan(0f);
                RaiseToast("急停旋钮已旋出恢复常闭，请点击【故障确认】清除故障锁存。", false);
            }
        }

        public void ToggleEStopSB0()
        {
            TriggerEStopSB0(_diEStopNc);
        }

        public void PressFaultAck()
        {
            if (!_faultLatch)
            {
                RaiseToast("当前无锁存故障。", false);
                return;
            }
            if (!_diEStopNc)
            {
                RaiseToast("急停按钮 SB0 仍处于拍下状态，请先旋出急停再确认！", true);
                return;
            }
            // Clear injected transient faults on confirmation
            _diOverloadNc = true;
            _diVfdFaultNc = true;
            _jamInjected = false;
            _faultLatch = false;
            _activeFault = FaultKind.None;
            _watchdogTimer = 0f;
            EvaluateScan(0f);
            RaiseToast("故障锁存已清除（Safety_OK=1）；Home_Ready=0，请执行强制回零 (SB3)。", false);
        }

        public void PressHomeResetSB3()
        {
            if (!_safetyOk || _faultLatch)
            {
                RaiseToast("安全链断开或故障未确认，禁止回零！", true);
                return;
            }
            if (_autoRun)
            {
                RaiseToast("自动运行中请先停止后再执行回零。", true);
                return;
            }
            if (_gantryNorm <= 0.005f)
            {
                _gantryNorm = 0f;
                _homeReady = true;
                _homingActive = false;
                RaiseToast("龙门已在左原点 SQ1，原点许可 Home_Ready 已置 1（HL2 点亮）。", false);
                return;
            }
            _homingActive = true;
            _step = WashStep.S0_Standby;
            _watchdogTimer = 0f;
            EvaluateScan(0f);
            RaiseToast("开始单独强制回零 (SB3)：仅左移 Q0.2 有效，五路工艺介质全封锁。", false);
        }

        public void ToggleAutoManualMode()
        {
            SetAutoMode(!_diAutoMode);
        }

        public void SetAutoMode(bool autoMode)
        {
            if (_diAutoMode == autoMode) return;
            _diAutoMode = autoMode;
            _manualJogLeft = false;
            _manualJogRight = false;
            _manualBrushTest = false;
            if (!autoMode)
            {
                // Hard isolation: switching SA1 to Manual immediately resets auto sequence
                _autoRun = false;
                _homingActive = false;
                _step = WashStep.S0_Standby;
                _homeReady = false;
                RaiseToast("切换至手动调试模式 (SA1=手动)：自动步号归零，可安全点动。", false);
            }
            else
            {
                if (_gantryNorm <= 0.01f && _safetyOk && !_faultLatch)
                {
                    _homeReady = true;
                }
                RaiseToast("切换至自动模式 (SA1=自动)。", false);
            }
        }

        public void SetManualJog(bool left, bool right, bool brush)
        {
            if (_diAutoMode)
            {
                _manualJogLeft = false;
                _manualJogRight = false;
                _manualBrushTest = false;
                return;
            }
            _manualJogLeft = left && !right;
            _manualJogRight = right && !left;
            _manualBrushTest = brush;
        }

        public void ToggleCarPresentB1()
        {
            if (_autoRun)
            {
                RaiseToast("自动洗车过程中禁止车辆进出，请先停止。", true);
                return;
            }
            _diCarPresent = !_diCarPresent;
            if (_diCarPresent)
            {
                _carWetness = 0f;
                _carFoam = 0f;
                _carCleanliness = 0.25f;
                RaiseToast("车辆已驶入工位并停稳（光电传感器 B1=1）。", false);
            }
            else
            {
                RaiseToast("车辆已驶离洗车工位（光电传感器 B1=0）。", false);
            }
        }

        public void InjectFault(FaultKind kind)
        {
            switch (kind)
            {
                case FaultKind.MotorOverload:
                    _diOverloadNc = false;
                    LatchFault(FaultKind.MotorOverload, "注入故障：热继电器过载 (%I1.0 常闭断开)，整机锁停！");
                    break;
                case FaultKind.VfdFault:
                    _diVfdFaultNc = false;
                    LatchFault(FaultKind.VfdFault, "注入故障：SINAMICS V20 变频器异常 (%I1.1 断开)，整机锁停！");
                    break;
                case FaultKind.TravelTimeout30s:
                    _jamInjected = true;
                    if (_autoRun || _homingActive)
                    {
                        // Fast-forward watchdog to 26.5s so user sees the 30s timeout trip cleanly within 3.5s
                        _watchdogTimer = Mathf.Max(_watchdogTimer, watchdogTimeoutSeconds - 3.5f);
                        RaiseToast("注入机械卡阻：龙门受阻停滞，30 s 单向超时看门狗即将触发！", true);
                    }
                    else
                    {
                        LatchFault(FaultKind.TravelTimeout30s, "30 s 单向超时看门狗触发：判定限位失效或机械卡阻，锁停报警！");
                    }
                    break;
            }
        }

        public void SetSimSpeed(float speed)
        {
            simSpeed = Mathf.Clamp(speed, 0.5f, 4.0f);
            RaiseToast($"演示倍速已切换为 {simSpeed:0.#}×", false);
        }

        // Fast jump helper for testing/demo inspection
        public void JumpToStepForPreview(WashStep targetStep, float gantryPosNorm)
        {
            _diEStopNc = true;
            _diOverloadNc = true;
            _diVfdFaultNc = true;
            _jamInjected = false;
            _faultLatch = false;
            _activeFault = FaultKind.None;
            _diAutoMode = true;
            _diCarPresent = true;
            _homingActive = false;
            _gantryNorm = Mathf.Clamp01(gantryPosNorm);
            _step = targetStep;
            _stepTimer = 0f;
            _deadbandTimer = 0f;
            _autoRun = targetStep != WashStep.S0_Standby && targetStep != WashStep.S12_Complete;
            _homeReady = targetStep == WashStep.S0_Standby && _gantryNorm < 0.01f;
            _carWetness = (int)targetStep >= 1 && (int)targetStep <= 8 ? 0.9f : (targetStep == WashStep.S9_DryRight ? 0.45f : 0f);
            _carFoam = (targetStep == WashStep.S3_DetergentRight || targetStep == WashStep.S4_DetergentLeft) ? 0.85f
                : ((int)targetStep >= 5 && (int)targetStep <= 8 ? 0.55f : 0f);
            EvaluateScan(0.016f);
        }

        private void LatchFault(FaultKind kind, string msg)
        {
            _faultLatch = true;
            _activeFault = kind;
            _autoRun = false;
            _homingActive = false;
            _homeReady = false;
            _step = WashStep.S0_Standby;
            _manualJogLeft = false;
            _manualJogRight = false;
            _manualBrushTest = false;
            EvaluateScan(0f);
            RaiseToast(msg, true);
        }

        private void RaiseToast(string message, bool isWarning)
        {
            OnStatusToast?.Invoke(message, isWarning);
        }

        // ==================== Core OB1 Scan Cycle ====================

        private void EvaluateScan(float dt)
        {
            // ----- FC1: Safety Chain & Limit Switches -----
            bool limitL = _gantryNorm <= 0.002f;
            bool limitR = _gantryNorm >= 0.998f;

            if (!_diEStopNc && !_faultLatch)
            {
                LatchFault(FaultKind.EStop, "急停常闭触点断开，触发安全锁存！");
            }
            else if (!_diOverloadNc && !_faultLatch)
            {
                LatchFault(FaultKind.MotorOverload, "热过载保护断开，触发安全锁存！");
            }
            else if (!_diVfdFaultNc && !_faultLatch)
            {
                LatchFault(FaultKind.VfdFault, "V20 变频器故障断开，触发安全锁存！");
            }

            _safetyOk = _diEStopNc && _diOverloadNc && _diVfdFaultNc && !_faultLatch;

            // Intermediate request bits (%M60.*)
            bool reqRight = false;
            bool reqLeft = false;
            bool reqBrush = false;
            bool reqBlower = false;
            bool reqWater = false;
            bool reqDet = false;

            // ----- FC2: Sequence / Homing / Manual Request Logic -----
            if (!_safetyOk)
            {
                _autoRun = false;
                _homingActive = false;
                _step = WashStep.S0_Standby;
            }
            else if (_homingActive)
            {
                // Independent forced homing: ONLY left move requested; all media locked out
                if (limitL)
                {
                    _gantryNorm = 0f;
                    _homingActive = false;
                    _homeReady = true;
                    _watchdogTimer = 0f;
                    RaiseToast("强制回零完成：已触达左原点 SQ1，原点许可 Home_Ready=1（HL2 亮）。", false);
                }
                else
                {
                    reqLeft = true;
                }
            }
            else if (!_diAutoMode)
            {
                // Manual mode jog (still strictly guarded by FC70 safety + SQ1/SQ2)
                reqLeft = _manualJogLeft && !limitL;
                reqRight = _manualJogRight && !limitR;
                reqBrush = _manualBrushTest;
                if (!limitL) _homeReady = false;
            }
            else if (_autoRun)
            {
                _cycleTime += dt;
                _stepTimer += dt;
                RunAutoStateMachine(limitL, limitR, out reqRight, out reqLeft, out reqBrush, out reqBlower, out reqWater, out reqDet);
            }

            // ----- Reversal Deadband (300 ms protection before changing travel direction) -----
            int desiredDir = reqRight ? 1 : (reqLeft ? -1 : 0);
            if (desiredDir != 0 && _lastMoveDir != 0 && desiredDir != _lastMoveDir)
            {
                _deadbandTimer = reverseDeadbandSeconds;
                _lastMoveDir = desiredDir; // Commit target direction immediately so 300ms deadband counts down once
            }
            if (_deadbandTimer > 0f)
            {
                _deadbandTimer = Mathf.Max(0f, _deadbandTimer - dt);
                reqRight = false;
                reqLeft = false;
            }
            else if (desiredDir != 0)
            {
                _lastMoveDir = desiredDir;
            }

            // ----- FC70: Hardware-Faithful Drive Output Interlock (%Q) -----
            bool rawMoveRight = _safetyOk && reqRight && !reqLeft && !limitR;
            bool rawMoveLeft = _safetyOk && reqLeft && !reqRight && !limitL;
            // Mutual exclusion check
            _doMoveRight = rawMoveRight && !rawMoveLeft;
            _doMoveLeft = rawMoveLeft && !rawMoveRight;
            _doVfdEnable = _safetyOk && (_doMoveRight || _doMoveLeft);

            // Media strictly locked out during Homing or Safety fault
            bool mediaPermit = _safetyOk && !_homingActive;
            _doBrushRun = mediaPermit && reqBrush;
            _doBlowerRun = mediaPermit && reqBlower;
            _doWaterPump = mediaPermit && reqWater;
            _doDetSpray = mediaPermit && reqDet;

            _doStartLamp = _autoRun && _safetyOk;
            _doHomeLamp = _homeReady && limitL && _safetyOk;
            _doAlarmLamp = _faultLatch || !_safetyOk;

            // ----- 30 s Unidirectional Travel Timeout Watchdog -----
            if (_doMoveRight || _doMoveLeft)
            {
                _watchdogTimer += dt;
                if (_watchdogTimer >= watchdogTimeoutSeconds)
                {
                    LatchFault(FaultKind.TravelTimeout30s, "30 s 单向超时看门狗触发：龙门超时未触达限位，整机锁停报警！");
                    _doMoveRight = false;
                    _doMoveLeft = false;
                    _doVfdEnable = false;
                    _doAlarmLamp = true;
                }
            }
            else
            {
                _watchdogTimer = 0f;
            }

            // ----- Physical Plant Kinematics (V20 Inverter Ramp & Rail Integration) -----
            float targetVel = _jamInjected ? 0f : (_doMoveRight ? 1f : (_doMoveLeft ? -1f : 0f));
            float rampRate = 1f / Mathf.Max(0.08f, vfdRampSeconds);
            _gantryVelNorm = Mathf.MoveTowards(_gantryVelNorm, targetVel, rampRate * dt);
            if (!_safetyOk) _gantryVelNorm = 0f;

            float speedPerSec = 1f / Mathf.Max(1.0f, fullTravelSeconds);
            _gantryNorm = Mathf.Clamp01(_gantryNorm + _gantryVelNorm * speedPerSec * dt);

            // ----- Car Surface Wetness & Foam Dynamics -----
            bool overCar = _diCarPresent && _gantryNorm >= 0.16f && _gantryNorm <= 0.88f;
            if (overCar)
            {
                if (_doWaterPump)
                {
                    _carWetness = Mathf.MoveTowards(_carWetness, 1.0f, dt * 0.45f);
                    _carFoam = Mathf.MoveTowards(_carFoam, 0.0f, dt * 0.35f);
                    _carCleanliness = Mathf.MoveTowards(_carCleanliness, 0.48f, dt * 0.12f);
                }
                if (_doDetSpray)
                {
                    _carFoam = Mathf.MoveTowards(_carFoam, 1.0f, dt * 0.42f);
                    _carWetness = Mathf.MoveTowards(_carWetness, 0.85f, dt * 0.25f);
                }
                if (_doBrushRun && !_doWaterPump)
                {
                    // Scrubbing works foam into clean wet sheen
                    _carFoam = Mathf.MoveTowards(_carFoam, 0.22f, dt * 0.06f);
                    _carWetness = Mathf.MoveTowards(_carWetness, 0.88f, dt * 0.15f);
                    _carCleanliness = Mathf.MoveTowards(_carCleanliness, 0.86f, dt * 0.08f);
                }
                if (_doBlowerRun)
                {
                    _carFoam = Mathf.MoveTowards(_carFoam, 0.0f, dt * 0.45f);
                    _carWetness = Mathf.MoveTowards(_carWetness, 0.0f, dt * 0.28f);
                    _carCleanliness = Mathf.MoveTowards(_carCleanliness, 1.0f, dt * 0.12f);
                }
            }

            // Refresh immutable telemetry snapshot
            BuildSnapshot(limitL, limitR);
        }

        private void RunAutoStateMachine(
            bool limitL, bool limitR,
            out bool reqRight, out bool reqLeft,
            out bool reqBrush, out bool reqBlower,
            out bool reqWater, out bool reqDet)
        {
            reqRight = reqLeft = reqBrush = reqBlower = reqWater = reqDet = false;

            switch (_step)
            {
                case WashStep.S1_PreWashRight:
                    reqRight = true;
                    reqWater = true;
                    reqBrush = true;
                    if (limitR)
                    {
                        EnterStep(WashStep.S2_PreWashLeft);
                    }
                    break;

                case WashStep.S2_PreWashLeft:
                    reqLeft = true;
                    reqWater = true;
                    reqBrush = true;
                    if (limitL)
                    {
                        EnterStep(WashStep.S3_DetergentRight);
                        RaiseToast("预洗往返完成 → 进入 S3 喷洒清洁剂（关水停刷、均匀覆膜）", false);
                    }
                    break;

                case WashStep.S3_DetergentRight:
                    reqRight = true;
                    reqDet = true;
                    if (limitR)
                    {
                        EnterStep(WashStep.S4_DetergentLeft);
                    }
                    break;

                case WashStep.S4_DetergentLeft:
                    reqLeft = true;
                    reqDet = true;
                    if (limitL)
                    {
                        _scrubDwellCount = 0;
                        EnterStep(WashStep.S5_ScrubRightMove);
                        RaiseToast("喷剂往返完成 → 进入 S5–S8 双向间歇精刷（3 s 步进 / 5 s 定刷）", false);
                    }
                    break;

                case WashStep.S5_ScrubRightMove:
                    reqRight = true;
                    if (limitR)
                    {
                        _scrubDwellCount = 0;
                        EnterStep(WashStep.S7_ScrubLeftMove);
                    }
                    else if (_scrubDwellCount < 2 && _stepTimer >= scrubMoveSeconds)
                    {
                        EnterStep(WashStep.S6_ScrubRightDwell);
                    }
                    break;

                case WashStep.S6_ScrubRightDwell:
                    reqBrush = true; // Stationary brushing only
                    if (_stepTimer >= scrubDwellSeconds)
                    {
                        _scrubDwellCount++;
                        EnterStep(WashStep.S5_ScrubRightMove);
                    }
                    break;

                case WashStep.S7_ScrubLeftMove:
                    reqLeft = true;
                    if (limitL)
                    {
                        _dryPassCount = 0;
                        EnterStep(WashStep.S9_DryRight);
                        RaiseToast("间歇精刷完成 → 进入 S9–S10 双次强力风干（往返两轮）", false);
                    }
                    else if (_scrubDwellCount < 2 && _stepTimer >= scrubMoveSeconds)
                    {
                        EnterStep(WashStep.S8_ScrubLeftDwell);
                    }
                    break;

                case WashStep.S8_ScrubLeftDwell:
                    reqBrush = true; // Stationary brushing only
                    if (_stepTimer >= scrubDwellSeconds)
                    {
                        _scrubDwellCount++;
                        EnterStep(WashStep.S7_ScrubLeftMove);
                    }
                    break;

                case WashStep.S9_DryRight:
                    reqRight = true;
                    reqBlower = true;
                    if (limitR)
                    {
                        EnterStep(WashStep.S10_DryLeft);
                    }
                    break;

                case WashStep.S10_DryLeft:
                    reqLeft = true;
                    reqBlower = true;
                    if (limitL)
                    {
                        _dryPassCount++;
                        if (_dryPassCount < 2)
                        {
                            EnterStep(WashStep.S9_DryRight);
                            RaiseToast("第 1 轮强力风干完成 → 开始第 2 轮风干扫尾", false);
                        }
                        else
                        {
                            EnterStep(WashStep.S12_Complete);
                        }
                    }
                    break;

                case WashStep.S12_Complete:
                    _totalWashedCars++;
                    _autoRun = false;
                    _homeReady = true;
                    _carWetness = 0f;
                    _carFoam = 0f;
                    _carCleanliness = 1f;
                    _step = WashStep.S0_Standby;
                    _stepTimer = 0f;
                    RaiseToast($"全周期洗车完工！龙门归位 SQ1、启动灯熄灭（累计洗车 {_totalWashedCars} 台）。", false);
                    break;
            }
        }

        private void EnterStep(WashStep next)
        {
            _step = next;
            _stepTimer = 0f;
            _watchdogTimer = 0f;
        }

        private void BuildSnapshot(bool limitL, bool limitR)
        {
            GetStepLabels(_step, out string code, out string title, out string detail);
            if (_faultLatch)
            {
                code = "FAULT";
                title = GetFaultLabel(_activeFault);
                detail = "安全链锁存，请先排障并点击【故障确认】后执行【强制回零】";
            }
            else if (_homingActive)
            {
                code = "HOME";
                title = "强制回零中 (SB3)";
                detail = "仅 Q0.2 左移有效，五路工艺介质全部封锁，直至触达 SQ1";
            }
            else if (!_diAutoMode)
            {
                code = "MAN";
                title = "手动调试模式 (SA1)";
                detail = "自动步号已清零，可使用底部点动按钮单步测试左右移与滚刷";
            }

            Snapshot = new CarWashSnapshot
            {
                Step = _step,
                StepCode = code,
                StepTitle = title,
                StepDetail = detail,
                DI_Start = _autoRun,
                DI_Stop = false,
                DI_EStop_NC = _diEStopNc,
                DI_HomeRst = _homingActive,
                DI_AutoMode = _diAutoMode,
                DI_LimitL = limitL,
                DI_LimitR = limitR,
                DI_CarPresent = _diCarPresent,
                DI_Overload_NC = _diOverloadNc,
                DI_VfdFault_NC = _diVfdFaultNc,
                Home_Ready = _homeReady,
                Auto_Run = _autoRun,
                Homing_Active = _homingActive,
                Safety_OK = _safetyOk,
                Fault_Latch = _faultLatch,
                ActiveFault = _activeFault,
                DO_VfdEnable = _doVfdEnable,
                DO_MoveRight = _doMoveRight,
                DO_MoveLeft = _doMoveLeft,
                DO_BrushRun = _doBrushRun,
                DO_BlowerRun = _doBlowerRun,
                DO_WaterPump = _doWaterPump,
                DO_StartLamp = _doStartLamp,
                DO_DetSpray = _doDetSpray,
                DO_HomeLamp = _doHomeLamp,
                DO_AlarmLamp = _doAlarmLamp,
                GantryNorm = _gantryNorm,
                GantryVelNorm = _gantryVelNorm,
                CycleTimeSec = _cycleTime,
                StepTimerSec = _stepTimer,
                WatchdogSec = _watchdogTimer,
                ScrubDwellCount = _scrubDwellCount,
                DryCycleCount = _dryPassCount,
                TotalWashedCars = _totalWashedCars,
                TimeScale = simSpeed,
                CarWetness = _carWetness,
                CarFoam = _carFoam,
                CarCleanliness = _carCleanliness,
                JamFaultInjected = _jamInjected
            };
        }

        private string GetFaultLabel(FaultKind kind)
        {
            switch (kind)
            {
                case FaultKind.EStop: return "急停锁存 (SB0)";
                case FaultKind.MotorOverload: return "热继过载保护";
                case FaultKind.VfdFault: return "V20 变频器故障";
                case FaultKind.TravelTimeout30s: return "30 s 单向超时故障";
                default: return "安全故障锁存";
            }
        }

        private void GetStepLabels(WashStep s, out string code, out string title, out string detail)
        {
            switch (s)
            {
                case WashStep.S0_Standby:
                    code = "S0";
                    title = _homeReady ? "待机就绪" : "待回零复位";
                    detail = _homeReady ? "龙门位于左原点 SQ1，原点许可已就绪，可按下 SB1 启动洗车" : "原点许可未建立，请先按 SB3 强制回零至 SQ1";
                    break;
                case WashStep.S1_PreWashRight:
                    code = "S1";
                    title = "高压预洗 · 右行";
                    detail = "高压水泵 Q0.5 与滚刷 Q0.3 同步投入，龙门沿导轨右行至 SQ2";
                    break;
                case WashStep.S2_PreWashLeft:
                    code = "S2";
                    title = "高压预洗 · 左行";
                    detail = "经 300 ms 换向死区折返，保持高压喷水与滚刷返回左原点 SQ1";
                    break;
                case WashStep.S3_DetergentRight:
                    code = "S3";
                    title = "喷洒清洁剂 · 右行";
                    detail = "关水停刷，仅开清洁剂电磁阀 Q0.7，右行均匀雾化覆膜车体";
                    break;
                case WashStep.S4_DetergentLeft:
                    code = "S4";
                    title = "喷洒清洁剂 · 左行";
                    detail = "保持清洁剂均匀喷淋返回 SQ1，为双向间歇精刷做好润滑";
                    break;
                case WashStep.S5_ScrubRightMove:
                    code = "S5";
                    title = $"右向精刷 · 步进 ({_scrubDwellCount}/2)";
                    detail = _scrubDwellCount < 2 ? "滚刷暂停、龙门右向步进 3 s 定位至刷洗工位" : "两次定刷已计满，继续右行至右极限 SQ2 换向";
                    break;
                case WashStep.S6_ScrubRightDwell:
                    code = "S6";
                    title = $"右向精刷 · 定刷 ({_scrubDwellCount + 1}/2)";
                    detail = $"龙门驻车、三刷高速定点精刷 5 s（已刷 {_stepTimer:0.0} / {scrubDwellSeconds:0} s）";
                    break;
                case WashStep.S7_ScrubLeftMove:
                    code = "S7";
                    title = $"左向精刷 · 步进 ({_scrubDwellCount}/2)";
                    detail = _scrubDwellCount < 2 ? "滚刷暂停、龙门左向步进 3 s 定位至刷洗工位" : "两次定刷已计满，继续左行回 SQ1 切入风干";
                    break;
                case WashStep.S8_ScrubLeftDwell:
                    code = "S8";
                    title = $"左向精刷 · 定刷 ({_scrubDwellCount + 1}/2)";
                    detail = $"龙门驻车、三刷高速定点精刷 5 s（已刷 {_stepTimer:0.0} / {scrubDwellSeconds:0} s）";
                    break;
                case WashStep.S9_DryRight:
                    code = "S9";
                    title = $"强力风干 · 右行 (第 {_dryPassCount + 1}/2 轮)";
                    detail = "顶部三风机高速启动，风刀层流吹扫车体水分至右极限 SQ2";
                    break;
                case WashStep.S10_DryLeft:
                    code = "S10";
                    title = $"强力风干 · 左行 (第 {_dryPassCount + 1}/2 轮)";
                    detail = "强力风刀回扫至左原点 SQ1，计满两轮后自动完工归零";
                    break;
                default:
                    code = "S12";
                    title = "完工归位";
                    detail = "全流程闭环结束，累计计数 +1，启动灯熄灭";
                    break;
            }
        }
    }
}
