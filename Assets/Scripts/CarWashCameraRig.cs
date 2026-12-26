using UnityEngine;
using UnityEngine.UIElements;

namespace CarWashTwin
{
    /// <summary>
    /// Smooth damped industrial camera controller supporting 5 defense presentation presets
    /// plus mouse drag orbit, wheel zoom, and gantry tracking without fighting UI Toolkit clicks.
    /// </summary>
    public class CarWashCameraRig : MonoBehaviour
    {
        public CarWashVisualRig visualRig;
        public UIDocument hudDocument;

        public int ActivePresetIndex { get; private set; } = 0;

        // Orbit state in spherical coordinates around _target
        private Vector3 _target = new Vector3(0.50f, 1.48f, -0.20f);
        private Vector3 _desiredTarget = new Vector3(0.50f, 1.48f, -0.20f);
        private float _yaw = 183f;   // Balanced wide 3/4 view: shows unobstructed PLC cabinet + gantry + brushes + sedan
        private float _pitch = 11.5f;
        private float _distance = 11.4f;

        private float _desiredYaw = 183f;
        private float _desiredPitch = 11.5f;
        private float _desiredDistance = 11.4f;
        private bool _followGantry = false;
        private bool _isDragging = false;

        Renderer ceiling;
        internal bool ScriptedShot { get; set; }
        public bool PanelHidden { get; set; }
        private void Start()
        {
            ceiling=GameObject.Find("Bay_Ceiling")?.GetComponent<Renderer>();
            ApplyPreset(0, immediate: true);
        }

        public void ApplyPreset(int index, bool immediate = false)
        {
            ActivePresetIndex = Mathf.Clamp(index, 0, 4);
            _followGantry = (ActivePresetIndex == 1);

            switch (ActivePresetIndex)
            {
                case 0:
                    _desiredTarget = new Vector3(.39f,1.21f,-.18f);
                    _desiredYaw = 172f; _desiredPitch=8.2f; _desiredDistance=11.88f;
                    break;
                case 1:
                    _desiredTarget = Follow();
                    _desiredYaw=118.5f;_desiredPitch=12.4f;_desiredDistance=6.65f;
                    break;
                case 2:
                    _desiredTarget = new Vector3(-.76f,1.01f,.03f);
                    _desiredYaw=229f;_desiredPitch=10.6f;_desiredDistance=5.92f;
                    break;
                case 3:
                    _desiredTarget = new Vector3(.07f,1.15f,-.075f);
                    _desiredYaw=176f;_desiredPitch=54f;_desiredDistance=12.10f;
                    break;
                case 4:
                    _desiredTarget = new Vector3(4.43f,1.01f,-.68f);
                    _desiredYaw=175f;_desiredPitch=5.35f;_desiredDistance=5.58f;
                    break;
            }
            if (immediate)
            {
                _target = _desiredTarget;
                _yaw = _desiredYaw;
                _pitch = _desiredPitch;
                _distance = _desiredDistance;
                ApplyTransform();
            }
        }

        Vector3 Follow()
        {
            float x=visualRig?visualRig.GetGantryWorldCenter().x:0f;
            return new Vector3(Mathf.Clamp(x-.27f,-2.55f,1.85f),1.32f,.02f);
        }
        private void LateUpdate()
        {
            // The unattended recorder owns the camera during explicit captures only.
            if (!ScriptedShot)
            {
                HandleKeyboardShortcuts();
                HandlePointerOrbit();
            }

            if (_followGantry && visualRig != null)
            {
                _desiredTarget = Follow();
            }

            float k = 1f - Mathf.Exp(-7.5f * Time.unscaledDeltaTime);
            _target = Vector3.Lerp(_target, _desiredTarget, k);
            _yaw = Mathf.LerpAngle(_yaw, _desiredYaw, k);
            _pitch = Mathf.Lerp(_pitch, _desiredPitch, k);
            _distance = Mathf.Lerp(_distance, _desiredDistance, k);

            ApplyTransform();
        }

        private void HandleKeyboardShortcuts()
        {
            if (Input.GetKeyDown(KeyCode.Alpha1)) ApplyPreset(0);
            else if (Input.GetKeyDown(KeyCode.Alpha2)) ApplyPreset(1);
            else if (Input.GetKeyDown(KeyCode.Alpha3)) ApplyPreset(2);
            else if (Input.GetKeyDown(KeyCode.Alpha4)) ApplyPreset(3);
            else if (Input.GetKeyDown(KeyCode.Alpha5)) ApplyPreset(4);
            else if (Input.GetKeyDown(KeyCode.R)) ApplyPreset(ActivePresetIndex);
        }

        private void HandlePointerOrbit()
        {
            bool overUi = IsPointerOverInteractiveUI();

            if ((Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)) && !overUi)
            {
                _isDragging = true;
            }
            if (!Input.GetMouseButton(0) && !Input.GetMouseButton(1))
            {
                _isDragging = false;
            }

            if (_isDragging)
            {
                float dx = Input.GetAxis("Mouse X");
                float dy = Input.GetAxis("Mouse Y");
                _desiredYaw += dx * 4.2f;
                _desiredPitch = Mathf.Clamp(_desiredPitch - dy * 3.0f, 3f, 75f);
            }

            if (!overUi)
            {
                float scroll = Input.GetAxis("Mouse ScrollWheel");
                if (Mathf.Abs(scroll) > 0.0001f)
                {
                    _desiredDistance = Mathf.Clamp(_desiredDistance - scroll * 4.8f, 2.6f, 14f);
                }
            }
        }

        private bool IsPointerOverInteractiveUI()
        {
            if (hudDocument == null || hudDocument.rootVisualElement == null || hudDocument.rootVisualElement.panel == null)
                return false;

            Vector2 screenPos = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            Vector2 panelPos = RuntimePanelUtils.ScreenToPanel(hudDocument.rootVisualElement.panel, screenPos);
            VisualElement picked = hudDocument.rootVisualElement.panel.Pick(panelPos);
            return picked != null && picked.pickingMode != PickingMode.Ignore;
        }

        private void ApplyTransform()
        {
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 offset = rot * new Vector3(0f, 0f, -_distance);
            Vector3 focus=_target;
            if(PanelHidden) focus.y+=ActivePresetIndex==0?.35f:(ActivePresetIndex==3?.15f:.16f);
            Vector3 camPos=focus+offset;
            // Clamp camera inside workshop envelope so user never clips behind rear wall or below floor
            camPos.y = Mathf.Max(0.45f, camPos.y);
            camPos.z = Mathf.Max(-2.75f, camPos.z);
            camPos.x=Mathf.Clamp(camPos.x,-5.68f,5.72f);
            if(ceiling)ceiling.enabled=camPos.y<3.93f;
            transform.position = camPos;
            transform.LookAt(focus, Vector3.up);
        }
    }
}
