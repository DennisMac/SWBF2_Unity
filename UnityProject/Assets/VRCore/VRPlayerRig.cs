using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace SWBF2VR.Core
{
    /// <summary>
    /// VR-first player rig with roomscale CharacterController wall collision, OpenXR smooth locomotion
    /// + snap turn, stuck-recovery respawn (R key), and automatic desktop WASD + mouse fallback.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class VRPlayerRig : MonoBehaviour
    {
        [Header("References")]
        public Transform CameraOffset;
        public Camera PlayerCamera;
        public Transform LeftHand;
        public Transform RightHand;

        [Header("Locomotion")]
        public float MoveSpeed = 6.5f;
        public float SprintMultiplier = 1.8f;
        public bool UseSmoothTurn = false;
        public float SnapTurnAngle = 30f;
        public float SmoothTurnSpeed = 95f;
        public float Gravity = -18f;
        public float DesktopEyeHeight = 1.68f;
        public float MouseSensitivity = 0.2f;

        [Header("Collider Tuning")]
        public float PlayerRadius = 0.28f;
        public float MinPlayerHeight = 0.95f;
        public float MaxPlayerHeight = 2.10f;

        [Header("VR Hand Alignment")]
        [Tooltip("Pitches OpenXR grip pose down so blasters and laser pointers aim naturally forward.")]
        public float HandPitchOffset = 90f;

        private CharacterController _cc;
        private float _verticalVelocity;
        private bool _snapTurnReady = true;
        private float _desktopPitch;
        private float _desktopYaw;
        private Vector3 _lastSpawnPosition;
        private Quaternion _lastSpawnRotation = Quaternion.identity;

        private void Awake()
        {
            _cc = GetComponent<CharacterController>();
            _cc.radius = PlayerRadius;
            _cc.height = 1.75f;
            _cc.center = new Vector3(0f, 0.875f, 0f);
            _cc.skinWidth = 0.05f;
            _cc.stepOffset = 0.30f;
            _cc.slopeLimit = 48f;
            _cc.minMoveDistance = 0f;
        }

        private void Start()
        {
            if (PlayerCamera == null)
            {
                PlayerCamera = GetComponentInChildren<Camera>();
            }
            if (!IsXrActive() && CameraOffset != null)
            {
                CameraOffset.localPosition = new Vector3(0f, DesktopEyeHeight, 0f);
            }
            _desktopYaw = transform.eulerAngles.y;
        }

        public void TeleportTo(Vector3 worldPosition, Quaternion worldRotation)
        {
            _lastSpawnPosition = worldPosition;
            _lastSpawnRotation = worldRotation;

            if (_cc != null) _cc.enabled = false;
            transform.position = worldPosition;
            Vector3 flatEuler = new Vector3(0f, worldRotation.eulerAngles.y, 0f);
            transform.rotation = Quaternion.Euler(flatEuler);

            // Recenter CameraOffset so the user's current physical playspace offset lands exactly on spawnPosition.
            if (IsXrActive() && CameraOffset != null && PlayerCamera != null)
            {
                Vector3 headLocal = PlayerCamera.transform.localPosition;
                CameraOffset.localPosition = new Vector3(-headLocal.x, 0f, -headLocal.z);
            }

            _desktopYaw = flatEuler.y;
            _desktopPitch = 0f;
            _verticalVelocity = 0f;
            if (_cc != null) _cc.enabled = true;
        }

        public void ResetToSpawn()
        {
            TeleportTo(_lastSpawnPosition, _lastSpawnRotation);
        }

        private void Update()
        {
            // Quick respawn recovery key during testing (Backspace so R is free for weapon reload)
            if (Keyboard.current != null && Keyboard.current.backspaceKey.wasPressedThisFrame)
            {
                ResetToSpawn();
                return;
            }

            bool xrActive = IsXrActive();
            Vector2 moveInput = Vector2.zero;
            bool sprinting = false;

            if (xrActive)
            {
                SyncRoomscaleCollider();
                UpdateXrHands();
                ReadXrLocomotion(out moveInput, out float turnX, out sprinting);
                HandleSnapTurn(turnX);
            }
            else
            {
                ReadDesktopFallback(out moveInput, out sprinting);
            }

            Transform head = PlayerCamera != null ? PlayerCamera.transform : transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;

            float speed = MoveSpeed * (sprinting ? SprintMultiplier : 1f);
            Vector3 horizontalMove = (forward * moveInput.y + right * moveInput.x) * speed;

            if (_cc.isGrounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = -2f;
            }
            else
            {
                _verticalVelocity += Gravity * Time.deltaTime;
            }

            Vector3 velocity = horizontalMove + Vector3.up * _verticalVelocity;
            _cc.Move(velocity * Time.deltaTime);

            // Fall-out-of-world safety net (e.g., jumping off a Kamino platform or Bespin walkway)
            if (transform.position.y < _lastSpawnPosition.y - 45f)
            {
                Debug.Log("[SWBF2VR] Player fell below play area; returning to spawn.");
                ResetToSpawn();
            }
        }

        /// <summary>
        /// Keeps the CharacterController capsule aligned with the player's physical HMD position so
        /// roomscale walking/leaning collides against walls instead of passing through them.
        /// </summary>
        private void SyncRoomscaleCollider()
        {
            if (PlayerCamera == null || CameraOffset == null) return;

            // Match capsule height to actual standing/crouching head height
            float headHeight = Mathf.Clamp(PlayerCamera.transform.position.y - transform.position.y + 0.12f, MinPlayerHeight, MaxPlayerHeight);
            _cc.height = headHeight;
            _cc.center = new Vector3(0f, headHeight * 0.5f, 0f);

            // Compute physical XZ displacement of head relative to capsule center
            Vector3 headDeltaXZ = PlayerCamera.transform.position - transform.position;
            headDeltaXZ.y = 0f;

            if (headDeltaXZ.sqrMagnitude > 1e-6f)
            {
                // Shift CameraOffset back so open-air _cc.Move produces zero visual drift,
                // while wall collisions stop the player cleanly at the wall surface.
                CameraOffset.position -= headDeltaXZ;
                _cc.Move(headDeltaXZ);
            }
        }

        private void HandleSnapTurn(float turnX)
        {
            if (UseSmoothTurn)
            {
                if (Mathf.Abs(turnX) > 0.15f)
                {
                    Vector3 pivot = PlayerCamera != null ? PlayerCamera.transform.position : transform.position;
                    pivot.y = transform.position.y;
                    transform.RotateAround(pivot, Vector3.up, turnX * SmoothTurnSpeed * Time.deltaTime);
                }
                return;
            }

            if (Mathf.Abs(turnX) > 0.65f)
            {
                if (_snapTurnReady)
                {
                    float dir = Mathf.Sign(turnX);
                    Vector3 pivot = PlayerCamera != null ? PlayerCamera.transform.position : transform.position;
                    pivot.y = transform.position.y;
                    transform.RotateAround(pivot, Vector3.up, dir * SnapTurnAngle);
                    _snapTurnReady = false;
                }
            }
            else if (Mathf.Abs(turnX) < 0.25f)
            {
                _snapTurnReady = true;
            }
        }

        private void UpdateXrHands()
        {
            Quaternion pitchOffset = Quaternion.Euler(HandPitchOffset, 0f, 0f);

            if (LeftHand != null)
            {
                var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out Vector3 lPos))
                    LeftHand.localPosition = lPos;
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out Quaternion lRot))
                    LeftHand.localRotation = lRot * pitchOffset;
            }

            if (RightHand != null)
            {
                var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out Vector3 rPos))
                    RightHand.localPosition = rPos;
                if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out Quaternion rRot))
                    RightHand.localRotation = rRot * pitchOffset;
            }
        }

        private static void ReadXrLocomotion(out Vector2 move, out float turnX, out bool sprinting)
        {
            move = Vector2.zero;
            turnX = 0f;
            sprinting = false;

            var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (left.isValid)
            {
                left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out move);
                left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out sprinting);
            }

            var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (right.isValid && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 rightStick))
            {
                turnX = rightStick.x;
            }
        }

        private void ReadDesktopFallback(out Vector2 move, out bool sprinting)
        {
            move = Vector2.zero;
            sprinting = false;

            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed) move.x -= 1f;
                sprinting = kb.leftShiftKey.isPressed;
                if (move.sqrMagnitude > 1f) move.Normalize();
            }

            Mouse mouse = Mouse.current;
            if (mouse != null && mouse.rightButton.isPressed && PlayerCamera != null)
            {
                Vector2 delta = mouse.delta.ReadValue();
                _desktopYaw += delta.x * MouseSensitivity;
                _desktopPitch = Mathf.Clamp(_desktopPitch - delta.y * MouseSensitivity, -85f, 85f);
                transform.rotation = Quaternion.Euler(0f, _desktopYaw, 0f);
                PlayerCamera.transform.localRotation = Quaternion.Euler(_desktopPitch, 0f, 0f);
            }
        }

        private static bool IsXrActive()
        {
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            for (int i = 0; i < displays.Count; i++)
            {
                if (displays[i].running) return true;
            }
            return false;
        }
    }
}
