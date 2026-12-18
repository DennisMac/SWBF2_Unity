using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Loader;

namespace SWBF2VR.Core
{
    /// <summary>
    /// VR Lightsaber with smooth plasma ignition/retraction, crystal color cycling, dynamic swing-velocity hum,
    /// melee slicing against Stormtroopers, and physical segment-to-segment blaster bolt deflection.
    /// </summary>
    public class VRLightsaber : MonoBehaviour
    {
        public static VRLightsaber ActiveInstance { get; private set; }

        [Header("Blade Tuning")]
        public float BladeLength = 1.05f;
        public float DeflectRadius = 0.24f;
        public float MeleeRadius = 0.14f;
        public float MeleeDamage = 125f;
        public float IgniteDuration = 0.22f;
        [Tooltip("Rotates saber up 90° relative to the blaster-aligned hand anchor so it sits upright like a sword hilt.")]
        public float VrPitchOffset = -90f;

        [Header("Jedi Force Powers")]
        public float MaxForce = 100f;
        public float ForceRegenRate = 22f;
        public float ForcePushCost = 35f;
        public float ForcePushRange = 12f;
        public float ForcePushAngleDeg = 42f;
        public float ForcePushDamage = 65f;
        public float SaberThrowCost = 30f;
        public float SaberThrowRange = 21f;
        public float SaberThrowSpeed = 24f;
        public float ForceJumpCost = 15f;

        public bool IsEquipped { get; private set; }
        public bool IsIgnited => IsEquipped && _bladeExtend > 0.35f;
        public bool IsThrown => _throwState != ThrowState.InHand;
        public float ForceEnergy { get; private set; } = 100f;
        public float ForceFraction => Mathf.Clamp01(ForceEnergy / Mathf.Max(1f, MaxForce));
        public Color CurrentColor => CrystalColors[_colorIndex];

        private enum ThrowState { InHand, Outbound, Returning }

        private static readonly Color[] CrystalColors =
        {
            new Color(0.14f, 0.58f, 1.00f), // Jedi Guardian Blue
            new Color(0.18f, 0.96f, 0.34f), // Jedi Consular Green
            new Color(0.70f, 0.20f, 1.00f), // Mace Windu Purple
            new Color(1.00f, 0.12f, 0.10f), // Sith Crimson Red
            new Color(0.92f, 0.96f, 1.00f)  // Ahsoka Pure White
        };

        private static readonly string[] CrystalNames =
        {
            "Jedi Blue", "Consular Green", "Amethyst Purple", "Sith Crimson", "Ahsoka White"
        };

        private WeaponArsenalLoader _arsenal;
        private BlasterBoltPool _boltPool;
        private Transform _handParent;
        private Transform _bladePivot;
        private Transform _bladeCore;
        private Transform _bladeGlow;
        private Material _glowMat;
        private Light _bladeLight;
        private AudioSource _humSource;

        private bool _targetIgnited = true;
        private float _bladeExtend;
        private int _colorIndex;
        private Transform _rigRoot;
        private Vector3 _prevTipRigLocalPos;
        private float _swingSpeed;
        private float _swingSfxCooldown;
        private float _desktopSlashTimer;
        private float _forcePushCooldown;

        // Lightsaber boomerang throw state
        private ThrowState _throwState = ThrowState.InHand;
        private Vector3 _throwDirection;
        private float _throwDistanceTraveled;
        private float _throwSpinAngle;
        private float _throwTwirlSfxTimer;

        private readonly Dictionary<SoldierBot, float> _meleeHitCooldowns = new Dictionary<SoldierBot, float>();

        public void Initialize(WeaponArsenalLoader arsenal, BlasterBoltPool boltPool)
        {
            _arsenal = arsenal;
            _boltPool = boltPool;
            _handParent = transform.parent;
            _rigRoot = transform.root;
            ForceEnergy = MaxForce;
            BuildVisuals();
            SetupAudio();
            ApplyBladeColor();
            SetEquipped(false);
        }

        public void SetEquipped(bool equipped)
        {
            if (_throwState != ThrowState.InHand)
            {
                RecallToHandImmediate();
            }

            IsEquipped = equipped;
            gameObject.SetActive(equipped);

            if (equipped)
            {
                ActiveInstance = this;
                _targetIgnited = true;
                _bladeExtend = 0.01f;
                ForceEnergy = Mathf.Max(ForceEnergy, MaxForce * 0.65f);
                if (_arsenal != null && _arsenal.SaberIgniteSound != null)
                {
                    BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.SaberIgniteSound, 0.72f, 1.5f, 35f);
                }
                if (_humSource != null && !_humSource.isPlaying) _humSource.Play();
                _prevTipRigLocalPos = GetBladeTipRigLocal();
                _swingSpeed = 0f;
            }
            else
            {
                if (ActiveInstance == this) ActiveInstance = null;
                _bladeExtend = 0f;
                if (_humSource != null && _humSource.isPlaying) _humSource.Stop();
            }
        }

        public void RestoreForceEnergy(float amount)
        {
            if (amount <= 0f) return;
            ForceEnergy = Mathf.Min(MaxForce, ForceEnergy + amount);
        }

        public bool TryConsumeForceJump()
        {
            if (!IsEquipped || ForceEnergy < ForceJumpCost) return false;
            ForceEnergy -= ForceJumpCost;
            if (_arsenal != null && _arsenal.ForceJumpSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.ForceJumpSound, 0.75f, 2f, 30f, Random.Range(0.95f, 1.12f));
            }
            return true;
        }

        public bool TryForcePush(Vector3 origin, Vector3 forward, bool xrActive)
        {
            if (!IsEquipped || _forcePushCooldown > 0f || ForceEnergy < ForcePushCost) return false;

            ForceEnergy -= ForcePushCost;
            _forcePushCooldown = 0.65f;
            Vector3 fwd = forward.normalized;

            if (_arsenal != null && _arsenal.ForcePushFireSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(origin, _arsenal.ForcePushFireSound, 0.90f, 3f, 55f, Random.Range(0.95f, 1.08f));
            }
            if (xrActive)
            {
                SendHaptic(XRNode.LeftHand, 0.95f, 0.14f);
            }

            SpawnForceWaveVisual(origin + fwd * 0.4f, fwd);

            // Reflect all incoming enemy blaster bolts inside the Force Push cone
            int reflected = _boltPool != null
                ? _boltPool.ReflectEnemyBoltsInCone(origin, fwd, ForcePushRange, ForcePushAngleDeg, new Color(0.35f, 0.78f, 1.0f))
                : 0;

            // Launch all enemy bots inside the cone backward through the air
            float minDot = Mathf.Cos(ForcePushAngleDeg * Mathf.Deg2Rad);
            Collider[] cols = Physics.OverlapSphere(origin + fwd * (ForcePushRange * 0.45f), ForcePushRange * 0.7f, ~0, QueryTriggerInteraction.Ignore);
            var hitBots = new HashSet<SoldierBot>();
            int pushedCount = 0;

            for (int i = 0; i < cols.Length; i++)
            {
                SoldierBot bot = cols[i].GetComponentInParent<SoldierBot>();
                if (bot == null || !bot.IsAlive || bot.Team == 1 || !hitBots.Add(bot)) continue;

                Vector3 toBot = (bot.GetTargetAimPoint() - origin);
                float dist = toBot.magnitude;
                if (dist < 0.2f || dist > ForcePushRange) continue;

                Vector3 dir = toBot / dist;
                if (Vector3.Dot(fwd, dir) < minDot) continue;

                float strength = Mathf.Lerp(1.0f, 0.55f, dist / ForcePushRange);
                Vector3 launchVel = (fwd * 14.5f + Vector3.up * 6.8f) * strength;
                bot.ApplyForcePush(launchVel, ForcePushDamage, attackerTeam: 1, fromPlayer: true);
                pushedCount++;

                if (_boltPool != null)
                {
                    _boltPool.SpawnImpactFlash(bot.GetTargetAimPoint(), new Color(0.35f, 0.80f, 1.0f), 1.1f, 0.22f, withLight: false);
                }
            }

            if ((pushedCount > 0 || reflected > 0) && _arsenal != null && _arsenal.ForcePushImpactSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(origin + fwd * 3.5f, _arsenal.ForcePushImpactSound, 0.85f, 3f, 55f);
            }

            return true;
        }

        public bool TryStartSaberThrow(Vector3 throwOrigin, Vector3 throwDir, bool xrActive)
        {
            if (!IsEquipped || !IsIgnited || _throwState != ThrowState.InHand || ForceEnergy < SaberThrowCost)
                return false;

            ForceEnergy -= SaberThrowCost;
            _throwState = ThrowState.Outbound;
            _throwDistanceTraveled = 0f;
            _throwSpinAngle = 0f;
            _throwTwirlSfxTimer = 0.22f;

            Vector3 dir = throwDir.normalized;
            ConquestManager cm = FindFirstObjectByType<ConquestManager>();
            if (cm != null && cm.TryFindEnemyInCone(throwOrigin, dir, SaberThrowRange, 18f, out Vector3 enemyPt))
            {
                dir = (enemyPt - throwOrigin).normalized;
            }
            _throwDirection = dir;

            if (_handParent == null) _handParent = transform.parent;
            transform.SetParent(null, true);
            transform.position = throwOrigin + dir * 0.25f;

            if (_arsenal != null && _arsenal.SaberThrowSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.SaberThrowSound, 0.85f, 2f, 50f);
            }
            if (xrActive)
            {
                SendHaptic(XRNode.RightHand, 0.70f, 0.08f);
            }
            return true;
        }

        private void RecallToHandImmediate()
        {
            _throwState = ThrowState.InHand;
            if (_handParent != null)
            {
                transform.SetParent(_handParent, false);
                transform.localPosition = Vector3.zero;
                _rigRoot = transform.root;
            }
            _prevTipRigLocalPos = GetBladeTipRigLocal();
            _swingSpeed = 0f;
        }

        private void SpawnForceWaveVisual(Vector3 startPos, Vector3 forward)
        {
            var waveGo = new GameObject("ForcePushWave");
            waveGo.transform.position = startPos;
            waveGo.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
            var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Destroy(ring.GetComponent<Collider>());
            ring.transform.SetParent(waveGo.transform, false);
            ring.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            ring.transform.localScale = new Vector3(0.75f, 0.015f, 0.75f);

            var mr = ring.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            var mat = new Material(unlit);
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.One);
            mat.SetFloat("_ZWrite", 0f);
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.color = new Color(0.32f, 0.78f, 1.0f, 0.55f);
            mr.material = mat;

            var fx = waveGo.AddComponent<ForcePushWaveFx>();
            fx.Initialize(forward, mat, ForcePushRange);
        }

        public void ToggleIgnition()
        {
            if (!IsEquipped) return;
            _targetIgnited = !_targetIgnited;
            AudioClip clip = _targetIgnited ? _arsenal?.SaberIgniteSound : _arsenal?.SaberRetractSound;
            if (clip != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position, clip, 0.72f, 1.5f, 35f);
            }
        }

        public void CycleCrystalColor()
        {
            _colorIndex = (_colorIndex + 1) % CrystalColors.Length;
            ApplyBladeColor();
            if (_arsenal != null && _arsenal.SwitchSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.SwitchSound, 0.55f);
            }
            Debug.Log($"[SWBF2VR] Lightsaber crystal: {CrystalNames[_colorIndex]}");
        }

        public void TriggerDesktopSlash()
        {
            if (!IsIgnited)
            {
                ToggleIgnition();
                return;
            }
            if (_desktopSlashTimer <= 0f)
            {
                _desktopSlashTimer = 0.28f;
                PlaySwingWhoosh();
            }
        }

        public Vector3 GetBladeBaseWorld()
        {
            return _bladePivot != null ? _bladePivot.position : transform.position;
        }

        public Vector3 GetBladeTipWorld()
        {
            if (_bladePivot == null) return transform.position + transform.forward * BladeLength;
            return _bladePivot.position + _bladePivot.forward * (BladeLength * _bladeExtend);
        }

        private Vector3 GetBladeTipRigLocal()
        {
            Vector3 worldTip = GetBladeTipWorld();
            Transform reference = _rigRoot != null ? _rigRoot : (_handParent != null ? _handParent.root : null);
            return reference != null ? reference.InverseTransformPoint(worldTip) : worldTip;
        }

        public void OnBoltDeflected(Vector3 contactPoint, bool xrActive)
        {
            if (_boltPool != null)
            {
                _boltPool.SpawnImpactFlash(contactPoint, Color.Lerp(CurrentColor, Color.white, 0.55f), 0.75f, 0.14f, withLight: true);
            }
            AudioClip deflectClip = _arsenal != null
                ? WeaponArsenalLoader.PickRandom(_arsenal.SaberDeflectSounds, _arsenal.SaberDeflectSound)
                : null;
            if (deflectClip != null)
            {
                BlasterBoltPool.PlayOneShot3D(contactPoint, deflectClip, 0.85f, 2f, 55f, Random.Range(0.92f, 1.12f));
            }
            if (xrActive)
            {
                SendHaptic(XRNode.RightHand, 0.85f, 0.08f);
            }
        }

        private void PlaySwingWhoosh()
        {
            if (_arsenal == null) return;
            AudioClip swingClip = WeaponArsenalLoader.PickRandom(_arsenal.SaberSwingSounds);
            if (swingClip != null)
            {
                BlasterBoltPool.PlayOneShot3D(GetBladeTipWorld(), swingClip, 0.72f, 1.5f, 35f, Random.Range(0.92f, 1.10f));
            }
        }

        private void Update()
        {
            if (!IsEquipped) return;

            float dt = Time.deltaTime;
            ForceEnergy = Mathf.Min(MaxForce, ForceEnergy + ForceRegenRate * dt);
            if (_forcePushCooldown > 0f) _forcePushCooldown -= dt;

            float target = (_targetIgnited || _throwState != ThrowState.InHand) ? 1f : 0f;
            _bladeExtend = Mathf.MoveTowards(_bladeExtend, target, dt / Mathf.Max(0.05f, IgniteDuration));

            bool visible = _bladeExtend > 0.005f;
            if (_bladeCore != null)
            {
                _bladeCore.gameObject.SetActive(visible);
                float len = BladeLength * _bladeExtend;
                _bladeCore.localPosition = new Vector3(0f, 0f, len * 0.5f);
                _bladeCore.localScale = new Vector3(0.022f, len * 0.5f, 0.022f);
            }
            if (_bladeGlow != null)
            {
                _bladeGlow.gameObject.SetActive(visible);
                float len = BladeLength * _bladeExtend;
                _bladeGlow.localPosition = new Vector3(0f, 0f, len * 0.5f);
                _bladeGlow.localScale = new Vector3(0.052f, len * 0.51f, 0.052f);
            }
            if (_bladeLight != null)
            {
                _bladeLight.enabled = visible;
                _bladeLight.intensity = 3.8f * _bladeExtend;
                _bladeLight.transform.localPosition = new Vector3(0f, 0f, BladeLength * _bladeExtend * 0.5f);
            }

            if (_throwState != ThrowState.InHand)
            {
                UpdateThrownFlight(dt);
                CheckMeleeHits(dt, radiusOverride: 1.05f, damageOverride: 145f);
                return;
            }

            // Apply upright hilt pitch in VR, or desktop slash/idle orientation when no headset is active
            if (_desktopSlashTimer > 0f)
            {
                _desktopSlashTimer = Mathf.Max(0f, _desktopSlashTimer - dt);
                float t = 1f - (_desktopSlashTimer / 0.28f);
                float swing = Mathf.Sin(t * Mathf.PI);
                transform.localRotation = Quaternion.Euler(-18f + swing * 48f, -35f + swing * 85f, -25f + swing * 50f);
            }
            else if (IsXrRunning())
            {
                transform.localRotation = Quaternion.Euler(VrPitchOffset, 0f, 0f);
            }
            else
            {
                transform.localRotation = Quaternion.Euler(-28f, -15f, -12f);
            }

            // Track blade-tip swing velocity in VR rig local space so running/sprinting/turning
            // never triggers false swing whooshes — only actual hand swings (or throws/desktop slash).
            Vector3 tipLocalNow = GetBladeTipRigLocal();
            float rawSpeed = dt > 1e-4f ? Vector3.Distance(tipLocalNow, _prevTipRigLocalPos) / dt : 0f;
            _swingSpeed = Mathf.Lerp(_swingSpeed, rawSpeed, dt * 12f);
            _prevTipRigLocalPos = tipLocalNow;

            if (_swingSfxCooldown > 0f) _swingSfxCooldown -= dt;
            if (IsIgnited && rawSpeed > 4.6f && _swingSfxCooldown <= 0f)
            {
                PlaySwingWhoosh();
                _swingSfxCooldown = 0.28f;
            }

            if (_humSource != null)
            {
                if (visible && !_humSource.isPlaying) _humSource.Play();
                else if (!visible && _humSource.isPlaying) _humSource.Stop();

                if (_humSource.isPlaying)
                {
                    float swingNorm = Mathf.Clamp01(_swingSpeed / 8.5f);
                    _humSource.volume = Mathf.Lerp(0.24f, 0.62f, swingNorm) * _bladeExtend;
                    _humSource.pitch = Mathf.Lerp(0.96f, 1.38f, swingNorm);
                }
            }

            if (IsIgnited)
            {
                CheckMeleeHits(dt);
            }
        }

        private void UpdateThrownFlight(float dt)
        {
            _throwSpinAngle += 960f * dt;
            transform.rotation = Quaternion.Euler(0f, _throwSpinAngle, 0f);

            _throwTwirlSfxTimer -= dt;
            if (_throwTwirlSfxTimer <= 0f)
            {
                _throwTwirlSfxTimer = 0.24f;
                if (_arsenal != null && _arsenal.SaberTwirlSound != null)
                {
                    BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.SaberTwirlSound, 0.65f, 2f, 45f, Random.Range(0.95f, 1.12f));
                }
            }

            if (_throwState == ThrowState.Outbound)
            {
                float step = SaberThrowSpeed * dt;
                if (Physics.Raycast(transform.position, _throwDirection, out RaycastHit hit, step + 0.45f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.GetComponentInParent<SoldierBot>() == null && hit.collider.GetComponentInParent<VRPlayerRig>() == null)
                    {
                        if (_boltPool != null) _boltPool.SpawnImpactFlash(hit.point, CurrentColor, 0.9f, 0.16f, withLight: true);
                        _throwState = ThrowState.Returning;
                        return;
                    }
                }
                transform.position += _throwDirection * step;
                _throwDistanceTraveled += step;
                if (_throwDistanceTraveled >= SaberThrowRange)
                {
                    _throwState = ThrowState.Returning;
                }
            }
            else if (_throwState == ThrowState.Returning)
            {
                if (_handParent == null)
                {
                    RecallToHandImmediate();
                    return;
                }
                Vector3 toHand = _handParent.position - transform.position;
                float dist = toHand.magnitude;
                float step = (SaberThrowSpeed * 1.15f) * dt;
                if (dist <= step + 0.25f)
                {
                    RecallToHandImmediate();
                    if (_arsenal != null && _arsenal.SwitchSound != null)
                    {
                        BlasterBoltPool.PlayOneShot3D(transform.position, _arsenal.SwitchSound, 0.65f, 1f, 15f, 1.1f);
                    }
                    SendHaptic(XRNode.RightHand, 0.80f, 0.08f);
                }
                else
                {
                    transform.position += (toHand / dist) * step;
                }
            }
        }

        private void CheckMeleeHits(float dt, float radiusOverride = -1f, float damageOverride = -1f)
        {
            // Tick cooldowns
            if (_meleeHitCooldowns.Count > 0)
            {
                var expired = new List<SoldierBot>();
                var keys = new List<SoldierBot>(_meleeHitCooldowns.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    SoldierBot b = keys[i];
                    if (b == null || !b.IsAlive) { expired.Add(b); continue; }
                    float rem = _meleeHitCooldowns[b] - dt;
                    if (rem <= 0f) expired.Add(b);
                    else _meleeHitCooldowns[b] = rem;
                }
                for (int i = 0; i < expired.Count; i++) _meleeHitCooldowns.Remove(expired[i]);
            }

            float radius = radiusOverride > 0f ? radiusOverride : MeleeRadius;
            float dmg = damageOverride > 0f ? damageOverride : MeleeDamage;
            Vector3 p0 = GetBladeBaseWorld();
            Vector3 p1 = GetBladeTipWorld();
            Collider[] hits = Physics.OverlapCapsule(p0, p1, radius, ~0, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hits.Length; i++)
            {
                SoldierBot bot = hits[i].GetComponentInParent<SoldierBot>();
                if (bot == null || !bot.IsAlive || bot.Team == 1 || _meleeHitCooldowns.ContainsKey(bot)) continue;

                Vector3 hitPt = hits[i].ClosestPoint((p0 + p1) * 0.5f);
                Vector3 impulse = (bot.transform.position - transform.position).normalized;
                bot.ApplyDamage(dmg, hitPt, impulse, attackerTeam: 1, fromPlayer: true);
                _meleeHitCooldowns[bot] = 0.35f;

                if (_boltPool != null)
                {
                    _boltPool.SpawnImpactFlash(hitPt, CurrentColor, 0.85f, 0.16f, withLight: true);
                }
                AudioClip deflectClip = _arsenal != null
                    ? WeaponArsenalLoader.PickRandom(_arsenal.SaberDeflectSounds, _arsenal.SaberDeflectSound)
                    : null;
                if (deflectClip != null)
                {
                    BlasterBoltPool.PlayOneShot3D(hitPt, deflectClip, 0.78f, 1.5f, 45f, 0.85f);
                }
                SendHaptic(XRNode.RightHand, 0.90f, 0.10f);
            }
        }

        private void BuildVisuals()
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

            // Sleek metallic Jedi hilt oriented along +Z
            var hilt = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            hilt.name = "SaberHilt";
            Destroy(hilt.GetComponent<Collider>());
            hilt.transform.SetParent(transform, false);
            hilt.transform.localPosition = new Vector3(0f, 0f, -0.02f);
            hilt.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            hilt.transform.localScale = new Vector3(0.034f, 0.13f, 0.034f);
            var hiltMat = new Material(lit) { color = new Color(0.68f, 0.70f, 0.74f) };
            hiltMat.SetFloat("_Metallic", 0.85f);
            hiltMat.SetFloat("_Smoothness", 0.72f);
            hilt.GetComponent<MeshRenderer>().material = hiltMat;

            // Dark ribbed grip band
            var grip = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            grip.name = "SaberGrip";
            Destroy(grip.GetComponent<Collider>());
            grip.transform.SetParent(transform, false);
            grip.transform.localPosition = new Vector3(0f, 0f, -0.055f);
            grip.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            grip.transform.localScale = new Vector3(0.038f, 0.075f, 0.038f);
            var gripMat = new Material(lit) { color = new Color(0.10f, 0.11f, 0.13f) };
            gripMat.SetFloat("_Smoothness", 0.35f);
            grip.GetComponent<MeshRenderer>().material = gripMat;

            // Emitter ring
            var emitter = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            emitter.name = "SaberEmitter";
            Destroy(emitter.GetComponent<Collider>());
            emitter.transform.SetParent(transform, false);
            emitter.transform.localPosition = new Vector3(0f, 0f, 0.11f);
            emitter.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            emitter.transform.localScale = new Vector3(0.044f, 0.018f, 0.044f);
            emitter.GetComponent<MeshRenderer>().material = hiltMat;

            // Blade pivot right at emitter tip
            var pivotGo = new GameObject("BladePivot");
            pivotGo.transform.SetParent(transform, false);
            pivotGo.transform.localPosition = new Vector3(0f, 0f, 0.125f);
            _bladePivot = pivotGo.transform;

            // Inner pure white plasma core
            var core = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            core.name = "BladeCore";
            Destroy(core.GetComponent<Collider>());
            core.transform.SetParent(_bladePivot, false);
            core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var coreMr = core.GetComponent<MeshRenderer>();
            coreMr.shadowCastingMode = ShadowCastingMode.Off;
            coreMr.receiveShadows = false;
            var coreMat = new Material(unlit);
            coreMat.SetColor("_BaseColor", Color.white * 2.5f);
            coreMat.color = Color.white * 2.5f;
            coreMr.material = coreMat;
            _bladeCore = core.transform;

            // Outer additive colored glow aura
            var glow = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            glow.name = "BladeGlow";
            Destroy(glow.GetComponent<Collider>());
            glow.transform.SetParent(_bladePivot, false);
            glow.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var glowMr = glow.GetComponent<MeshRenderer>();
            glowMr.shadowCastingMode = ShadowCastingMode.Off;
            glowMr.receiveShadows = false;
            _glowMat = new Material(unlit);
            _glowMat.SetFloat("_Surface", 1f);
            _glowMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            _glowMat.SetFloat("_DstBlend", (float)BlendMode.One);
            _glowMat.SetFloat("_ZWrite", 0f);
            _glowMat.renderQueue = (int)RenderQueue.Transparent;
            glowMr.material = _glowMat;
            _bladeGlow = glow.transform;

            // Blade dynamic glow light
            var lightGo = new GameObject("BladeLight");
            lightGo.transform.SetParent(_bladePivot, false);
            _bladeLight = lightGo.AddComponent<Light>();
            _bladeLight.type = LightType.Point;
            _bladeLight.range = 4.8f;
            _bladeLight.intensity = 3.8f;
            _bladeLight.shadows = LightShadows.None;
        }

        private void SetupAudio()
        {
            _humSource = gameObject.AddComponent<AudioSource>();
            _humSource.clip = _arsenal?.SaberHumSound;
            _humSource.loop = true;
            _humSource.spatialBlend = 1f;
            _humSource.minDistance = 1f;
            _humSource.maxDistance = 24f;
            _humSource.volume = 0.28f;
        }

        private void ApplyBladeColor()
        {
            Color c = CurrentColor;
            if (_glowMat != null)
            {
                Color aura = new Color(c.r * 1.4f, c.g * 1.4f, c.b * 1.4f, 0.55f);
                _glowMat.SetColor("_BaseColor", aura);
                _glowMat.color = aura;
            }
            if (_bladeLight != null)
            {
                _bladeLight.color = c;
            }
        }

        private static void SendHaptic(XRNode node, float amplitude, float duration)
        {
            var dev = InputDevices.GetDeviceAtXRNode(node);
            if (dev.isValid && dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0u, amplitude, duration);
            }
        }

        private static bool IsXrRunning()
        {
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            for (int i = 0; i < displays.Count; i++)
            {
                if (displays[i].running) return true;
            }
            return false;
        }

        private void OnDestroy()
        {
            if (ActiveInstance == this) ActiveInstance = null;
        }
    }

    /// <summary>
    /// Expanding translucent Force Push shockwave ring.
    /// </summary>
    internal sealed class ForcePushWaveFx : MonoBehaviour
    {
        private Vector3 _forward;
        private Material _mat;
        private float _maxRange;
        private float _age;
        private const float Duration = 0.34f;

        public void Initialize(Vector3 forward, Material mat, float maxRange)
        {
            _forward = forward.normalized;
            _mat = mat;
            _maxRange = maxRange;
        }

        private void Update()
        {
            _age += Time.deltaTime;
            float t = Mathf.Clamp01(_age / Duration);
            transform.position += _forward * ((_maxRange / Duration) * Time.deltaTime);
            float scale = Mathf.Lerp(0.75f, 4.8f, t);
            transform.localScale = new Vector3(scale, scale, 1f);
            if (_mat != null)
            {
                Color c = _mat.color;
                c.a = Mathf.Lerp(0.58f, 0f, t);
                _mat.color = c;
            }
            if (_age >= Duration)
            {
                if (_mat != null) Destroy(_mat);
                Destroy(gameObject);
            }
        }
    }
}
