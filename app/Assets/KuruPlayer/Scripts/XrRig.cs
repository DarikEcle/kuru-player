using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace KuruPlayer
{
    /// <summary>
    /// Minimal OpenXR head rig. Uses Unity's XR input devices directly so the
    /// project does not depend on a specific interaction toolkit version.
    /// </summary>
    public sealed class XrRig : MonoBehaviour
    {
        private Transform _head;
        private InputDevice _headDevice;
        private bool _hasDevice;
        private bool _originSet;
        private float _originRetry;

        private Vector3 _editorEuler;
        private Vector3 _editorOffset;

        public Transform Head => _head;

        public void Initialize(Transform head)
        {
            _head = head;

            if (_head == null)
                return;

            TrySetFloorOrigin();
        }

        /// <summary>
        /// XR subsystems may not exist during Awake, so retry until the
        /// runtime accepts the floor origin.
        /// </summary>
        private void TrySetFloorOrigin()
        {
            if (_originSet)
                return;

            if (_originRetry > 0f)
            {
                _originRetry -= Time.unscaledDeltaTime;
                return;
            }

            _originRetry = 1f;

            var subsystems = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(subsystems);

            foreach (var subsystem in subsystems)
            {
                if (subsystem == null)
                    continue;

                if (subsystem.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor))
                    _originSet = true;
            }
        }

        private void Update()
        {
            if (_head == null)
                return;

            if (!_hasDevice)
            {
                _headDevice = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                _hasDevice = _headDevice.isValid;
            }

            if (_hasDevice)
            {
                // The pose is applied in LateUpdate, after every gameplay
                // script has moved objects; writing it here as well made the
                // camera fight the runtime on 3D-heavy frames and showed up
                // as micro-jitter of world-locked UI.
                return;
            }

            TrySetFloorOrigin();

#if UNITY_EDITOR
            EditorLook();
#endif
        }

        /// <summary>
        /// Applies the freshest head pose at the end of the frame. Keeping the
        /// write out of Update means no script can move the camera between the
        /// pose sample and the render, which is what produced the visible
        /// one-frame lag of the panel when depth rendering made frames longer.
        /// </summary>
        private void LateUpdate()
        {
            if (_head == null || !_hasDevice)
                return;

            if (_headDevice.TryGetFeatureValue(CommonUsages.centerEyePosition, out var position) &&
                _headDevice.TryGetFeatureValue(CommonUsages.centerEyeRotation, out var rotation))
            {
                _head.localPosition = position;
                _head.localRotation = rotation;
            }
        }

#if UNITY_EDITOR
        private void EditorLook()
        {
            if (Input.GetMouseButton(1))
            {
                _editorEuler.y += Input.GetAxis("Mouse X") * 3f;
                _editorEuler.x -= Input.GetAxis("Mouse Y") * 3f;
                _editorEuler.x = Mathf.Clamp(_editorEuler.x, -80f, 80f);
            }

            var speed = Input.GetKey(KeyCode.LeftShift) ? 5f : 2f;
            var move = new Vector3(Input.GetAxisRaw("Horizontal"), 0f, Input.GetAxisRaw("Vertical"));
            _editorOffset += _head.localRotation * (move * speed * Time.deltaTime);

            if (Input.GetKey(KeyCode.E))
                _editorOffset.y += speed * Time.deltaTime;
            if (Input.GetKey(KeyCode.Q))
                _editorOffset.y -= speed * Time.deltaTime;

            _head.localPosition = new Vector3(0f, 1.6f, 0f) + _editorOffset;
            _head.localRotation = Quaternion.Euler(_editorEuler);
        }
#endif
    }
}
