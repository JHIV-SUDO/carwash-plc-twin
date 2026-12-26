using System;
using System.Threading;
using UnityEngine;

namespace CarWashTwin
{
    [Flags]
    public enum AudioLayer
    {
        None = 0, Water = 1, Foam = 2, Brush = 4, Blower = 8, Rail = 16, Relay = 32, Alarm = 64
    }

    // Reads the post-interlock snapshot on the main thread. The mixer gets one atomic
    // control word per block and has no reference to the simulator or to Unity objects.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioSource))]
    public sealed class CarWashProcessAudio : MonoBehaviour
    {
        public static CarWashProcessAudio Instance { get; private set; }
        public static bool IsMuted { get; private set; }
        public static void ToggleMute() => SetMuted(!IsMuted);
        public static void SetMuted(bool muted)
        {
            IsMuted = muted;
            if (Instance != null) Instance.Publish();
        }

        public AudioLayer RequestedLayers => (AudioLayer)(_command & Synth.LoopMask);
        public AudioLayer ActiveLayers => (AudioLayer)_active;
        public float OutputRms => _rms;
        public float OutputPeak => _peak;
        public long RenderedFrames => Interlocked.Read(ref _frames);

        private CarWashPLCSimulator _plc;
        private AudioSource _source;
        private AudioClip _carrier;
        private volatile Synth _synth;
        private volatile int _command = Synth.Silent, _active;
        private volatile float _rms, _peak;
        private long _frames;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Instance = null; IsMuted = false; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (Instance != null) return;
            var plc = FindAnyObjectByType<CarWashPLCSimulator>();
            if (plc == null) return;
            var host = new GameObject("Wash process audio");
            host.SetActive(false);
            host.transform.SetParent(plc.transform, false);
            var audio = host.AddComponent<CarWashProcessAudio>();
            audio._plc = plc;
            host.SetActive(true);
        }

        private void OnEnable()
        {
            if (Instance != null && Instance != this) { enabled = false; return; }
            Instance = this;
            if (_plc == null) _plc = GetComponentInParent<CarWashPLCSimulator>();
            _source = GetComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.loop = true;
            _source.priority = 80;
            _source.dopplerLevel = 0f;
            Publish();
            AudioSettings.OnAudioConfigurationChanged += Configure;
            Configure(false);
        }

        private void Configure(bool deviceChanged)
        {
            int rate = AudioSettings.outputSampleRate;
            if (rate <= 0) return;
            _source.Stop();
            _synth = new Synth(rate);
            // This empty clip keeps a stereo voice scheduled. The filter replaces
            // every sample, so wrapping the clip never resets a phase or a filter.
            if (_carrier != null) Destroy(_carrier);
            _carrier = AudioClip.Create("Wash stereo clock", 2048, 2, rate, false);
            _source.clip = _carrier;
            _source.Play();
        }

        private void LateUpdate()
        {
            if (Input.GetKeyDown(KeyCode.M)) ToggleMute();
            Publish();
        }

        private void Publish()
        {
            _command = IsMuted || _plc == null || !_plc.isActiveAndEnabled
                ? Synth.Silent : Synth.Encode(_plc.Snapshot);
        }

        private void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= Configure;
            _command = Synth.Silent;
            if (_source != null) _source.Stop();
            _synth = null;
            _active = 0;
            _rms = _peak = 0;
            if (Instance == this) Instance = null;
        }

        private void OnDestroy()
        {
            if (_carrier != null) Destroy(_carrier);
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            var synth = _synth;
            if (synth == null || channels <= 0) { Array.Clear(data, 0, data.Length); return; }
            synth.Render(_command, data, channels);
            _active = synth.Active;
            _rms = synth.Rms;
            _peak = synth.Peak;
            Interlocked.Add(ref _frames, data.Length / channels);
        }

        // Continuous procedural synthesis. All storage, lookup tables and filter
        // coefficients are prepared before Play. No locks or allocations in Render.
        internal sealed class Synth
        {
            internal const int LoopMask = 31, Silent = 1 << 7;
            private const int Fault = 1 << 5, Home = 1 << 6;
            private const int Water = (int)AudioLayer.Water, Foam = (int)AudioLayer.Foam,
                Brush = (int)AudioLayer.Brush, Blower = (int)AudioLayer.Blower, Rail = (int)AudioLayer.Rail;
            internal float Rms, Peak;
            internal int Active;

            internal static int Encode(CarWashSnapshot s)
            {
                if (!s.Safety_OK || s.Fault_Latch) return Fault;
                int bits = s.Homing_Active ? Home :
                    (s.DO_WaterPump ? Water : 0) | (s.DO_DetSpray ? Foam : 0) |
                    (s.DO_BrushRun ? Brush : 0) | (s.DO_BlowerRun ? Blower : 0);
                int speed = (int)(255 * Math.Min(1f, Math.Abs(s.GantryVelNorm)) + 0.5f);
                if (s.DO_VfdEnable && (s.DO_MoveLeft ^ s.DO_MoveRight) && speed > 0)
                    bits |= Rail | (speed << 8);
                float distance = Math.Abs(s.GantryNorm - 0.52f);
                float contact = s.DI_CarPresent ? Math.Max(0f, Math.Min(1f, (0.40f - distance) * 12f)) : 0f;
                return bits | ((int)(contact * 255) << 16);
            }

            private readonly float _dt, _slow, _mid, _fast, _attack, _release, _fanAttack, _speedLag;
            private readonly float _splashDecay, _bubbleDecay;
            private readonly float[] _wave = new float[2049];
            private uint _seed = 0xae30d63bu;
            private int _last = Silent;
            private float _relay = 1, _alarm = 1;
            private float _water, _foam, _brush, _blower, _rail, _speed, _contact;
            private float _pumpPhase, _pulsePhase, _rollPhase, _slapPhase, _fanPhase, _bladePhase, _gearPhase;
            private float _spray, _burst, _bubblePhase, _bubbleHz;
            private float _rumble, _low, _body, _mist, _edge, _sideLo, _sideHi;
            private readonly float _rumbleCut, _mistCut, _sideCut;

            internal Synth(int rate)
            {
                _dt = 1f / rate;
                for (int i = 0; i < _wave.Length; i++)
                    _wave[i] = (float)Math.Sin(Math.PI * i / 1024.0);
                _rumbleCut = Cut(52);
                _slow = Cut(290);
                _mid = Cut(1150);
                _mistCut = Cut(3400);
                _fast = Cut(7900);
                _sideCut = Cut(5100);
                _attack = Approach(0.033f);
                _release = Approach(0.013f);
                _fanAttack = Approach(0.17f);
                _speedLag = Approach(0.021f);
                _splashDecay = 1 - Approach(0.012f);
                _bubbleDecay = 1 - Approach(0.0045f);
            }

            private float Cut(float hz) => 1f - (float)Math.Exp(-2 * Math.PI * hz * _dt);
            private float Approach(float seconds) => 1f - (float)Math.Exp(-_dt / seconds);
            private float Noise()
            {
                _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5;
                return (_seed >> 8) * (1f / 8388608f) - 1f;
            }

            private float Sin(float cycles)
            {
                float x = cycles * 2048f;
                int n = (int)x, i = n & 2047;
                return _wave[i] + (_wave[i + 1] - _wave[i]) * (x - n);
            }

            private float Tick(ref float phase, float hz)
            {
                phase += hz * _dt;
                if (phase >= 1) phase -= 1;
                return phase;
            }

            private void Fade(ref float gain, bool on, float rise)
            {
                gain += on ? (1 - gain) * rise : -gain * _release;
                if (!on && gain < 0.0005f) gain = 0;
            }

            internal void Render(int cmd, float[] pcm, int channels)
            {
                bool fault = (cmd & Fault) != 0;
                if ((cmd & (Silent | Fault | Home)) != 0)
                {
                    _water = _foam = _brush = _blower = _spray = _burst = 0;
                    if ((cmd & Home) == 0) _speed = _rail = 0;
                }
                if ((cmd & Silent) != 0) _alarm = _relay = 1;
                else if (fault)
                {
                    _relay = 1;
                    if ((_last & (Fault | Silent)) == 0) _alarm = 0;
                }
                else
                {
                    _alarm = 1;
                    if ((_last & Silent) == 0 && ((cmd ^ _last) & (LoopMask | Fault)) != 0 && _relay > 0.10f)
                        _relay = 0;
                }
                _last = cmd;
                Peak = Rms = 0;
                Active = 0;
                if ((cmd & LoopMask) == 0 && _water + _foam + _brush + _blower + _rail == 0
                    && _alarm >= 0.19f && _relay >= 0.066f)
                {
                    Array.Clear(pcm, 0, pcm.Length);
                    _relay = 1;
                    return;
                }

                float targetSpeed = ((cmd >> 8) & 255) * (1f / 255f);
                float targetContact = ((cmd >> 16) & 255) * (1f / 255f);
                double squares = 0;
                for (int i = 0; i < pcm.Length; i += channels)
                {
                    Fade(ref _water, (cmd & Water) != 0, _attack);
                    Fade(ref _foam, (cmd & Foam) != 0, _attack);
                    Fade(ref _brush, (cmd & Brush) != 0, _attack);
                    Fade(ref _blower, (cmd & Blower) != 0, _fanAttack);
                    Fade(ref _rail, (cmd & Rail) != 0, _speedLag);
                    _speed += (targetSpeed - _speed) * _speedLag;
                    _contact += (targetContact - _contact) * _attack;
                    if (_speed < 1e-8f) _speed = 0;
                    if (_contact < 1e-8f) _contact = 0;
                    float n = Noise(), s = Noise();
                    _rumble += _rumbleCut * (n - _rumble);
                    _low += _slow * (n - _low);
                    _body += _mid * (n - _body);
                    _mist += _mistCut * (n - _mist);
                    _edge += _fast * (n - _edge);
                    _sideLo += _mid * (s - _sideLo);
                    _sideHi += _sideCut * (s - _sideHi);
                    float air = _low - _rumble, grain = _body - _low, jet = _edge - _body;
                    float width = _sideHi - _sideLo;
                    float v = 0, side = 0;

                    if (_water > 0)
                    {
                        float p = Tick(ref _pumpPhase, 96.4f);
                        _spray *= _splashDecay;
                        if (Noise() > 1 - 108 * _dt) _spray = 0.58f + 0.4f * s;
                        float impact = _spray * (0.58f + 0.42f * _contact);
                        v += _water * ((0.145f + 0.110f * impact) * jet + (0.19f + 0.24f * impact) * grain
                            + 0.040f * Sin(p) + 0.021f * Sin(2 * p));
                        side += _water * (0.052f + 0.065f * impact) * width;
                    }
                    if (_foam > 0)
                    {
                        float p = Tick(ref _pulsePhase, 7.8f + 2.2f * air);
                        float pulse = 0.70f + 0.26f * Sin(p) + 0.08f * Sin(2 * p);
                        _burst *= _bubbleDecay;
                        if (Noise() > 1 - 205 * _dt * pulse)
                        {
                            _bubbleHz = 1250 + 640 * s;
                            _bubblePhase = 0;
                            _burst = 0.052f;
                        }
                        _bubbleHz = Math.Min(3400f, _bubbleHz + 65000 * _dt);
                        float bubble = Sin(Tick(ref _bubblePhase, _bubbleHz)) * _burst;
                        v += _foam * (pulse * (0.34f * (_mist - _low) + 0.06f * jet) + bubble);
                        side += _foam * (pulse * 0.085f * width - 0.32f * bubble);
                    }
                    if (_brush > 0)
                    {
                        float p = Tick(ref _rollPhase, 71f + 2f * air);
                        float q = Tick(ref _slapPhase, 6.35f + 1.4f * air);
                        float stroke = Math.Max(0, Sin(q) + 0.23f * Sin(3 * q + 0.18f));
                        float bristle = (0.23f + 0.77f * stroke * stroke) * (0.45f + 0.55f * _contact);
                        float drive = _brush * (1 - 0.42f * _water);
                        v += drive * (0.056f * Sin(p) + 0.037f * Sin(2 * p) + 0.016f * Sin(4 * p)
                            + (0.24f + 0.67f * bristle) * grain + 0.12f * bristle * jet);
                        side += drive * 0.19f * bristle * width;
                    }
                    if (_blower > 0)
                    {
                        float spin = 0.59f + 0.41f * _blower;
                        float p = Tick(ref _fanPhase, 149.2f * spin);
                        float q = Tick(ref _bladePhase, 152.7f * spin);
                        v += _blower * (0.99f * air + 0.29f * grain + 0.105f * (_mist - _body)
                            + 0.036f * Sin(p) + 0.022f * Sin(q) + 0.018f * Sin(2 * p));
                        side += _blower * (0.078f * width + 0.009f * Sin(q));
                    }
                    if (_rail > 0)
                    {
                        float p = Tick(ref _gearPhase, 39 + 65 * _speed);
                        v += _rail * _speed * (0.026f * Sin(p) + 0.031f * Sin(2 * p) + 0.010f * Sin(5 * p)
                            + 0.14f * grain + 0.12f * air);
                    }
                    if (_relay < 0.066f)
                    {
                        float a = Math.Max(0f, 1f - 48 * _relay);
                        float b = Math.Max(0f, 1f - 46 * Math.Abs(_relay - 0.039f));
                        v += Math.Min(1f, _relay * 1500) * (a * a + 0.52f * b * b)
                            * (0.46f * _mist + 0.075f * Sin(346 * _relay));
                    }
                    if (_alarm < 0.19f)
                    {
                        float a = Math.Min(Math.Min(1f, _alarm * 360), (0.19f - _alarm) * 13);
                        v += a * (0.077f * Sin(623 * _alarm) + 0.027f * Sin(1246 * _alarm)
                            + 0.39f * _mist * Math.Max(0, 1 - 28 * _alarm));
                    }
                    if (_relay < 1) _relay += _dt;
                    if (_alarm < 1) _alarm += _dt;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        float x = channels == 1 ? v : (ch == 0 ? v + side : (ch == 1 ? v - side : 0));
                        x = x / (1 + 0.46f * x * x);
                        pcm[i + ch] = x;
                        Peak = Math.Max(Peak, Math.Abs(x));
                        squares += x * x;
                    }
                }
                Rms = (float)Math.Sqrt(squares / pcm.Length);
                Active = (_water > 0 ? Water : 0) | (_foam > 0 ? Foam : 0) |
                    (_brush > 0 ? Brush : 0) | (_blower > 0 ? Blower : 0) | (_rail > 0 ? Rail : 0) |
                    (_relay < 0.066f ? (int)AudioLayer.Relay : 0) | (_alarm < 0.19f ? (int)AudioLayer.Alarm : 0);
            }
        }
    }
}
