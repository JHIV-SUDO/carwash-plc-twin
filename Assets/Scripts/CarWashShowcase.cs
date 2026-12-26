using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using Synth = CarWashTwin.CarWashProcessAudio.Synth;

namespace CarWashTwin
{
    // Opt-in, standalone capture. Normal sessions never create this component.
    [DefaultExecutionOrder(100)]
    public sealed class CarWashShowcase : MonoBehaviour
    {
        private const int Fps = 30, Frames = 1218, PreRoll = 55, StartFrame = 36;
        private const int Rate = 48000, Channels = 2, Samples = Rate / Fps;
        private const int BytesPerFrame = Samples * Channels * sizeof(short);
        private static readonly int[] Sequence = { 0,1,2,3,4,5,6,5,6,5,7,8,7,8,7,9,10,9,10,12,0 };

        private string _directory;
        private CarWashPLCSimulator _plc;
        private CarWashCameraRig _camera;
        private CarWashHUDController _hud;
        private StreamWriter _trace;
        private BinaryWriter _wave;
        private readonly Synth _synth = new Synth(Rate);
        private readonly float[] _sound = new float[Samples * Channels];
        private readonly byte[] _pcm = new byte[BytesPerFrame];
        private int _width, _height, _frame, _phase, _firstTick;
        private bool _recording;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.FindIndex(args, a => string.Equals(a, "-washMovie", StringComparison.OrdinalIgnoreCase));
            if (i < 0) return;
            try
            {
                string path = i + 1 < args.Length ? args[i + 1] : "";
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                    throw new ArgumentException("-washMovie requires an existing, empty directory (absolute path).");
                path = Path.GetFullPath(path);
                if (Directory.GetFileSystemEntries(path).Length != 0)
                    throw new IOException("Movie directory is not empty: " + path);

                Application.runInBackground = true;
                Time.captureFramerate = Fps;
                var recorder = new GameObject("Car wash showcase").AddComponent<CarWashShowcase>();
                recorder._directory = path;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Application.Quit(1);
            }
        }
#endif

        private FileStream Create(string name) =>
            new FileStream(Path.Combine(_directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);

        private IEnumerator Start()
        {
            if (_directory == null) yield break;
            var end = new WaitForEndOfFrame();
            try
            {
                _plc = FindAnyObjectByType<CarWashPLCSimulator>();
                _camera = FindAnyObjectByType<CarWashCameraRig>();
                _hud = FindAnyObjectByType<CarWashHUDController>();
                if (!_plc || !_camera || !_hud || _hud.Root == null || _hud.plc != _plc || _hud.cameraRig != _camera)
                    throw new InvalidOperationException("The PLC, HUD and camera must be active and linked.");
                _camera.ScriptedShot = true;
                _plc.SetSimSpeed(3f);
                _hud.SetHudHidden(false);
                _trace = new StreamWriter(Create("trace.csv"), new UTF8Encoding(false));
                _trace.WriteLine("frame,step,gantry,cam,time_s,cycle_s,step_s,velocity,water,foamSpray,brush,blower,wetness,foam,cleanliness,dwell,dry,washed,sq1,sq2,rms,peak");
                _wave = new BinaryWriter(Create("process.wav"));
                WriteHeader(_wave);
            }
            catch (Exception ex) { Finish(ex); yield break; }

            for (int i = 0; i < PreRoll; ++i) yield return end;
            _width = Screen.width;
            _height = Screen.height;
            _firstTick = Time.frameCount + 1;
            _recording = true;
            while (_recording)
            {
                yield return end;
                if (!_recording) yield break;
                try
                {
                    Capture(_plc.Snapshot);
                    ++_frame;
                    // Issued after frame 35 so scan 36 starts in S1 without an extra clock tick.
                    if (_frame == StartFrame) _plc.PressStartSB1();
                    if (_frame == Frames) Finish(null);
                }
                catch (Exception ex) { Finish(ex); }
            }
        }

        private static int Shot(CarWashSnapshot s)
        {
            switch (s.Step)
            {
                case WashStep.S1_PreWashRight: return s.GantryNorm < 0.2f ? 0 : 1;
                case WashStep.S2_PreWashLeft: return 0;
                case WashStep.S3_DetergentRight: return 2;
                case WashStep.S4_DetergentLeft: return 3;
                case WashStep.S5_ScrubRightMove:
                case WashStep.S6_ScrubRightDwell: return s.ScrubDwellCount == 0 ? 2 : 1;
                case WashStep.S7_ScrubLeftMove:
                case WashStep.S8_ScrubLeftDwell: return s.ScrubDwellCount == 0 ? 1 : 2;
                case WashStep.S9_DryRight: return 1;
                case WashStep.S10_DryLeft: return s.DryCycleCount == 0 ? 4 : 0;
                default: return 0;
            }
        }

        private void LateUpdate()
        {
            if (!_recording) return;
            try
            {
                int next = Shot(_plc.Snapshot);
                if (_camera.ActivePresetIndex == next) return;
                _hud.SelectCameraPreset(next);
                _camera.ApplyPreset(next, true);
            }
            catch (Exception ex) { Finish(ex); }
        }

        private void Capture(CarWashSnapshot s)
        {
            if (Time.frameCount != _firstTick + _frame || Screen.width != _width || Screen.height != _height)
                throw new InvalidOperationException("Discontinuous rendering or resolution change.");
            if (!s.Safety_OK || s.Fault_Latch || (s.DO_MoveLeft && s.DO_MoveRight) ||
                !s.DI_AutoMode || !s.DI_CarPresent || s.TimeScale != 3f)
                throw new InvalidOperationException("PLC left the normal automatic cycle.");
            if ((int)s.Step != Sequence[_phase])
            {
                if (++_phase >= Sequence.Length || (int)s.Step != Sequence[_phase])
                    throw new InvalidOperationException("Unexpected step " + s.StepCode);
            }
            if ((_frame < StartFrame) != (_phase == 0) ||
                (_frame == Frames - 1 && (_phase != Sequence.Length - 1 || s.TotalWashedCars != 1 ||
                 s.Auto_Run || !s.DI_LimitL || !s.Home_Ready)))
                throw new InvalidOperationException("Incorrect standby, start or completion state.");

            Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
            try
            {
                if (!image || image.width != _width || image.height != _height)
                    throw new IOException("Invalid screen capture.");
                byte[] jpeg = image.EncodeToJPG(96);
                if (jpeg == null || jpeg.Length == 0) throw new IOException("JPEG encoding failed.");
                using (var output = Create($"frame_{_frame:D4}.jpg")) output.Write(jpeg, 0, jpeg.Length);
            }
            finally { if (image) Destroy(image); }

            _synth.Render(Synth.Encode(s), _sound, Channels);
            for (int i = 0; i < _sound.Length; ++i)
            {
                short q = (short)Math.Round(Math.Max(-1f, Math.Min(1f, _sound[i])) * 32767f);
                _pcm[2 * i] = unchecked((byte)q);
                _pcm[2 * i + 1] = unchecked((byte)(q >> 8));
            }
            _wave.Write(_pcm);
            _trace.WriteLine(FormattableString.Invariant($"{_frame},{s.StepCode},{s.GantryNorm:F6},{_camera.ActivePresetIndex},{_frame/(double)Fps:F6},{s.CycleTimeSec:F3},{s.StepTimerSec:F3},{s.GantryVelNorm:F6},{Bit(s.DO_WaterPump)},{Bit(s.DO_DetSpray)},{Bit(s.DO_BrushRun)},{Bit(s.DO_BlowerRun)},{s.CarWetness:F4},{s.CarFoam:F4},{s.CarCleanliness:F4},{s.ScrubDwellCount},{s.DryCycleCount},{s.TotalWashedCars},{Bit(s.DI_LimitL)},{Bit(s.DI_LimitR)},{_synth.Rms:F6},{_synth.Peak:F6}"));
            if (_frame % Fps == 0) _trace.Flush();
        }

        private static int Bit(bool value) => value ? 1 : 0;

        private static void WriteHeader(BinaryWriter wave)
        {
            const int dataSize = Frames * BytesPerFrame;
            wave.Write(Encoding.ASCII.GetBytes("RIFF"));
            wave.Write(36 + dataSize);
            wave.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            wave.Write(16);
            wave.Write((short)1);
            wave.Write((short)Channels);
            wave.Write(Rate);
            wave.Write(Rate * Channels * sizeof(short));
            wave.Write((short)(Channels * sizeof(short)));
            wave.Write((short)16);
            wave.Write(Encoding.ASCII.GetBytes("data"));
            wave.Write(dataSize);
        }

        private void Finish(Exception error)
        {
            _recording = false;
            try { _trace?.Dispose(); } catch (Exception ex) { error = error ?? ex; }
            try { _wave?.Dispose(); } catch (Exception ex) { error = error ?? ex; }
            try
            {
                using (var summary = new StreamWriter(Create("summary.txt"), new UTF8Encoding(false)))
                {
                    summary.WriteLine(error == null ? "status=OK" : "status=ERROR");
                    summary.WriteLine(FormattableString.Invariant($"frames={_frame}\nfps={Fps}\nsize={_width}x{_height}\nseconds={_frame/(double)Fps:F3}\nrate={Rate}\nchannels={Channels}\nsamplesPerChannel={_frame * Samples}"));
                    if (_plc) summary.WriteLine($"step={_plc.Snapshot.StepCode}\nwashed={_plc.Snapshot.TotalWashedCars}");
                    if (error != null) summary.WriteLine(error);
                }
            }
            catch (Exception ex) { error = error ?? ex; }
            if (error != null) Debug.LogException(error);
            else Debug.Log("WASH_MOVIE_OK " + _directory);
            Application.Quit(error == null ? 0 : 1);
        }
    }
}
