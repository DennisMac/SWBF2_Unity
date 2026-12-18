using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using SWBF2VR.Vehicles;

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
        public bool FreezeMovement { get; set; }
        public bool DebugFlyMode { get; private set; }
        public bool IsInVehicle => ActiveVehicle != null;
        public VRVehicleController ActiveVehicle { get; private set; }
        private bool _vehicleAllowsPitch;

        [Header("Locomotion")]
        public float MoveSpeed = 6.5f;
        public float SprintMultiplier = 1.8f;
        public bool UseSmoothTurn = false;
        public float SnapTurnAngle = 30f;
        public float SmoothTurnSpeed = 95f;
        public float Gravity = -18f;
        public float JumpHeight = 1.4f;
        public float ForceJumpHeight = 3.6f;
        public float DesktopEyeHeight = 1.68f;
        public float MouseSensitivity = 0.2f;

        [Header("Collider Tuning")]
        public float PlayerRadius = 0.28f;
        public float MinPlayerHeight = 0.95f;
        public float MaxPlayerHeight = 2.10f;

        [Header("VR Hand & Height Alignment")]
        [Tooltip("Pitches OpenXR grip pose down so blasters and laser pointers aim naturally forward.")]
        public float HandPitchOffset = 90f;
        [Tooltip("Automatically lifts seated HMD eye height up to TargetStandingEyeHeight.")]
        public bool SeatedMode = true;
        public float TargetStandingEyeHeight = 1.65f;
        public float SeatedHeightOffset = 0.50f;

        private CharacterController _cc;
        private float _verticalVelocity;
        private bool _snapTurnReady = true;
        private bool _prevJumpPressed;
        private float _coyoteTimer;
        private bool _seatedCalibrated;
        private float _desktopPitch;
        private float _desktopYaw;
        private Vector3 _lastSpawnPosition;
        private Quaternion _lastSpawnRotation = Quaternion.identity;
        private int _postTeleportGraceFrames;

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
                if (SeatedMode && headLocal.y > 0.25f)
                {
                    SeatedHeightOffset = Mathf.Clamp(TargetStandingEyeHeight - headLocal.y, 0f, 0.95f);
                    _seatedCalibrated = true;
                }
                CameraOffset.localPosition = new Vector3(-headLocal.x, GetActiveHeightOffset(), -headLocal.z);
            }

            _desktopYaw = flatEuler.y;
            _desktopPitch = 0f;
            _verticalVelocity = 0f;
            _postTeleportGraceFrames = 3;
            if (_cc != null) _cc.enabled = !DebugFlyMode;
            Physics.SyncTransforms();
        }

        public void ToggleDebugFlyMode()
        {
            SetDebugFlyMode(!DebugFlyMode);
        }

        public void SetDebugFlyMode(bool enabled)
        {
            if (DebugFlyMode == enabled) return;

            if (enabled && IsInVehicle && ActiveVehicle != null)
            {
                ActiveVehicle.ExitVehicle(forceImmediate: true);
            }

            DebugFlyMode = enabled;
            _verticalVelocity = 0f;
            if (_cc != null) _cc.enabled = !enabled && !IsInVehicle;
            Debug.Log(enabled
                ? "[SWBF2VR] Debug fly ON. Move where you look. Passes through colliders. F9 toggles."
                : "[SWBF2VR] Debug fly OFF.");
        }

        public void SetSeatedMode(bool seated)
        {
            SeatedMode = seated;
            _seatedCalibrated = false;
            ApplyHeightOffset();
        }

        public void CalibrateSeatedHeight()
        {
            if (PlayerCamera != null && PlayerCamera.transform.localPosition.y > 0.25f)
            {
                SeatedHeightOffset = Mathf.Clamp(TargetStandingEyeHeight - PlayerCamera.transform.localPosition.y, 0f, 0.95f);
                _seatedCalibrated = true;
            }
            ApplyHeightOffset();
        }

        private float GetActiveHeightOffset()
        {
            return SeatedMode ? SeatedHeightOffset : 0f;
        }

        private void ApplyHeightOffset()
        {
            if (CameraOffset == null || !IsXrActive()) return;
            Vector3 lp = CameraOffset.localPosition;
            lp.y = GetActiveHeightOffset();
            CameraOffset.localPosition = lp;
        }

        public void ResetToSpawn()
        {
            if (IsInVehicle && ActiveVehicle != null)
            {
                ActiveVehicle.ExitVehicle(forceImmediate: true);
            }
            TeleportTo(_lastSpawnPosition, _lastSpawnRotation);
        }

        public void EnterVehicle(VRVehicleController vehicle, Transform seatAnchor, bool allowPitch)
        {
            if (DebugFlyMode) SetDebugFlyMode(false);
            ActiveVehicle = vehicle;
            _vehicleAllowsPitch = allowPitch;
            _verticalVelocity = 0f;
            if (_cc != null) _cc.enabled = false;
            SyncToVehicleSeat(seatAnchor);
        }

        public void SyncToVehicleSeat(Transform seatAnchor)
        {
            if (seatAnchor == null) return;
            Vector3 euler = seatAnchor.rotation.eulerAngles;
            float pitch = _vehicleAllowsPitch ? Mathf.DeltaAngle(0f, euler.x) * 0.45f : 0f;
            transform.rotation = Quaternion.Euler(pitch, euler.y, 0f);

            if (!IsXrActive() && PlayerCamera != null)
            {
                PlayerCamera.transform.localRotation = Quaternion.identity;
            }

            Vector3 eyeOffsetWorld = PlayerCamera != null
                ? (PlayerCamera.transform.position - transform.position)
                : new Vector3(0f, DesktopEyeHeight, 0f);
            transform.position = seatAnchor.position - eyeOffsetWorld;
        }

        public void ExitVehicle(Vector3 exitPosition, Quaternion exitRotation)
        {
            ActiveVehicle = null;
            _vehicleAllowsPitch = false;
            TeleportTo(exitPosition, exitRotation);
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
            if (IsInVehicle)
            {
                // Vehicle controller drives transform/cockpit sync; keep XR hands tracking for menu laser
                if (xrActive) UpdateXrHands();
                _verticalVelocity = 0f;
                return;
            }
            if (FreezeMovement)
            {
                // Freeze player in place (zero gravity) while VR Menu is open so menu buttons are always steady & clickable
                if (xrActive) UpdateXrHands();
                _verticalVelocity = 0f;
                return;
            }

            // Clamp dt so heavy startup / map-load frames never tunnel CharacterController through thin terrain
            float dt = Mathf.Min(Time.deltaTime, 0.04f);

            if (_postTeleportGraceFrames > 0)
            {
                _postTeleportGraceFrames--;
                if (xrActive) UpdateXrHands();
                _verticalVelocity = 0f;
                return;
            }

            if (DebugFlyMode)
            {
                UpdateDebugFly(xrActive, dt);
                return;
            }

            Vector2 moveInput = Vector2.zero;
            bool sprinting = false;
            bool jumpPressedNow = false;

            if (xrActive)
            {
                SyncRoomscaleCollider();
                UpdateXrHands();
                ReadXrLocomotion(out moveInput, out float turnX, out sprinting, out jumpPressedNow);
                HandleSnapTurn(turnX);
            }
            else
            {
                ReadDesktopFallback(out moveInput, out sprinting, out jumpPressedNow);
            }

            bool jumpTriggered = jumpPressedNow && !_prevJumpPressed;
            _prevJumpPressed = jumpPressedNow;

            Transform head = PlayerCamera != null ? PlayerCamera.transform : transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;

            float speed = MoveSpeed * (sprinting ? SprintMultiplier : 1f);
            Vector3 horizontalMove = (forward * moveInput.y + right * moveInput.x) * speed;

            if (_cc.isGrounded)
            {
                _coyoteTimer = 0.12f;
                if (_verticalVelocity < 0f) _verticalVelocity = -2f;
            }
            else
            {
                _coyoteTimer = Mathf.Max(0f, _coyoteTimer - dt);
            }

            if (jumpTriggered && _coyoteTimer > 0f)
            {
                bool forceLeap = VRLightsaber.ActiveInstance != null
                    && VRLightsaber.ActiveInstance.IsEquipped
                    && VRLightsaber.ActiveInstance.TryConsumeForceJump();
                float height = forceLeap ? ForceJumpHeight : JumpHeight;
                _verticalVelocity = Mathf.Sqrt(2f * Mathf.Abs(Gravity) * Mathf.Max(0.2f, height));
                _coyoteTimer = 0f;
            }
            else if (!_cc.isGrounded)
            {
                _verticalVelocity = Mathf.Max(-24f, _verticalVelocity + Gravity * dt);
            }

            Vector3 prevPos = transform.position;
            Vector3 moveStep = (horizontalMove + Vector3.up * _verticalVelocity) * dt;
            _cc.Move(moveStep);

            // Anti-tunneling safety check against thin single-sided SWBF2 terrain/floor meshes
            if (_verticalVelocity <= 0f)
            {
                Vector3 afterPos = transform.position;
                float probeStartY = Mathf.Max(prevPos.y, afterPos.y) + 0.55f;
                float probeDist = (probeStartY - afterPos.y) + 0.12f;
                if (Physics.Raycast(new Vector3(afterPos.x, probeStartY, afterPos.z), Vector3.down, out RaycastHit floorHit, probeDist, ~0, QueryTriggerInteraction.Ignore)
                    && !floorHit.transform.IsChildOf(transform)
                    && floorHit.normal.y >= 0.45f
                    && afterPos.y < floorHit.point.y - 0.02f)
                {
                    _cc.enabled = false;
                    transform.position = new Vector3(afterPos.x, floorHit.point.y + 0.02f, afterPos.z);
                    _cc.enabled = true;
                    _verticalVelocity = -1f;
                }
            }

            // Fall-out-of-world safety net (e.g., jumping off a Kamino platform or Bespin walkway)
            if (transform.position.y < _lastSpawnPosition.y - 35f)
            {
                Debug.Log("[SWBF2VR] Player fell below play area; returning to spawn.");
                ResetToSpawn();
            }
        }

        private void UpdateDebugFly(bool xrActive, float dt)
        {
            Vector2 moveInput = Vector2.zero;
            bool sprinting = false;
            float vertical = 0f;

            if (xrActive)
            {
                ApplyHeightOffset();
                UpdateXrHands();
                ReadXrLocomotion(out moveInput, out float turnX, out sprinting, out bool jumpPressed);
                HandleSnapTurn(turnX);

                var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                if (right.isValid && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 rightStick))
                {
                    if (Mathf.Abs(rightStick.y) > 0.15f) vertical = rightStick.y;
                }
                if (jumpPressed) vertical = 1f;
            }
            else
            {
                ReadDesktopFallback(out moveInput, out sprinting, out _);
                Keyboard kb = Keyboard.current;
                if (kb != null)
                {
                    if (kb.spaceKey.isPressed) vertical += 1f;
                    if (kb.leftCtrlKey.isPressed) vertical -= 1f;
                }
            }

            Transform head = PlayerCamera != null ? PlayerCamera.transform : transform;
            Vector3 forward = head.forward;
            Vector3 rightAxis = Vector3.ProjectOnPlane(head.right, Vector3.up);
            if (rightAxis.sqrMagnitude < 0.001f) rightAxis = transform.right;
            rightAxis.Normalize();

            float speed = MoveSpeed * 2.4f * (sprinting ? 2.2f : 1f);
            Vector3 delta = (forward * moveInput.y + rightAxis * moveInput.x + Vector3.up * vertical) * speed * dt;
            transform.position += delta;
        }

        /// <summary>
        /// Keeps the CharacterController capsule aligned with the player's physical HMD position so
        /// roomscale walking/leaning collides against walls instead of passing through them.
        /// </summary>
        private void SyncRoomscaleCollider()
        {
            if (PlayerCamera == null || CameraOffset == null) return;

            // Auto-calibrate seated height once the HMD reports a valid tracking Y position
            if (SeatedMode && !_seatedCalibrated && PlayerCamera.transform.localPosition.y > 0.25f)
            {
                SeatedHeightOffset = Mathf.Clamp(TargetStandingEyeHeight - PlayerCamera.transform.localPosition.y, 0f, 0.95f);
                _seatedCalibrated = true;
            }

            // Maintain Seated vs Standing CameraOffset Y height (moves HMD + Hands together)
            Vector3 camOffsetLocal = CameraOffset.localPosition;
            float targetY = GetActiveHeightOffset();
            if (Mathf.Abs(camOffsetLocal.y - targetY) > 0.001f)
            {
                camOffsetLocal.y = targetY;
                CameraOffset.localPosition = camOffsetLocal;
            }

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

        private static void ReadXrLocomotion(out Vector2 move, out float turnX, out bool sprinting, out bool jump)
        {
            move = Vector2.zero;
            turnX = 0f;
            sprinting = false;
            jump = false;

            var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (left.isValid)
            {
                left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out move);
                left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out sprinting);
            }

            var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (right.isValid)
            {
                if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 rightStick))
                    turnX = rightStick.x;
                if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool aBtn) && aBtn)
                    jump = true;
                if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out bool rStickClick) && rStickClick)
                    jump = true;
            }
        }

        private void ReadDesktopFallback(out Vector2 move, out bool sprinting, out bool jump)
        {
            move = Vector2.zero;
            sprinting = false;
            jump = false;

            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed) move.x -= 1f;
                sprinting = kb.leftShiftKey.isPressed;
                jump = kb.spaceKey.isPressed;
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
