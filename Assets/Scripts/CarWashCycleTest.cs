using UnityEngine;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine.UIElements;
#endif

namespace CarWashTwin
{
    // No scene component. Only a Windows Player explicitly started for QA installs this driver.
    public sealed class CarWashCycleTest : MonoBehaviour
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.FindIndex(args, a => string.Equals(a, "-washQA", StringComparison.OrdinalIgnoreCase));
            if (i < 0) return;
            try
            {
                string path = i + 1 < args.Length ? args[i + 1] : "";
                string root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root) || root.Length < 3 || !Directory.Exists(path) ||
                    Directory.EnumerateFileSystemEntries(path).Any())
                    throw new ArgumentException("-washQA requires an existing empty directory with an absolute path.");
                var qa = new GameObject("Car wash QA").AddComponent<CarWashCycleTest>();
                qa.output = Path.GetFullPath(path);
                qa.preview = args.Any(a => string.Equals(a, "-washShort", StringComparison.OrdinalIgnoreCase));
                qa.begin = Now;
                Application.runInBackground = true;
            }
            catch (Exception e)
            {
                Debug.LogError(e);
                Application.Quit(2);
            }
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly int[] Sequence = { 0,1,2,3,4,5,6,5,6,5,7,8,7,8,7,9,10,9,10,12,0 };
        // The same 1-based keys as the keyboard. Index = PLC step number.
        static readonly int[] View = { 1,2,3,3,2,4,3,1,2,2,3,0,1 };
        static double Now => Time.realtimeSinceStartupAsDouble;
        CarWashPLCSimulator plc;
        CarWashCameraRig cameraRig;
        CarWashVisualRig rig;
        CarWashHUDController hud;
        CarWashProcessAudio sound;
        VisualElement root;
        Label stepLabel;
        StyleEnum<DisplayStyle> normalDisplay;
        CarWashSnapshot S => plc.Snapshot;
        int Step => (int)S.Step;

        string output, phase = "init";
        bool preview, finished, clean;
        StreamWriter trace;
        double begin, nextLog, prevTime;
        int pngCount, scans, lastPngFrame = -10;
        readonly List<string> errors = new List<string>();
        readonly List<double> intervals = new List<double>();
        readonly List<int> history = new List<int>();
        readonly float[] pcm = new float[1024];
        float level, peak, before, muted, after;
        int quietBlocks;
        long mutedFrames;
        double cycleWall;
        int cycleFrames;
        float cycleSim;
        int channels;

        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        void Update()
        {
            if (!finished && output != null && Now - begin > (preview ? 60 : 180))
                End("Timed out in " + phase);
        }

        void OnApplicationQuit()
        {
            if (!finished && output != null) End("Player closed early", false);
        }

        void OnLog(string text, string stack, LogType type)
        {
            if (type == LogType.Assert || type == LogType.Exception || type == LogType.Error)
                if (errors.Count < 10) errors.Add(phase + ": " + text + "\n" + stack);
        }

        IEnumerator Start()
        {
            if (output == null) yield break;
            Application.logMessageReceived += OnLog;
            var run = Run();
            var eof = new WaitForEndOfFrame();
            while (!finished)
            {
                yield return eof;
                if (finished) yield break;
                try
                {
                    if (plc != null) Inspect();
                    if (!run.MoveNext()) End(null);
                }
                catch (Exception e) { End(phase + ": " + e); }
            }
        }

        IEnumerator Run()
        {
            trace = new StreamWriter(new FileStream(Path.Combine(output, "trace.csv"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
            trace.WriteLine("wall_s,frame,phase,event,step,hud,key,clean,cycle_s,step_s,pos,rig_x,velocity,dwell,dry,cars,watchdog_s,jam,estop_nc,safety,latch,fault,home,homing,auto,sq1,sq2,vfd,right,left,brush,blower,water,foam,mute,layers,listener_rms,source_rms");
            plc = FindAnyObjectByType<CarWashPLCSimulator>();
            cameraRig = FindAnyObjectByType<CarWashCameraRig>();
            rig = FindAnyObjectByType<CarWashVisualRig>();
            hud = FindAnyObjectByType<CarWashHUDController>();
            sound = CarWashProcessAudio.Instance;
            Require(plc && cameraRig && rig && rig.gantryRoot && hud && hud.uiDocument, "Missing PLC, rig, camera or HUD");
            Require(hud.plc == plc && rig.plc == plc && hud.cameraRig == cameraRig, "Scene references mismatch");
            cameraRig.ScriptedShot = true;
            root = hud.uiDocument.rootVisualElement;
            Require(root != null && root.panel != null, "No live UI panel");
            normalDisplay = root.style.display;
            stepLabel = root.Q<Label>("lbl-step-code");
            channels = AudioSettings.speakerMode == AudioSpeakerMode.Mono ? 1 : 2;
            if (!sound || !FindAnyObjectByType<AudioListener>() || AudioSettings.outputSampleRate <= 0)
                errors.Add("Missing procedural audio, listener or audio device");
            Select(1);
            while (Now - begin < 2.25 || scans < 45) yield return null;
            Require(Step == 0 && S.Home_Ready && S.DI_LimitL && S.DI_CarPresent && S.Safety_OK &&
                S.DI_AutoMode && !S.Auto_Run && !S.Homing_Active, "Expected initial S0 ready");
            Shot("S0");
            Hide(true);
            yield return null;
            Shot("S0");
            Select(5);
            yield return null;
            Shot("Cabinet");
            Hide(false);
            yield return null;
            Shot("Cabinet");

            if (preview)
            {
                phase = "preview";
                for (int i = 1; i <= 10; ++i)
                {
                    Select(View[i]);
                    plc.JumpToStepForPreview((WashStep)i, 0.55f);
                    double warm = Now + 0.30;
                    do { yield return null; } while (Now < warm);
                    Require(Step == i, "Preview changed step unexpectedly");
                    Shot("Preview_S" + i);
                    Hide(true);
                    yield return null;
                    Shot("Preview_S" + i);
                    Hide(false);
                }
                yield break;
            }

            phase = "cycle";
            int cars = S.TotalWashedCars;
            plc.SetSimSpeed(3f);
            history.Add(0);
            Record("SB1");
            plc.PressStartSB1();
            Require(S.Auto_Run && Step == 1, "SB1 did not start S1");
            double startTime = prevTime = Now;
            int startFrame = Time.frameCount;
            int next = 1;
            bool pendingClean = false;
            double muteTime = 0;
            long audioAtMute = 0;
            bool[] done = new bool[11];
            var details = new HashSet<string>();
            bool detailActive = false;
            while (true)
            {
                yield return null;
                int i = Step;
                Require(S.Safety_OK && !S.Fault_Latch && S.TimeScale == 3f, "Unexpected fault or speed change");
                if (i != history[history.Count - 1])
                {
                    history.Add(i);
                    Record("step");
                    Require(next < Sequence.Length && i == Sequence[next], "Wrong sequence at index " + next);
                    ++next;
                    if (i == 0) break;
                    if (i != 12) Select(i == 10 && S.DryCycleCount == 1 ? 1 : View[i]);
                }
                Require(S.Auto_Run && S.TotalWashedCars == cars, "Cycle dropped or count changed early");
                if (i == 12)
                {
                    Require(S.DryCycleCount == 2 && S.DI_LimitL, "S12 without two dry passes at SQ1");
                    Shot("S12");
                    continue;
                }

                // Compare actual master output while S2 continues to request water and brushes.
                if (i == 1 && S.StepTimerSec > 0.5f) before = Mathf.Max(before, level);
                if (i == 2 && muteTime == 0 && S.StepTimerSec > 0.45f)
                {
                    muteTime = Now;
                    audioAtMute = sound ? sound.RenderedFrames : 0;
                    CarWashProcessAudio.SetMuted(true);
                    Record("mute_on");
                }
                if (muteTime > 0 && CarWashProcessAudio.IsMuted && Now - muteTime >= 0.30)
                {
                    Require(i == 2 && S.DO_WaterPump && S.DO_BrushRun, "Mute check lost live process");
                    muted = Mathf.Max(muted, level);
                    quietBlocks++;
                    if (Now - muteTime >= 0.70 && quietBlocks >= 3)
                    {
                        mutedFrames = sound ? sound.RenderedFrames - audioAtMute : 0;
                        Record("mute_end");
                        CarWashProcessAudio.SetMuted(false);
                    }
                }
                if (i == 3 && S.StepTimerSec > 0.5f) after = Mathf.Max(after, level);

                if (detailActive)
                {
                    detailActive=false;
                    Shot("Detail_S"+i);
                    Hide(false);
                    Select(View[i]);
                }
                else if (!pendingClean && ((i == 1 && S.GantryNorm > .685f && S.GantryNorm < .79f) ||
                         (i == 3 && S.GantryNorm > .69f && S.GantryNorm < .765f) ||
                         (i == 6 && S.ScrubDwellCount == 0 && S.StepTimerSec >= 1.5f) ||
                         (i == 9 && S.GantryNorm > .38f && S.GantryNorm < .46f)) &&
                         details.Add("Detail_S"+i))
                {
                    if (i == 6) Select(3);
                    Hide(true);
                    detailActive=true;
                }
                else if (pendingClean)
                {
                    Require(done[i], "Step changed between UI and clean frame");
                    Shot("S" + i);
                    Hide(false);
                    pendingClean = false;
                }
                else if (!done[i] && AtCar(i))
                {
                    Require(cameraRig.ActivePresetIndex + 1 == View[i], "Wrong camera preset");
                    Shot("S" + i);
                    done[i] = pendingClean = true;
                    Hide(true);
                }
            }
            cycleWall = Now - startTime;
            cycleFrames = Time.frameCount - startFrame;
            cycleSim = S.CycleTimeSec;
            Require(next == Sequence.Length && !pendingClean && done.Skip(1).All(x => x), "Missing transition or image");
            Require(!S.Auto_Run && S.Home_Ready && S.DI_LimitL && S.TotalWashedCars == cars + 1 &&
                S.CarWetness == 0 && S.CarFoam == 0 && S.CarCleanliness == 1, "Incorrect cycle completion");
            // A HUD whose Update precedes the PLC may display S12 on the following frame.
            if (stepLabel != null && stepLabel.text == "S12") Shot("S12_HUD");
            yield return null;
            Shot("S0_Complete");
            if (before < 0.0001f || after < 0.0001f || quietBlocks < 3 || muted > 0.00001f ||
                mutedFrames <= 0 || CarWashProcessAudio.IsMuted)
                errors.Add("Listener PCM did not establish audible -> silent -> audible with a running mixer");
            foreach (var fault in new[] { FaultKind.EStop, FaultKind.TravelTimeout30s })
            {
                IEnumerator check = FaultTest(fault);
                while (check.MoveNext()) yield return null;
            }
            Require(S.TotalWashedCars == cars + 1, "Fault tests changed completed count");
        }

        IEnumerator FaultTest(FaultKind kind)
        {
            bool estop = kind == FaultKind.EStop;
            phase = estop ? "EStop" : "Watchdog";
            Select(1);
            plc.PressStartSB1();
            Require(S.Auto_Run && Step == 1, "Restart failed");
            while (S.GantryNorm < 0.45f)
            {
                yield return null;
                Require(S.Auto_Run && Step == 1, "Expected S1 approach");
            }
            Require(S.DO_MoveRight && S.DO_WaterPump && S.DO_BrushRun, "Fault test requires a live machine");
            Record("running");
            if (estop)
            {
                plc.TriggerEStopSB0(true);
                Require(!S.DI_EStop_NC && S.Fault_Latch && !S.Safety_OK && NoPower(S), "No immediate E-stop");
                Record("pressed");
            }
            else
            {
                Require(Mathf.Approximately(plc.watchdogTimeoutSeconds, 30f), "Unexpected watchdog setting");
                // The PLC's own injection preloads 26.5 s. Observe the countdown and the trip.
                plc.InjectFault(kind);
                float elapsed = S.CycleTimeSec;
                yield return null;
                Require(S.JamFaultInjected && S.DO_MoveRight && !S.Fault_Latch &&
                    S.WatchdogSec >= 26.5f && S.WatchdogSec < 27f, "Jam injection failed");
                Record("preload");
                bool sawJam = false;
                while (!S.Fault_Latch)
                {
                    Require(S.JamFaultInjected && S.Auto_Run && S.DO_MoveRight && S.WatchdogSec < 30f,
                        "Watchdog armed state inconsistent");
                    if (!sawJam && S.WatchdogSec > 28f && Mathf.Abs(S.GantryVelNorm) < 0.001f)
                    {
                        Shot("Watchdog_Jam");
                        sawJam = true;
                    }
                    yield return null;
                }
                float delay = S.CycleTimeSec - elapsed;
                Require(sawJam && delay >= 3.49f && delay < 3.66f, "Unexpected watchdog delay " + delay);
            }
            yield return null;
            Require(S.Fault_Latch && S.ActiveFault == kind && !S.Safety_OK && !S.Home_Ready &&
                S.DO_AlarmLamp && NoPower(S), "Fault did not latch safely");
            Shot(phase + "_Latched");
            if (estop)
            {
                plc.PressFaultAck();
                yield return null;
                Require(S.Fault_Latch && !S.DI_EStop_NC, "Acknowledged with E-stop still pressed");
                Record("ack_denied");
                plc.TriggerEStopSB0(false);
                yield return null;
                Require(S.DI_EStop_NC && S.Fault_Latch && !S.Safety_OK, "Release cleared the latch");
                Shot("EStop_Released");
            }
            plc.PressStartSB1();
            plc.PressHomeResetSB3();
            yield return null;
            Require(S.Fault_Latch && NoPower(S) && !S.Homing_Active && !S.Auto_Run, "Start/home bypassed latch");
            Record("latched_denied");
            plc.PressFaultAck();
            yield return null;
            Require(S.Safety_OK && !S.Fault_Latch && S.ActiveFault == FaultKind.None &&
                !S.JamFaultInjected && !S.Home_Ready && NoPower(S), "Ack did not leave unhomed S0");
            Record("ack");
            plc.PressStartSB1();
            yield return null;
            Require(Step == 0 && !S.Auto_Run && !S.Home_Ready && NoPower(S), "Restart bypassed home");
            Shot(phase + "_StartDenied");
            plc.PressHomeResetSB3();
            Require(S.Homing_Active, "SB3 failed");
            bool captured = false;
            do
            {
                yield return null;
                if (!captured && S.Homing_Active && S.DO_MoveLeft && S.GantryNorm < 0.35f)
                {
                    Shot(phase + "_Homing");
                    captured = true;
                }
            } while (S.Homing_Active);
            yield return null;
            Require(captured && S.Home_Ready && S.DI_LimitL && S.DO_HomeLamp && S.Safety_OK &&
                !S.Fault_Latch && !S.Auto_Run && NoPower(S), "Home did not finish safely");
            Shot(phase + "_Home");
        }

        // S7 returns to SQ1, with S8 dwells, despite its odd step number.
        static bool GoesToSQ2(int i) => i == 1 || i == 3 || i == 5 || i == 9;

        bool AtCar(int i)
        {
            var s = S;
            float pos = Mathf.InverseLerp(rig.gantryHomeX, rig.gantryRightLimitX, rig.gantryRoot.localPosition.x);
            float center = Mathf.InverseLerp(rig.gantryHomeX, rig.gantryRightLimitX, rig.carParkedX);
            if (i == 6 || i == 8)
                return s.ScrubDwellCount == (i == 6 ? 1 : 0) && s.StepTimerSec >= 1.6f &&
                       s.DO_BrushRun && !s.DO_VfdEnable && Mathf.Abs(pos - center) < 0.20f;
            if ((i == 5 || i == 7) && s.ScrubDwellCount != 1) return false;
            // Water/air headers lead the carriage by about half a metre along -X.
            float target = (i == 5 || i == 7) ? center - 0.03f : center - 0.075f;
            return Mathf.Abs(pos - target) < 0.08f && (GoesToSQ2(i) ?
                s.DO_MoveRight && pos >= target : s.DO_MoveLeft && pos <= target);
        }

        static bool NoMedia(CarWashSnapshot s) =>
            !(s.DO_WaterPump || s.DO_DetSpray || s.DO_BrushRun || s.DO_BlowerRun);
        static bool NoPower(CarWashSnapshot s) =>
            NoMedia(s) && !s.DO_VfdEnable && !s.DO_MoveLeft && !s.DO_MoveRight;

        void Inspect()
        {
            ++scans;
            var s = S;
            double now = Now;
            if (phase == "cycle" && Time.frameCount > lastPngFrame + 1 && now > prevTime)
                intervals.Add(now - prevTime);
            prevTime = now;
            Require(!(s.DO_MoveRight && s.DO_MoveLeft) &&
                    s.DO_VfdEnable == (s.DO_MoveRight || s.DO_MoveLeft) &&
                    !(s.DO_MoveLeft && s.DI_LimitL) && !(s.DO_MoveRight && s.DI_LimitR), "Drive interlock");
            Require(s.Safety_OK == (s.DI_EStop_NC && s.DI_Overload_NC && s.DI_VfdFault_NC && !s.Fault_Latch)
                && s.DO_AlarmLamp == !s.Safety_OK, "Safety chain");
            if (!s.Safety_OK)
                Require(NoPower(s) && !s.Auto_Run && !s.Homing_Active && !s.Home_Ready, "Unsafe fault outputs");
            if (s.Homing_Active)
                Require(NoMedia(s) && !s.Auto_Run && !s.DO_MoveRight && s.Safety_OK, "Homing interlock");
            if (!s.Homing_Active && !s.Auto_Run) Require(NoPower(s), "Unexpected standby output");
            // Step edges publish the new step with the outgoing scan's requests.
            if (s.Auto_Run && s.StepTimerSec > 0f && Step >= 1 && Step <= 10)
            {
                int i = Step;
                Require(s.DO_WaterPump == (i <= 2) && s.DO_DetSpray == (i == 3 || i == 4) &&
                    s.DO_BrushRun == (i <= 2 || i == 6 || i == 8) && s.DO_BlowerRun == (i >= 9),
                    "Media mismatch at S" + i);
                if (i == 6 || i == 8) Require(!s.DO_VfdEnable, "Drive active during brush dwell");
                else Require(GoesToSQ2(i) ? !s.DO_MoveLeft : !s.DO_MoveRight, "Wrong travel direction");
            }
            Require(Mathf.Abs(rig.gantryRoot.position.x-Mathf.Lerp(rig.gantryHomeX,rig.gantryRightLimitX,s.GantryNorm))<.001f,"Carriage lost PLC position");
            double energy = 0;
            for (int c = 0; c < channels; ++c)
            {
                AudioListener.GetOutputData(pcm, c);
                for (int j = 0; j < pcm.Length; ++j) energy += pcm[j] * pcm[j];
            }
            level = (float)Math.Sqrt(energy / (pcm.Length * channels));
            Require(!float.IsNaN(level) && !float.IsInfinity(level), "Non-finite PCM");
            peak = Mathf.Max(peak, level);
            if (now >= nextLog)
            {
                nextLog = now + 0.50;
                Record("sample");
            }
        }

        void Select(int key)
        {
            hud.SelectCameraPreset(key - 1);
            cameraRig.ApplyPreset(key - 1, true);
        }

        void Hide(bool hidden)
        {
            clean = hidden;
            cameraRig.PanelHidden=hidden;
            root.style.display = hidden ? new StyleEnum<DisplayStyle>(DisplayStyle.None) : normalDisplay;
        }

        void Shot(string tag)
        {
            if (clean)
            {
                Vector3 eye = cameraRig.transform.position;
                Vector3 focus = cameraRig.transform.forward;
                string log = FormattableString.Invariant($"{tag},{Time.frameCount},{eye.x:F3},{eye.y:F3},{eye.z:F3},{focus.x:F4},{focus.y:F4},{focus.z:F4}");
                File.AppendAllText(Path.Combine(output,"cameras.csv"),log+Environment.NewLine);
            }
            Require(clean == (root.resolvedStyle.display == DisplayStyle.None), "HUD visibility mismatch");
            string file = tag + "_K" + (cameraRig.ActivePresetIndex + 1) + (clean ? "_Clean.png" : "_UI.png");
            var texture = ScreenCapture.CaptureScreenshotAsTexture(1);
            try
            {
                Require(texture && texture.width == Screen.width && texture.height == Screen.height, "Capture failed");
                byte[] png = texture.EncodeToPNG();
                Require(png != null && png.Length > 100, "PNG encoding failed");
                using (var stream = new FileStream(Path.Combine(output, file), FileMode.CreateNew))
                    stream.Write(png, 0, png.Length);
                ++pngCount;
                lastPngFrame = Time.frameCount;
                Record(file);
            }
            finally { if (texture) Destroy(texture); }
        }

        static int B(bool value) => value ? 1 : 0;
        static string Csv(FormattableString fields) => FormattableString.Invariant(fields);
        void Record(string action)
        {
            var s = S;
            string code = stepLabel?.text?.Replace(",", " ").Replace("\n", " ") ?? "";
            trace.WriteLine(
                Csv($"{Now - begin:F3},{Time.frameCount},{phase},{action},{s.StepCode},{code},{cameraRig.ActivePresetIndex+1},{B(clean)},") +
                Csv($"{s.CycleTimeSec:F3},{s.StepTimerSec:F3},{s.GantryNorm:F4},{rig.gantryRoot.localPosition.x:F3},{s.GantryVelNorm:F3},{s.ScrubDwellCount},{s.DryCycleCount},{s.TotalWashedCars},") +
                Csv($"{s.WatchdogSec:F3},{B(s.JamFaultInjected)},{B(s.DI_EStop_NC)},{B(s.Safety_OK)},{B(s.Fault_Latch)},{s.ActiveFault},{B(s.Home_Ready)},{B(s.Homing_Active)},{B(s.Auto_Run)},") +
                Csv($"{B(s.DI_LimitL)},{B(s.DI_LimitR)},{B(s.DO_VfdEnable)},{B(s.DO_MoveRight)},{B(s.DO_MoveLeft)},{B(s.DO_BrushRun)},{B(s.DO_BlowerRun)},{B(s.DO_WaterPump)},{B(s.DO_DetSpray)},") +
                Csv($"{B(CarWashProcessAudio.IsMuted)},{(sound ? (int)sound.RequestedLayers : -1)},{level:F7},{(sound ? sound.OutputRms : -1):F7}"));
        }

        void End(string reason, bool quit = true)
        {
            if (finished) return;
            finished = true;
            Application.logMessageReceived -= OnLog;
            if (reason != null) errors.Add(reason);
            try
            {
                if (clean && root != null) Hide(false);
                if (CarWashProcessAudio.IsMuted) CarWashProcessAudio.SetMuted(false);
                if (trace != null && plc && cameraRig && rig && rig.gantryRoot) Record("end");
                trace?.Dispose();
                intervals.Sort();
                double steady = intervals.Count > 0 ? intervals.Count / intervals.Sum() : 0;
                double p95 = intervals.Count > 0 ? 1000 * intervals[(int)((intervals.Count - 1) * .95)] : 0;
                using (var writer = new StreamWriter(new FileStream(Path.Combine(output, "result.txt"),
                           FileMode.CreateNew), new UTF8Encoding(false)))
                {
                    writer.WriteLine((errors.Count == 0 ? "PASS" : "FAIL") +
                        (preview ? " PREVIEW ONLY (jumped)" : " FULL (SB1 3x)"));
                    writer.WriteLine($"Unity {Application.unityVersion} | {Screen.width}x{Screen.height} | {SystemInfo.graphicsDeviceName}");
                    writer.WriteLine(string.Format(Inv, "Wall {0:F2}s | observed frames {1} | PNG {2}", Now - begin, scans, pngCount));
                    if (!preview)
                    {
                        writer.WriteLine("Steps " + string.Join(" ", history));
                        writer.WriteLine(string.Format(Inv, "Cycle {0:F2}s simulated / {1:F2}s wall | FPS incl. captures {2:F1} | FPS excl. readbacks {3:F1} | p95 {4:F2}ms",
                            cycleSim, cycleWall, cycleFrames / Math.Max(0.001, cycleWall), steady, p95));
                        writer.WriteLine(string.Format(Inv, "Listener RMS max before/muted/after {0:F7} / {1:F7} / {2:F7} | muted blocks {3} | source frames during mute {4} | max RMS {5:F7}",
                            before, muted, after, quietBlocks, mutedFrames, peak));
                        if (reason == null) writer.WriteLine("E-stop, release, ack, restart lockout, jam watchdog and both returns to SQ1 completed.");
                    }
                    foreach (var error in errors) writer.WriteLine(error);
                }
            }
            catch (Exception e) { errors.Add(e.Message); Debug.LogException(e); }
            finally { if (quit) Application.Quit(errors.Count == 0 ? 0 : 1); }
        }
#endif
    }
}
