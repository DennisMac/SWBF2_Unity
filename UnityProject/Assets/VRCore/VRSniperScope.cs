using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SWBF2VR.Core
{
    /// <summary>
    /// Live magnified VR optical scope mounted atop the Sniper Rifle.
    /// Renders to a lightweight 256x256 RenderTexture ONLY when brought near the player's eye
    /// (zero GPU overhead while lowered at the hip), complete with a crisp crosshair reticle.
    /// </summary>
    public class VRSniperScope : MonoBehaviour
    {
        [Header("Optics")]
        public float ZoomFov = 11f;
        public float ActivationDistance = 0.60f;
        public int TextureResolution = 256;
        public AudioClip ZoomInSound;
        public AudioClip ZoomOutSound;

        private Camera _scopeCamera;
        private bool _wasActive;
        private RenderTexture _renderTex;
        private Material _lensMat;
        private Texture2D _reticleTex;
        private Material _reticleMat;
        private Transform _eyepiece;

        private void Awake()
        {
            BuildScopeRig();
        }

        private void BuildScopeRig()
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");

            // Metallic scope tube sitting above the rifle receiver
            var tube = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            tube.name = "ScopeTube";
            Destroy(tube.GetComponent<Collider>());
            tube.transform.SetParent(transform, false);
            tube.transform.localPosition = new Vector3(0f, 0f, 0.04f);
            tube.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            tube.transform.localScale = new Vector3(0.056f, 0.145f, 0.056f);
            var tubeMat = new Material(lit) { color = new Color(0.11f, 0.12f, 0.14f) };
            tubeMat.SetFloat("_Metallic", 0.75f);
            tubeMat.SetFloat("_Smoothness", 0.55f);
            tube.GetComponent<MeshRenderer>().material = tubeMat;

            // RenderTexture + dedicated zoomed URP scope camera looking forward from objective end
            _renderTex = new RenderTexture(TextureResolution, TextureResolution, 16, RenderTextureFormat.Default)
            {
                name = "VRSniperScopeRT",
                antiAliasing = 2,
                filterMode = FilterMode.Bilinear
            };
            _renderTex.Create();

            var camGo = new GameObject("ScopeCamera");
            camGo.transform.SetParent(transform, false);
            camGo.transform.localPosition = new Vector3(0f, 0f, 0.20f);
            camGo.transform.localRotation = Quaternion.identity;
            _scopeCamera = camGo.AddComponent<Camera>();
            _scopeCamera.fieldOfView = ZoomFov;
            _scopeCamera.nearClipPlane = 0.25f;
            _scopeCamera.farClipPlane = 1200f;
            _scopeCamera.targetTexture = _renderTex;
            _scopeCamera.stereoTargetEye = StereoTargetEyeMask.None;

            var urpCam = camGo.AddComponent<UniversalAdditionalCameraData>();
            urpCam.renderPostProcessing = false;
            urpCam.renderShadows = false; // Crisp, super-fast VR scope rendering

            // Rear eyepiece lens showing the zoomed RenderTexture
            var lens = GameObject.CreatePrimitive(PrimitiveType.Quad);
            lens.name = "ScopeLens";
            Destroy(lens.GetComponent<Collider>());
            lens.transform.SetParent(transform, false);
            lens.transform.localPosition = new Vector3(0f, 0f, -0.108f);
            lens.transform.localRotation = Quaternion.identity; // Quad faces -Z (toward the shooter's eye)
            lens.transform.localScale = new Vector3(0.050f, 0.050f, 1f);
            var lensMr = lens.GetComponent<MeshRenderer>();
            lensMr.shadowCastingMode = ShadowCastingMode.Off;
            lensMr.receiveShadows = false;
            _lensMat = new Material(unlit);
            _lensMat.SetTexture("_BaseMap", _renderTex);
            _lensMat.mainTexture = _renderTex;
            lensMr.material = _lensMat;
            _eyepiece = lens.transform;

            // Crisp transparent crosshair reticle right in front of the lens
            _reticleTex = CreateReticleTexture(128);
            var reticle = GameObject.CreatePrimitive(PrimitiveType.Quad);
            reticle.name = "ScopeReticle";
            Destroy(reticle.GetComponent<Collider>());
            reticle.transform.SetParent(transform, false);
            reticle.transform.localPosition = new Vector3(0f, 0f, -0.1095f);
            reticle.transform.localRotation = Quaternion.identity;
            reticle.transform.localScale = new Vector3(0.051f, 0.051f, 1f);
            var retMr = reticle.GetComponent<MeshRenderer>();
            retMr.shadowCastingMode = ShadowCastingMode.Off;
            retMr.receiveShadows = false;
            _reticleMat = new Material(unlit);
            _reticleMat.SetTexture("_BaseMap", _reticleTex);
            _reticleMat.SetFloat("_Surface", 1f);
            _reticleMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            _reticleMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            _reticleMat.SetFloat("_ZWrite", 0f);
            _reticleMat.renderQueue = (int)RenderQueue.Transparent + 10;
            retMr.material = _reticleMat;
        }

        private void LateUpdate()
        {
            if (_scopeCamera == null || _eyepiece == null) return;

            Camera mainCam = Camera.main;
            if (mainCam == null)
            {
                _scopeCamera.enabled = false;
                return;
            }

            float distToEye = Vector3.Distance(mainCam.transform.position, _eyepiece.position);
            // Render magnified view only when the scope is raised near the player's eye
            bool active = distToEye <= ActivationDistance;
            if (active != _wasActive)
            {
                _wasActive = active;
                AudioClip clip = active ? ZoomInSound : ZoomOutSound;
                if (clip != null)
                {
                    BlasterBoltPool.PlayOneShot3D(_eyepiece.position, clip, 0.45f, 1f, 12f);
                }
            }
            _scopeCamera.enabled = active;
            if (_scopeCamera.enabled)
            {
                _scopeCamera.backgroundColor = mainCam.backgroundColor;
            }
        }

        private static Texture2D CreateReticleTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color32 clear = new Color32(0, 0, 0, 0);
            Color32 ring = new Color32(12, 16, 22, 245);
            Color32 cross = new Color32(80, 235, 255, 220);
            Color32 dot = new Color32(255, 70, 50, 255);

            Color32[] pixels = new Color32[size * size];
            float half = size * 0.5f;
            float outerR = half * 0.94f;
            float innerR = half * 0.86f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half;
                    float dy = y - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    Color32 c = clear;

                    if (r >= outerR)
                    {
                        c = ring;
                    }
                    else if (r >= innerR)
                    {
                        c = ring;
                    }
                    else
                    {
                        bool onH = Mathf.Abs(dy) < 1.1f && Mathf.Abs(dx) > 4f;
                        bool onV = Mathf.Abs(dx) < 1.1f && Mathf.Abs(dy) > 4f;
                        bool milTick = (Mathf.Abs(dy) < 3.5f && (Mathf.Abs(Mathf.Abs(dx) - 18f) < 1f || Mathf.Abs(Mathf.Abs(dx) - 34f) < 1f))
                                    || (Mathf.Abs(dx) < 3.5f && (Mathf.Abs(Mathf.Abs(dy) - 18f) < 1f || Mathf.Abs(Mathf.Abs(dy) - 34f) < 1f));
                        if (r < 2.2f) c = dot;
                        else if (onH || onV || milTick) c = cross;
                    }

                    pixels[y * size + x] = c;
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private void OnDestroy()
        {
            if (_scopeCamera != null) _scopeCamera.targetTexture = null;
            if (_renderTex != null)
            {
                _renderTex.Release();
                Destroy(_renderTex);
            }
            if (_lensMat != null) Destroy(_lensMat);
            if (_reticleMat != null) Destroy(_reticleMat);
            if (_reticleTex != null) Destroy(_reticleTex);
        }
    }
}
