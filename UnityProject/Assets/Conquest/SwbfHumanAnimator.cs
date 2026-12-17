using System.Collections.Generic;
using UnityEngine;
using SWBF2VR.Loader;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Conquest
{
    public enum GalleryAnimMode
    {
        Idle,
        RunForward,
        Sprint,
        RunBackward,
        Shoot,
        HitFlinch,
        DeathLoop,
        BindPose
    }

    /// <summary>
    /// Smooth crossfading skeletal animator driving a 25-bone SWBF2 trooper rig from decoded ZAABIN clips
    /// (Idle, Run Forward/Backward, Sprint, Shoot, Hit Stagger, Bazooka stances, and multi-direction Deaths).
    /// </summary>
    public class SwbfHumanAnimator : MonoBehaviour
    {
        private struct BoundBone
        {
            public uint Crc;
            public Transform Transform;
            public Vector3 BindLocalPos;
            public Quaternion BindLocalRot;
        }

        private SwbfHumanAnimLibrary _lib;
        private BoundBone[] _bones;
        private bool _isHeavy;

        // Current & previous clips for smooth crossfading
        private SwbfAnimClip _currentClip;
        private float _currentTime;
        private bool _currentLoop = true;

        private SwbfAnimClip _prevClip;
        private float _prevTime;
        private float _blendWeight = 1f;
        private float _blendDuration = 0.14f;

        // Upper-body overlay (SWBF2 bazooka_idle / bazooka_run are 17-bone upper-body clips layered atop full-body legs)
        private SwbfAnimClip _upperOverlayClip;
        private float _upperOverlayTime;

        // Temporary one-shot action timers (shoot / hit flinch)
        private float _shootHoldTimer;
        private float _hitTimer;
        private bool _isDead;

        public int BoundBoneCount => _bones != null ? _bones.Length : 0;
        public string ActiveClipName => _currentClip != null ? _currentClip.Name : "BindPose";

        public int GetMatchedTrackCount()
        {
            if (_bones == null || _currentClip == null) return 0;
            int matched = 0;
            for (int i = 0; i < _bones.Length; i++)
            {
                if (_currentClip.Tracks.ContainsKey(_bones[i].Crc)) matched++;
            }
            return matched;
        }

        public void TickGalleryPreview(float dt, GalleryAnimMode mode)
        {
            if (_bones == null || _bones.Length == 0) return;

            if (mode == GalleryAnimMode.BindPose || _lib == null || !_lib.IsValid)
            {
                _currentClip = null;
                _prevClip = null;
                _upperOverlayClip = null;
                for (int i = 0; i < _bones.Length; i++)
                {
                    _bones[i].Transform.localPosition = _bones[i].BindLocalPos;
                    _bones[i].Transform.localRotation = _bones[i].BindLocalRot;
                }
                return;
            }

            SwbfAnimClip desired = mode switch
            {
                GalleryAnimMode.RunForward => _lib.RifleRunForward ?? _lib.RifleIdle,
                GalleryAnimMode.Sprint => _lib.RifleSprint ?? _lib.RifleRunForward ?? _lib.RifleIdle,
                GalleryAnimMode.RunBackward => _lib.RifleRunBackward ?? _lib.RifleRunForward ?? _lib.RifleIdle,
                GalleryAnimMode.Shoot => (_isHeavy && _lib.BazookaShoot != null) ? _lib.BazookaShoot : (_lib.RifleShoot ?? _lib.RifleIdle),
                GalleryAnimMode.HitFlinch => _lib.RifleHit ?? _lib.RifleIdle,
                GalleryAnimMode.DeathLoop => (_lib.Deaths.Count > 0 ? _lib.Deaths[0] : _lib.RifleIdle),
                _ => _lib.RifleIdle
            };

            if (desired != null && desired != _currentClip)
            {
                PlayClip(desired, loop: true, crossfade: 0.10f);
            }

            SwbfAnimClip desiredUpper = null;
            if (_isHeavy)
            {
                if (mode == GalleryAnimMode.Idle) desiredUpper = _lib.BazookaIdle;
                else if (mode == GalleryAnimMode.RunForward || mode == GalleryAnimMode.Sprint) desiredUpper = _lib.BazookaRun ?? _lib.BazookaIdle;
            }
            if (desiredUpper != _upperOverlayClip)
            {
                _upperOverlayClip = desiredUpper;
                _upperOverlayTime = 0f;
            }

            if (_upperOverlayClip != null && _upperOverlayClip.Duration > 0.01f)
            {
                _upperOverlayTime = (_upperOverlayTime + dt) % _upperOverlayClip.Duration;
            }

            if (_currentClip != null && _currentClip.Duration > 0.01f)
            {
                _currentTime = (_currentTime + dt) % _currentClip.Duration;
            }

            if (_blendWeight < 1f)
            {
                _prevTime += dt;
                if (_prevClip != null && _prevClip.Duration > 0.01f) _prevTime %= _prevClip.Duration;
                _blendWeight = Mathf.MoveTowards(_blendWeight, 1f, dt / Mathf.Max(0.01f, _blendDuration));
            }

            ApplyPose();
        }

        public void Initialize(Dictionary<string, Transform> boneMap, SwbfHumanAnimLibrary lib, bool isHeavy)
        {
            _lib = lib;
            _isHeavy = isHeavy;

            if (boneMap == null || boneMap.Count == 0)
            {
                _bones = System.Array.Empty<BoundBone>();
                return;
            }

            var list = new List<BoundBone>(boneMap.Count);
            foreach (var kv in boneMap)
            {
                if (kv.Value == null) continue;
                list.Add(new BoundBone
                {
                    Crc = SwbfConvert.Crc32Lower(kv.Key),
                    Transform = kv.Value,
                    BindLocalPos = kv.Value.localPosition,
                    BindLocalRot = kv.Value.localRotation
                });
            }
            _bones = list.ToArray();

            SwbfAnimClip startClip = GetIdleClip();
            if (startClip != null)
            {
                PlayClip(startClip, loop: true, crossfade: 0f);
                _currentTime = Random.Range(0f, startClip.Duration);
            }
        }

        public void TriggerShoot()
        {
            if (_isDead) return;
            _shootHoldTimer = 0.35f;
        }

        public void TriggerHit()
        {
            if (_isDead) return;
            _hitTimer = 0.25f;
        }

        public void TriggerDeath()
        {
            if (_isDead) return;
            _isDead = true;

            if (_lib != null && _lib.Deaths.Count > 0)
            {
                SwbfAnimClip deathClip = _lib.Deaths[Random.Range(0, _lib.Deaths.Count)];
                PlayClip(deathClip, loop: false, crossfade: 0.08f);
            }
        }

        public void Tick(float dt, Vector3 worldVelocity, Vector3 facingForward, bool hasCombatTarget)
        {
            if (_lib == null || !_lib.IsValid || _bones == null || _bones.Length == 0) return;

            if (!_isDead)
            {
                _shootHoldTimer = Mathf.Max(0f, _shootHoldTimer - dt);
                _hitTimer = Mathf.Max(0f, _hitTimer - dt);

                SwbfAnimClip desired = SelectBaseClip(worldVelocity, facingForward, hasCombatTarget);
                if (desired != null && desired != _currentClip)
                {
                    PlayClip(desired, loop: true, crossfade: 0.14f);
                }

                // Layer upper-body bazooka stance onto full-body leg locomotion for Heavy Troopers
                SwbfAnimClip desiredUpper = SelectUpperOverlayClip(worldVelocity, hasCombatTarget);
                if (desiredUpper != _upperOverlayClip)
                {
                    _upperOverlayClip = desiredUpper;
                    _upperOverlayTime = 0f;
                }
            }
            else
            {
                _upperOverlayClip = null;
            }

            // Advance playback clocks (scale locomotion gently around SWBF2's ~6.2 m/s reference run speed)
            float playbackRate = 1f;
            if (!_isDead && _currentClip != null)
            {
                bool isRunFwd = _currentClip == _lib.RifleRunForward || _currentClip == _lib.RifleSprint;
                bool isRunBack = _currentClip == _lib.RifleRunBackward;
                if (isRunFwd || isRunBack)
                {
                    float groundSpeed = new Vector2(worldVelocity.x, worldVelocity.z).magnitude;
                    float refSpeed = isRunBack ? 4.2f : 6.2f;
                    playbackRate = Mathf.Clamp(groundSpeed / refSpeed, 0.65f, 1.15f);
                }
            }

            if (_upperOverlayClip != null && _upperOverlayClip.Duration > 0.01f)
            {
                _upperOverlayTime = (_upperOverlayTime + dt * playbackRate) % _upperOverlayClip.Duration;
            }

            if (_currentClip != null)
            {
                _currentTime += dt * playbackRate;
                if (_currentLoop && _currentClip.Duration > 0.01f)
                {
                    _currentTime %= _currentClip.Duration;
                }
                else if (!_currentLoop)
                {
                    _currentTime = Mathf.Min(_currentTime, _currentClip.Duration);
                }
            }

            if (_blendWeight < 1f)
            {
                _prevTime += dt;
                if (_prevClip != null && _prevClip.Duration > 0.01f)
                {
                    _prevTime %= _prevClip.Duration;
                }
                _blendWeight = Mathf.MoveTowards(_blendWeight, 1f, dt / Mathf.Max(0.01f, _blendDuration));
            }

            ApplyPose();
        }

        private SwbfAnimClip SelectBaseClip(Vector3 worldVelocity, Vector3 facingForward, bool hasCombatTarget)
        {
            if (_hitTimer > 0f && _lib.RifleHit != null)
            {
                return _lib.RifleHit;
            }

            Vector3 flatVel = new Vector3(worldVelocity.x, 0f, worldVelocity.z);
            float speed = flatVel.magnitude;

            if (speed > 0.35f)
            {
                float fwdDot = Vector3.Dot(flatVel / speed, facingForward);
                if (fwdDot < -0.35f && _lib.RifleRunBackward != null)
                {
                    return _lib.RifleRunBackward;
                }
                return _lib.RifleRunForward ?? _lib.RifleIdle;
            }

            if (_shootHoldTimer > 0f || hasCombatTarget)
            {
                if (_isHeavy && _lib.BazookaShoot != null) return _lib.BazookaShoot;
                if (_lib.RifleShoot != null) return _lib.RifleShoot;
            }

            return _lib.RifleIdle;
        }

        private SwbfAnimClip SelectUpperOverlayClip(Vector3 worldVelocity, bool hasCombatTarget)
        {
            if (!_isHeavy || _hitTimer > 0f) return null;

            float speed = new Vector2(worldVelocity.x, worldVelocity.z).magnitude;
            if (speed > 0.35f)
            {
                return _lib.BazookaRun ?? _lib.BazookaIdle;
            }

            // When standing and shooting, BazookaShoot is already a full 26-bone clip on the base layer
            if (_shootHoldTimer > 0f || hasCombatTarget) return null;

            return _lib.BazookaIdle;
        }

        private SwbfAnimClip GetIdleClip()
        {
            return _lib != null ? _lib.RifleIdle : null;
        }

        private void PlayClip(SwbfAnimClip clip, bool loop, float crossfade)
        {
            if (clip == null) return;
            if (crossfade > 0.001f && _currentClip != null)
            {
                _prevClip = _currentClip;
                _prevTime = _currentTime;
                _blendWeight = 0f;
                _blendDuration = crossfade;
            }
            else
            {
                _prevClip = null;
                _blendWeight = 1f;
            }

            _currentClip = clip;
            _currentTime = 0f;
            _currentLoop = loop;
        }

        private void ApplyPose()
        {
            if (_currentClip == null) return;

            for (int i = 0; i < _bones.Length; i++)
            {
                BoundBone bone = _bones[i];
                SampleBone(_currentClip, _currentTime, bone, out Vector3 curPos, out Quaternion curRot, out bool curHasPos);

                if (_blendWeight < 0.999f && _prevClip != null)
                {
                    SampleBone(_prevClip, _prevTime, bone, out Vector3 prevPos, out Quaternion prevRot, out bool prevHasPos);
                    curRot = Quaternion.Slerp(prevRot, curRot, _blendWeight);
                    if (curHasPos || prevHasPos)
                    {
                        curPos = Vector3.Lerp(prevPos, curPos, _blendWeight);
                        curHasPos = true;
                    }
                }

                // Overlay 17-bone upper-body clip (e.g. Heavy Bazooka stance) without touching lower-body leg tracks
                if (_upperOverlayClip != null && _upperOverlayClip.Tracks.ContainsKey(bone.Crc))
                {
                    SampleBone(_upperOverlayClip, _upperOverlayTime, bone, out Vector3 upPos, out Quaternion upRot, out bool upHasPos);
                    curRot = upRot;
                    if (upHasPos)
                    {
                        curPos = upPos;
                        curHasPos = true;
                    }
                }

                bone.Transform.localRotation = curRot;
                if (curHasPos)
                {
                    bone.Transform.localPosition = curPos;
                }
            }
        }

        private static void SampleBone(SwbfAnimClip clip, float time, BoundBone bone, out Vector3 pos, out Quaternion rot, out bool hasPos)
        {
            pos = bone.BindLocalPos;
            rot = bone.BindLocalRot;
            hasPos = false;

            if (clip == null || !clip.Tracks.TryGetValue(bone.Crc, out SwbfBoneTrack track))
            {
                return;
            }

            float frameF = Mathf.Clamp(time * clip.FrameRate, 0f, Mathf.Max(0, clip.FrameCount - 1));
            int f0 = Mathf.FloorToInt(frameF);
            int f1 = Mathf.Min(f0 + 1, clip.FrameCount - 1);
            float frac = frameF - f0;

            if (track.Rotations != null && f1 < track.Rotations.Length)
            {
                rot = f0 == f1 ? track.Rotations[f0] : Quaternion.Slerp(track.Rotations[f0], track.Rotations[f1], frac);
            }

            if (track.Positions != null && f1 < track.Positions.Length)
            {
                pos = f0 == f1 ? track.Positions[f0] : Vector3.Lerp(track.Positions[f0], track.Positions[f1], frac);
                hasPos = true;
            }
        }
    }
}
