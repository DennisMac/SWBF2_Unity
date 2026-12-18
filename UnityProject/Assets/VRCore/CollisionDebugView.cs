using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SWBF2VR.Core
{
    /// <summary>
    /// Draws the colliders Unity is actually simulating, without touching them.
    /// Visual keeps the map as loaded. Overlay tints collision on top of it.
    /// Physics hides the render meshes and leaves only those shapes.
    /// The proxy meshes are built the first time you leave Visual mode, so map load cost is unchanged.
    /// </summary>
    public class CollisionDebugView : MonoBehaviour
    {
        public enum Mode
        {
            Visual = 0,
            Overlay = 1,
            PhysicsOnly = 2
        }

        private struct DebugMaterial
        {
            public Material Material;
            public Color Rgb;
        }

        public Mode CurrentMode { get; private set; } = Mode.Visual;

        public string ModeDisplayLabel => CurrentMode switch
        {
            Mode.Overlay => "Coll: Overlay",
            Mode.PhysicsOnly => "Coll: Physics",
            _ => "Coll: Visual"
        };

        private bool _built;
        private int _meshCount;
        private int _fallbackCount;
        private int _terrainCount;
        private int _boxCount;
        private int _sphereCount;
        private int _capsuleCount;

        private readonly List<GameObject> _proxies = new List<GameObject>();
        private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
        private readonly HashSet<int> _debugRendererIds = new HashSet<int>();
        private readonly List<DebugMaterial> _materials = new List<DebugMaterial>();

        private Mesh _cubeMesh;
        private Mesh _sphereMesh;
        private Mesh _capsuleMesh;

        public void CycleMode()
        {
            Mode next = (Mode)(((int)CurrentMode + 1) % 3);
            SetMode(next);
        }

        public void SetMode(Mode mode)
        {
            if (mode == CurrentMode && (mode == Mode.Visual || _built))
            {
                return;
            }

            CurrentMode = mode;
            if (mode == Mode.Visual)
            {
                SetProxiesActive(false);
                RestoreRenderers();
                Debug.Log("[SWBF2VR] Collision debug: Visual (render meshes only).");
                return;
            }

            EnsureBuilt();
            ApplyMaterialStyle(mode == Mode.Overlay);
            SetProxiesActive(true);

            if (mode == Mode.PhysicsOnly)
            {
                HideWorldRenderers();
            }
            else
            {
                RestoreRenderers();
            }

            string style = mode == Mode.Overlay
                ? "Overlay (collision tinted on top of the map)"
                : "Physics (render meshes hidden)";
            Debug.Log(
                $"[SWBF2VR] Collision debug: {style}. " +
                $"cyan mesh={_meshCount}, yellow fallback={_fallbackCount}, green terrain={_terrainCount}, " +
                $"orange box={_boxCount}, magenta sphere={_sphereCount}, red capsule={_capsuleCount}.");
        }

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            Debug.Log("[SWBF2VR] Building collision debug proxies...");

            Collider[] colliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider col = colliders[i];
                if (col == null || !col.enabled || col.isTrigger) continue;
                if (!col.gameObject.activeInHierarchy) continue;
                if (col is CharacterController) continue;

                switch (col)
                {
                    case MeshCollider meshCol:
                        AddMeshProxy(meshCol);
                        break;
                    case BoxCollider box:
                        AddPrimitiveProxy(box.transform, box.center, Quaternion.identity, box.size, _boxMat(), ref _boxCount, "Box");
                        break;
                    case SphereCollider sphere:
                        AddPrimitiveProxy(sphere.transform, sphere.center, Quaternion.identity, Vector3.one * (sphere.radius * 2f), _sphereMat(), ref _sphereCount, "Sphere");
                        break;
                    case CapsuleCollider capsule:
                        AddCapsuleProxy(capsule);
                        break;
                }
            }

            SetProxiesActive(false);
        }

        private void SetProxiesActive(bool active)
        {
            for (int i = 0; i < _proxies.Count; i++)
            {
                if (_proxies[i] != null) _proxies[i].SetActive(active);
            }
        }

        private void AddMeshProxy(MeshCollider meshCol)
        {
            Mesh mesh = meshCol.sharedMesh;
            if (mesh == null || mesh.vertexCount < 3) return;

            bool terrain = meshCol.gameObject.name == "SWBF2_Terrain" || mesh.name == "SWBF2_Terrain";
            bool fallback = mesh.name.EndsWith("_FallbackColl");
            Material mat;
            string kind;
            if (terrain)
            {
                mat = _terrainMat();
                kind = "Terrain";
                _terrainCount++;
            }
            else if (fallback)
            {
                mat = _fallbackMat();
                kind = "Fallback";
                _fallbackCount++;
            }
            else
            {
                mat = _authoredMat();
                kind = "Mesh";
                _meshCount++;
            }

            CreateProxy(meshCol.transform, Vector3.zero, Quaternion.identity, Vector3.one, mesh, mat, kind);
        }

        private void AddCapsuleProxy(CapsuleCollider capsule)
        {
            Quaternion localRot = capsule.direction switch
            {
                0 => Quaternion.Euler(0f, 0f, 90f),
                2 => Quaternion.Euler(90f, 0f, 0f),
                _ => Quaternion.identity
            };
            float diameter = Mathf.Max(0.05f, capsule.radius) * 2f;
            float height = Mathf.Max(diameter, capsule.height);
            var scale = new Vector3(diameter, height * 0.5f, diameter);
            AddPrimitiveProxy(capsule.transform, capsule.center, localRot, scale, _capsuleMat(), ref _capsuleCount, "Capsule");
        }

        private void AddPrimitiveProxy(Transform parent, Vector3 localPos, Quaternion localRot, Vector3 localScale, Material mat, ref int counter, string kind)
        {
            Mesh mesh = kind switch
            {
                "Sphere" => GetBuiltinMesh(PrimitiveType.Sphere, ref _sphereMesh),
                "Capsule" => GetBuiltinMesh(PrimitiveType.Capsule, ref _capsuleMesh),
                _ => GetBuiltinMesh(PrimitiveType.Cube, ref _cubeMesh)
            };
            if (mesh == null || mat == null) return;
            CreateProxy(parent, localPos, localRot, localScale, mesh, mat, kind);
            counter++;
        }

        private void CreateProxy(Transform parent, Vector3 localPos, Quaternion localRot, Vector3 localScale, Mesh mesh, Material mat, string kind)
        {
            if (parent == null || mesh == null || mat == null) return;

            var go = new GameObject($"Dbg_{kind}");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            go.isStatic = false;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _debugRendererIds.Add(mr.GetInstanceID());
            _proxies.Add(go);
        }

        private void HideWorldRenderers()
        {
            if (_hiddenRenderers.Count > 0) return;

            Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || _debugRendererIds.Contains(r.GetInstanceID())) continue;
                if (!r.enabled && !r.forceRenderingOff) continue;
                _hiddenRenderers.Add(r);
                r.forceRenderingOff = true;
                r.enabled = false;
            }
        }

        private void RestoreRenderers()
        {
            for (int i = 0; i < _hiddenRenderers.Count; i++)
            {
                Renderer r = _hiddenRenderers[i];
                if (r == null) continue;
                r.enabled = true;
                r.forceRenderingOff = false;
            }
            _hiddenRenderers.Clear();
        }

        private void ApplyMaterialStyle(bool overlay)
        {
            int zTest = overlay ? (int)CompareFunction.Always : (int)CompareFunction.LessEqual;
            float alpha = overlay ? 0.18f : 0.92f;
            for (int i = 0; i < _materials.Count; i++)
            {
                DebugMaterial entry = _materials[i];
                if (entry.Material == null) continue;
                Color c = entry.Rgb;
                c.a = alpha;
                entry.Material.SetColor("_Color", c);
                entry.Material.color = c;
                if (entry.Material.HasProperty("_ZTest"))
                {
                    entry.Material.SetFloat("_ZTest", zTest);
                }
            }
        }

        private Material _authoredMat() => GetOrCreateMaterial(new Color(0.15f, 0.95f, 1f, 1f));
        private Material _fallbackMat() => GetOrCreateMaterial(new Color(1f, 0.86f, 0.15f, 1f));
        private Material _terrainMat() => GetOrCreateMaterial(new Color(0.25f, 1f, 0.35f, 1f));
        private Material _boxMat() => GetOrCreateMaterial(new Color(1f, 0.45f, 0.05f, 1f));
        private Material _sphereMat() => GetOrCreateMaterial(new Color(1f, 0.15f, 0.75f, 1f));
        private Material _capsuleMat() => GetOrCreateMaterial(new Color(1f, 0.2f, 0.2f, 1f));

        private readonly Dictionary<Color, Material> _materialByColor = new Dictionary<Color, Material>();

        private Material GetOrCreateMaterial(Color rgb)
        {
            if (_materialByColor.TryGetValue(rgb, out Material existing) && existing != null)
            {
                return existing;
            }

            Shader shader = Shader.Find("SWBF2VR/CollisionDebug")
                            ?? Shader.Find("Universal Render Pipeline/Unlit")
                            ?? Shader.Find("Unlit/Color");
            if (shader == null) return null;

            var mat = new Material(shader)
            {
                name = "SWBF2_CollisionDebug",
                color = rgb,
                enableInstancing = true
            };
            mat.SetColor("_Color", rgb);
            if (mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = 3500;
            }
            _materialByColor[rgb] = mat;
            _materials.Add(new DebugMaterial { Material = mat, Rgb = rgb });
            return mat;
        }

        private static Mesh GetBuiltinMesh(PrimitiveType type, ref Mesh cache)
        {
            if (cache != null) return cache;
            GameObject temp = GameObject.CreatePrimitive(type);
            cache = temp.GetComponent<MeshFilter>().sharedMesh;
            if (Application.isPlaying) Destroy(temp);
            else DestroyImmediate(temp);
            return cache;
        }

        private void OnDestroy()
        {
            RestoreRenderers();
            for (int i = 0; i < _materials.Count; i++)
            {
                if (_materials[i].Material != null)
                {
                    Destroy(_materials[i].Material);
                }
            }
            _materials.Clear();
            _materialByColor.Clear();
        }
    }
}
