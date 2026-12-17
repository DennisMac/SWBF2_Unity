using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Vehicles
{
    /// <summary>
    /// Spacious open flat test arena displaying every loaded SWBF2 vehicle in a clean showroom lineup.
    /// Walk around each vehicle to inspect models/textures, board any vehicle (Left Grip / F),
    /// test-drive or fly around the arena, toggle 1P Cockpit / 3P Chase Camera (Right B / C),
    /// and fine-tune & auto-save each vehicle's camera height and distance (Hold Left X + Sticks / I-K-J-L).
    /// </summary>
    public class VehicleGalleryManager : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public VehicleManager Vehicles;
        public bool IsGalleryActive => _galleryRoot != null;

        private GameObject _galleryRoot;
        private readonly List<Material> _createdMaterials = new List<Material>();
        private Texture2D _gridTexture;

        public void BuildGallery(WeaponArsenalLoader arsenal)
        {
            CloseGallery();

            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (Vehicles == null) Vehicles = FindFirstObjectByType<VehicleManager>();
            if (arsenal == null || arsenal.Vehicles.Count == 0)
            {
                Debug.LogWarning("[SWBF2VR] VehicleGalleryManager: no vehicles loaded in arsenal.");
                return;
            }

            _galleryRoot = new GameObject("VehicleGallery_Root");

            // Bright, neutral open-air showroom lighting with clean distance visibility
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.68f, 0.78f, 0.90f);
            RenderSettings.ambientEquatorColor = new Color(0.54f, 0.56f, 0.60f);
            RenderSettings.ambientGroundColor = new Color(0.30f, 0.32f, 0.35f);
            ApplyShowroomCameraSky();

            // Large 400m x 400m flat concrete/grid runway so you can drive Speeder Bikes, Tanks, Walkers & fly Starfighters!
            BuildShowroomFloor();
            BuildLighting();
            BuildControlSignboard();

            // Arrange all loaded vehicles into 4 spacious, themed rows with generous spacing for wings & giant walkers
            Vehicles?.ClearVehicles();
            var rowLightAndTanks = new List<VehicleDefinition>();
            var rowWalkers = new List<VehicleDefinition>();
            var rowGcwFighters = new List<VehicleDefinition>();
            var rowCwFighters = new List<VehicleDefinition>();

            for (int i = 0; i < arsenal.Vehicles.Count; i++)
            {
                VehicleDefinition def = arsenal.Vehicles[i];
                if (def.Archetype == VehicleArchetype.SpeederBike || def.Archetype == VehicleArchetype.HoverTank)
                    rowLightAndTanks.Add(def);
                else if (def.Archetype == VehicleArchetype.Walker)
                    rowWalkers.Add(def);
                else if (def.Faction == SwbfFaction.Rebels || def.Faction == SwbfFaction.Empire)
                    rowGcwFighters.Add(def);
                else
                    rowCwFighters.Add(def);
            }

            PlaceGalleryRow(rowLightAndTanks, z: 18f, spacingX: 16f, facingDeg: 0f);
            PlaceGalleryRow(rowWalkers, z: -22f, spacingX: 22f, facingDeg: 180f);
            PlaceGalleryRow(rowGcwFighters, z: 48f, spacingX: 18f, facingDeg: 0f);
            PlaceGalleryRow(rowCwFighters, z: -54f, spacingX: 20f, facingDeg: 180f);

            int count = arsenal.Vehicles.Count;

            // Place VR player cleanly in the center aisle looking at the front row & control signboard
            if (PlayerRig != null)
            {
                if (PlayerRig.PlayerCamera != null) PlayerRig.PlayerCamera.farClipPlane = 2000f;
                PlayerRig.TeleportTo(new Vector3(0f, 0.15f, 0f), Quaternion.identity);
            }

            Debug.Log($"[SWBF2VR] Vehicle Gallery ready: {count} playable vehicles lined up in open test arena.");
        }

        private void PlaceGalleryRow(List<VehicleDefinition> row, float z, float spacingX, float facingDeg)
        {
            if (row == null || row.Count == 0) return;
            Quaternion rot = Quaternion.Euler(0f, facingDeg, 0f);
            for (int i = 0; i < row.Count; i++)
            {
                VehicleDefinition def = row[i];
                float x = (i - (row.Count - 1) * 0.5f) * spacingX;
                Vector3 padPos = new Vector3(x, 0.02f, z);
                BuildPadMarker(padPos, def);
                Vehicles?.SpawnGalleryVehicle(def, padPos, rot, isSpaceFlight: false);
            }
        }

        public void CloseGallery()
        {
            if (_galleryRoot != null)
            {
                Vehicles?.ClearVehicles();
                Destroy(_galleryRoot);
                _galleryRoot = null;
            }
            for (int i = 0; i < _createdMaterials.Count; i++)
            {
                if (_createdMaterials[i] != null) Destroy(_createdMaterials[i]);
            }
            _createdMaterials.Clear();
            if (_gridTexture != null)
            {
                Destroy(_gridTexture);
                _gridTexture = null;
            }
        }

        private void BuildShowroomFloor()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "VehicleGallery_Floor";
            floor.transform.SetParent(_galleryRoot.transform, false);
            floor.transform.position = Vector3.zero;
            // Plane is 10m x 10m -> scale 42 = 420m x 420m open test range
            floor.transform.localScale = new Vector3(42f, 1f, 42f);

            _gridTexture = CreateGridTexture();
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = new Material(lit)
            {
                name = "VehicleGallery_FloorMat"
            };
            mat.SetTexture("_BaseMap", _gridTexture);
            mat.SetTextureScale("_BaseMap", new Vector2(84f, 84f));
            mat.SetColor("_BaseColor", new Color(0.82f, 0.85f, 0.88f, 1f));
            mat.SetFloat("_Smoothness", 0.15f);
            _createdMaterials.Add(mat);

            floor.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        private void BuildPadMarker(Vector3 pos, VehicleDefinition def)
        {
            var pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pad.name = $"Pad_{def.Id}";
            Destroy(pad.GetComponent<Collider>());
            pad.transform.SetParent(_galleryRoot.transform, false);
            pad.transform.position = new Vector3(pos.x, 0.015f, pos.z);
            pad.transform.localScale = new Vector3(7.5f, 0.03f, 8.5f);

            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mat = new Material(lit);
            mat.SetColor("_BaseColor", new Color(0.18f, 0.24f, 0.32f, 1f));
            _createdMaterials.Add(mat);
            pad.GetComponent<MeshRenderer>().sharedMaterial = mat;

            // Ground-level placard in front of each pad so you can read every vehicle name from afar
            var signGo = new GameObject($"Placard_{def.Id}");
            signGo.transform.SetParent(_galleryRoot.transform, false);
            float frontDir = pos.z >= 0f ? -1f : 1f;
            signGo.transform.position = new Vector3(pos.x, 0.85f, pos.z + frontDir * 5.2f);
            signGo.transform.rotation = pos.z >= 0f ? Quaternion.identity : Quaternion.Euler(0f, 180f, 0f);

            var tm = signGo.AddComponent<TextMesh>();
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontSize = 42;
            tm.characterSize = 0.055f;
            tm.color = new Color(0.88f, 0.96f, 1.0f);
            tm.text = $"{def.DisplayName}\n[{def.Archetype}]";
        }

        private void BuildControlSignboard()
        {
            var board = new GameObject("Gallery_ControlsSign");
            board.transform.SetParent(_galleryRoot.transform, false);
            board.transform.position = new Vector3(0f, 2.4f, 6.2f);

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(board.transform, false);
            bg.transform.localScale = new Vector3(5.8f, 1.8f, 1f);
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var mat = new Material(unlit) { color = new Color(0.04f, 0.07f, 0.13f, 0.92f) };
            _createdMaterials.Add(mat);
            var bgMr = bg.GetComponent<MeshRenderer>();
            bgMr.shadowCastingMode = ShadowCastingMode.Off;
            bgMr.sharedMaterial = mat;

            var textGo = new GameObject("SignText");
            textGo.transform.SetParent(board.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, -0.02f);
            textGo.transform.localScale = Vector3.one * 0.015f;
            var tm = textGo.AddComponent<TextMesh>();
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontSize = 36;
            tm.color = new Color(0.85f, 0.96f, 1.0f);
            tm.text =
                "VEHICLE GALLERY  &  CAMERA TUNER\n" +
                "Board / Exit: Left Grip (Desktop: F)\n" +
                "Toggle 1P Cockpit / 3P Chase Camera: Right B (Desktop: C)\n" +
                "Adjust Height & Distance (Auto-Saved): Hold Left X + Sticks (Desktop: I/K & J/L)\n" +
                "Reset Camera Offset: Hold Left X + Right A (Desktop: 0)";
        }

        private void BuildLighting()
        {
            Light[] lights = FindObjectsByType<Light>(FindObjectsSortMode.None);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].type == LightType.Directional)
                {
                    lights[i].color = new Color(1.0f, 0.98f, 0.94f);
                    lights[i].intensity = 1.35f;
                    lights[i].transform.rotation = Quaternion.Euler(46f, -35f, 0f);
                    return;
                }
            }
        }

        private static void ApplyShowroomCameraSky()
        {
            Camera[] cams = FindObjectsByType<Camera>(FindObjectsSortMode.None);
            for (int i = 0; i < cams.Length; i++)
            {
                if (cams[i] == null || cams[i].targetTexture != null) continue;
                cams[i].clearFlags = CameraClearFlags.SolidColor;
                cams[i].backgroundColor = new Color(0.45f, 0.62f, 0.80f, 1f);
            }
        }

        private static Texture2D CreateGridTexture()
        {
            const int sz = 128;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, mipChain: true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color baseCol = new Color(0.36f, 0.40f, 0.45f, 1f);
            Color lineCol = new Color(0.50f, 0.56f, 0.64f, 1f);
            var pixels = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    bool edge = x < 3 || y < 3;
                    pixels[y * sz + x] = edge ? lineCol : baseCol;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private void OnDestroy()
        {
            CloseGallery();
        }
    }
}
