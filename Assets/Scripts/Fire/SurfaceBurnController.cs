using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
public class SurfaceBurnController : MonoBehaviour
{
    [Range(0f, 1f)] public float burnAmount;
    public Texture2D burnTexture;
    [Min(0.1f)] public float textureSize = 3f;
    [Tooltip("Leave scorch marks along this GameObject's path.")]
    public bool localBurn;
    [Min(0.1f)] public float radius = 2f;
    [Tooltip("In Play Mode, drag with the left mouse button to move a local burn at the current height.")]
    public bool dragInGame;
    [SerializeField] private Shader overlayShader;
    [Tooltip("Apply scorch marks to scene meshes, including props spawned during play.")]
    public bool includeAllObjects = true;
    public bool followFires = true;
    [SerializeField] private MeshFilter[] surfaces;

    private Material overlay;
    private readonly List<MeshRenderer> targets = new List<MeshRenderer>();
    private readonly List<ParticleSystem> fireEffects = new List<ParticleSystem>();
    private readonly List<Fire> fires = new List<Fire>();
    private readonly Dictionary<MeshRenderer, Dictionary<Vector3Int, (Matrix4x4 pose, Vector3 center)>> marks =
        new Dictionary<MeshRenderer, Dictionary<Vector3Int, (Matrix4x4, Vector3)>>();
    private MaterialPropertyBlock properties;
    private Vector3? lastPosition;
    private float gridSize;
    private float nextScan;
    private float nextHeat;
    private bool scannedAll;

    private void OnEnable()
    {
        nextScan = nextHeat = 0;
        targets.Clear();
    }

    private void ScanScene()
    {
        targets.Clear();
        fires.Clear();
        fireEffects.Clear();
        scannedAll = includeAllObjects;
        if (!includeAllObjects && surfaces != null)
            foreach (var mesh in surfaces)
                if (mesh && mesh.TryGetComponent<MeshRenderer>(out var renderer))
                    targets.Add(renderer);

        foreach (var root in gameObject.scene.GetRootGameObjects())
        {
            if (includeAllObjects)
                targets.AddRange(root.GetComponentsInChildren<MeshRenderer>(true));
            if (!Application.isPlaying || !followFires)
                continue;

            fires.AddRange(root.GetComponentsInChildren<Fire>(true));
            // The office also has standalone particle fires with no gameplay component.
            if (root.name == "Fires")
                foreach (var effect in root.GetComponentsInChildren<ParticleSystem>(true))
                    if (effect.transform.parent == root.transform && !effect.GetComponentInParent<Fire>())
                        fireEffects.Add(effect);
        }
    }

    [ContextMenu("Clear Burn Trail")]
    public void ClearBurnTrail()
    {
        marks.Clear();
        lastPosition = null;
        gridSize = 0;
    }

    private void RecordTrail(Vector3 position)
    {
        // Keep one mark per cell so revisiting a spot does not add more draw calls.
        if (gridSize == 0)
            gridSize = Mathf.Max(0.05f, Mathf.Min(radius, textureSize * 0.5f) * 0.35f);

        Vector3 start = lastPosition ?? position;
        int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, position) / gridSize));
        for (int i = 1; i <= steps; i++)
        {
            Vector3 point = Vector3.Lerp(start, position, (float)i / steps);
            Stamp(point);
        }
        lastPosition = position;
    }

    private void Stamp(Vector3 center)
    {
        foreach (var renderer in targets)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                renderer.forceRenderingOff || renderer.bounds.SqrDistance(center) > radius * radius)
                continue;

            if (!marks.TryGetValue(renderer, out var stamps))
            {
                stamps = new Dictionary<Vector3Int, (Matrix4x4, Vector3)>();
                marks.Add(renderer, stamps);
            }

            // Store the contact in the object's original pose, including its rotation.
            var pose = renderer.transform.localToWorldMatrix;
            var local = renderer.transform.InverseTransformPoint(center);
            var key = Vector3Int.RoundToInt(Vector3.Scale(local, renderer.transform.lossyScale) / gridSize);
            stamps.TryAdd(key, (pose, center));
        }
    }

    private void LateUpdate()
    {
        if (Application.isPlaying && localBurn && dragInGame && Input.GetMouseButton(0))
        {
            var camera = Camera.main;
            if (camera)
            {
                var ray = camera.ScreenPointToRay(Input.mousePosition);
                var plane = new Plane(Vector3.up, transform.position);
                if (plane.Raycast(ray, out float distance))
                {
                    if (Input.GetMouseButtonDown(0))
                        lastPosition = null;
                    transform.position = ray.GetPoint(distance);
                }
            }
        }

        if (burnAmount <= 0 || !burnTexture || !overlayShader)
        {
            lastPosition = null;
            return;
        }

        if (!overlay)
            overlay = new Material(overlayShader) { hideFlags = HideFlags.HideAndDontSave };
        if (properties == null)
            properties = new MaterialPropertyBlock();

        overlay.SetTexture("_BurnTex", burnTexture);
        overlay.SetFloat("_Amount", Mathf.Clamp01(burnAmount));
        overlay.SetFloat("_Size", Mathf.Max(0.1f, textureSize));
        overlay.SetFloat("_Radius", localBurn ? Mathf.Max(0.1f, radius) : 0f);
        if (targets.Count == 0 || scannedAll != includeAllObjects || Time.realtimeSinceStartup >= nextScan)
        {
            ScanScene();
            nextScan = Time.realtimeSinceStartup + 1f;
        }

        if (localBurn)
        {
            RecordTrail(transform.position);
            if (Application.isPlaying && followFires && Time.time >= nextHeat)
            {
                nextHeat = Time.time + 0.15f;
                foreach (var fire in fires)
                    if (fire && fire.isActiveAndEnabled && fire.GetIntensity() > 0)
                        Stamp(fire.transform.position);
                foreach (var effect in fireEffects)
                {
                    // The root has no emission. RedFire and YellowFire emit below it.
                    if (effect && effect.gameObject.activeInHierarchy && effect.IsAlive(true))
                        Stamp(effect.transform.position);
                }
            }
        }
        else
            lastPosition = null;

        foreach (var renderer in targets)
        {
            if (!renderer || !renderer.gameObject.activeInHierarchy || !renderer.enabled || renderer.forceRenderingOff)
                continue;
            if (!renderer.TryGetComponent<MeshFilter>(out var surface) || !surface.sharedMesh)
                continue;

            if (!localBurn)
            {
                DrawSurface(surface, surface.transform.localToWorldMatrix, transform.position);
                continue;
            }

            if (marks.TryGetValue(renderer, out var stamps))
                foreach (var stamp in stamps.Values)
                    DrawSurface(surface, stamp.pose, stamp.center);
        }
    }

    private void DrawSurface(MeshFilter surface, Matrix4x4 pose, Vector3 center)
    {
        properties.SetMatrix("_BurnPose", pose);
        properties.SetMatrix("_BurnNormal", pose.inverse.transpose);
        properties.SetVector("_Center", center);
        var mesh = surface.sharedMesh;
        for (int i = 0; i < mesh.subMeshCount; i++)
            Graphics.DrawMesh(mesh, surface.transform.localToWorldMatrix, overlay,
                surface.gameObject.layer, null, i, properties, ShadowCastingMode.Off, false);
    }

    private void OnDisable()
    {
        ClearBurnTrail();
        if (Application.isPlaying)
            Destroy(overlay);
        else
            DestroyImmediate(overlay);
        overlay = null;
    }
}
