using System;
using UnityEngine;
using UnityEngine.XR;

namespace KuruPlayer
{
    public struct HandState
    {
        public bool valid;
        public bool tracked;
        public bool trigger;
        public bool grip;
        public bool primary;
        public bool secondary;
        public bool axisClick;
        public Vector2 axis;
        /// <summary>Aim-pose position (where the beam starts): the pointer tip.</summary>
        public Vector3 position;
        /// <summary>Normalised aim direction (the pointing ray).</summary>
        public Vector3 aim;
        /// <summary>Grip-pose position: centre of the controller handle / palm.</summary>
        public Vector3 gripPosition;
        /// <summary>Grip-pose rotation (handle orientation).</summary>
        public Quaternion gripRotation;
        /// <summary>Aim-pose rotation: +Z is the pointing ray, +Y is the controller up.</summary>
        public Quaternion aimRotation;
        /// <summary>Analog trigger 0..1 (fallback: 0/1 from the trigger button).</summary>
        public float triggerValue;
        /// <summary>Analog grip 0..1 (fallback: 0/1 from the grip button).</summary>
        public float gripValue;
    }

    /// <summary>
    /// Thin wrapper over UnityEngine.XR.InputDevices for the two Touch
    /// controllers. Everything is returned in world space of the supplied rig
    /// root, so callers never deal with tracking-space offsets.
    ///
    /// UnityEngine.XR only exposes the grip pose, whose forward axis runs
    /// along the handle (so a beam built from it points up out of the
    /// controller instead of forward). The real pointing ray is the runtime's
    /// "aim" pose, which OVRPlugin exposes directly; the grip pose is kept as
    /// a fallback for the editor and for runtimes that do not report it.
    /// </summary>
    public static class XrHandInput
    {
        private static readonly bool[] Calibrated = new bool[2];
        private static readonly float[] AimSign = { -1f, -1f };
        private static bool _aimUnavailable;

        public static HandState Read(XRNode node, Transform space, Vector3 headPosition)
        {
            var state = default(HandState);

            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid)
                return state;

            state.valid = true;

            if (!device.TryGetFeatureValue(CommonUsages.devicePosition, out var position) ||
                !device.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation))
            {
                return state;
            }

            state.tracked = true;

            if (space != null)
            {
                position = space.TransformPoint(position);
                rotation = space.rotation * rotation;
            }

            state.position = position;
            state.gripPosition = position;
            state.gripRotation = rotation;
            state.aimRotation = rotation;

            device.TryGetFeatureValue(CommonUsages.triggerButton, out state.trigger);
            device.TryGetFeatureValue(CommonUsages.gripButton, out state.grip);
            device.TryGetFeatureValue(CommonUsages.primaryButton, out state.primary);
            device.TryGetFeatureValue(CommonUsages.secondaryButton, out state.secondary);
            device.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out state.axisClick);
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out state.axis);

            if (!device.TryGetFeatureValue(CommonUsages.trigger, out state.triggerValue))
                state.triggerValue = state.trigger ? 1f : 0f;
            if (!device.TryGetFeatureValue(CommonUsages.grip, out state.gripValue))
                state.gripValue = state.grip ? 1f : 0f;

            if (TryReadAimPose(node, space, out var aimPosition, out var aimRotation))
            {
                // Beam starts at the tip and follows the trigger ray, exactly
                // where the system draws its own pointer. The grip pose stays
                // in gripPosition/gripRotation for the hand visuals.
                state.position = aimPosition;
                state.aimRotation = aimRotation;
                state.aim = aimRotation * Vector3.forward;
                return state;
            }

            var index = node == XRNode.LeftHand ? 0 : 1;
            var forward = rotation * Vector3.forward;

            if (!Calibrated[index])
            {
                Calibrated[index] = true;

                var away = position - headPosition;
                away.y = 0f;

                var reference = away.sqrMagnitude > 0.001f ? away.normalized : forward;
                AimSign[index] = Vector3.Dot(forward, reference) >= 0f ? 1f : -1f;

                Debug.Log($"[KuruPlayer] {node} pointing axis calibrated: {(AimSign[index] > 0f ? "+Z" : "-Z")}");
            }

            state.aim = forward * AimSign[index];
            state.aimRotation = Quaternion.LookRotation(state.aim, rotation * Vector3.up);
            return state;
        }

        /// <summary>
        /// Runtime aim pose (the ray the system draws). OVRPlugin reports it in
        /// its own right-handed tracking space, so position and orientation are
        /// converted to Unity's left-handed space before the rig transform.
        /// </summary>
        private static bool TryReadAimPose(XRNode node, Transform space, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_aimUnavailable)
                return false;

            try
            {
                var ovrNode = node == XRNode.LeftHand ? OVRPlugin.Node.HandLeft : OVRPlugin.Node.HandRight;
                var pose = OVRPlugin.GetNodePose(ovrNode, OVRPlugin.Step.Render);

                // An untracked node comes back as an identity pose; the grip
                // pose below is a better answer than a beam from the floor.
                if (pose.Position.x == 0f && pose.Position.y == 0f && pose.Position.z == 0f)
                    return false;

                position = new Vector3(pose.Position.x, pose.Position.y, -pose.Position.z);
                rotation = new Quaternion(-pose.Orientation.x, -pose.Orientation.y,
                    pose.Orientation.z, pose.Orientation.w);

                if (space != null)
                {
                    position = space.TransformPoint(position);
                    rotation = space.rotation * rotation;
                }

                return true;
            }
            catch (Exception ex)
            {
                _aimUnavailable = true;
                Debug.LogWarning($"[KuruPlayer] OVRPlugin aim pose unavailable, using grip: {ex.Message}");
            }
#endif

            return false;
        }

        public static void ResetCalibration()
        {
            for (var i = 0; i < Calibrated.Length; i++)
            {
                Calibrated[i] = false;
                AimSign[i] = -1f;
            }
        }

        /// <summary>Yaw/pitch of a world direction, in degrees, yaw 0 = +Z.</summary>
        public static Vector2 YawPitch(Vector3 direction)
        {
            if (direction.sqrMagnitude < 0.000001f)
                return Vector2.zero;

            direction.Normalize();

            var yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            var pitch = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
            return new Vector2(yaw, pitch);
        }
    }
}
