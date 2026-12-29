using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

// One synchronous sample: convex approximations of the visible head and helmet
// against the individual prop meshes, with no trigger volumes or player capsule.
public static class VisualClearanceProbe
{
    public const string Header = "head_depth_m,helmet_depth_m";

    public static string Measure(GameObject player, GameObject item, string task)
    {
        var visual = player.transform.Find("CharacterAppearance");
        Assert.IsTrue(visual && item, player.name + " / " + task);
        var probes = new List<GameObject>();
        var meshes = new List<Mesh>();
        var heads = new List<MeshCollider>();
        var helmets = new List<MeshCollider>();
        var props = new List<MeshCollider>();
        try
        {
            foreach (var renderer in visual.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || renderer.forceRenderingOff) continue;
                string name = renderer.name.ToLowerInvariant();
                bool helmet = name.Contains("topi") || name.Contains("helm") || name.Contains("hat");
                if (!helmet && !name.Contains("kepala") && !name.Contains("head")) continue;
                Mesh mesh;
                if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    mesh = new Mesh();
                    meshes.Add(mesh);
                    // BakeMesh(false) includes the imported scale. Only rotate and translate once.
                    skin.BakeMesh(mesh);
                    var t = skin.transform;
                    mesh.vertices = mesh.vertices.Select(p => t.position + t.rotation * p).ToArray();
                    mesh.RecalculateBounds();
                }
                else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh)
                {
                    mesh = ChairBinCarryTests.CopyWorldMesh(filter);
                    meshes.Add(mesh);
                }
                else continue;
                (helmet ? helmets : heads).Add(ChairBinCarryTests.CreateProbe(renderer.name, mesh, true, probes));
            }
            foreach (var r in item.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || r.forceRenderingOff) continue;
                if (r is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    var baked = new Mesh();
                    meshes.Add(baked);
                    skin.BakeMesh(baked);
                    var tr = skin.transform;
                    baked.vertices = baked.vertices.Select(p => tr.position + tr.rotation * p).ToArray();
                    baked.RecalculateBounds();
                    props.Add(ChairBinCarryTests.CreateProbe(r.name, baked, false, probes));
                    continue;
                }
                if (!(r is MeshRenderer)) continue;
                var filter = r.GetComponent<MeshFilter>();
                Assert.IsTrue(filter && filter.sharedMesh, task + " missing mesh: " + r.name);
                var mesh = ChairBinCarryTests.CopyWorldMesh(filter);
                meshes.Add(mesh);
                Assert.GreaterOrEqual(mesh.triangles.Length, 3, task + " no triangles: " + r.name);
                props.Add(ChairBinCarryTests.CreateProbe(filter.name, mesh, false, probes));
            }
            Assert.IsNotEmpty(heads, player.name + " head");
            Assert.IsNotEmpty(helmets, player.name + " helmet");
            Assert.IsNotEmpty(props, task + " prop geometry");
            Physics.SyncTransforms();
            float Depth(List<MeshCollider> parts)
            {
                float maximum = 0;
                foreach (var part in parts)
                foreach (var prop in props)
                    if (part.bounds.Intersects(prop.bounds) && Physics.ComputePenetration(
                        part, part.transform.position, part.transform.rotation,
                        prop, prop.transform.position, prop.transform.rotation, out _, out float depth))
                        maximum = Mathf.Max(maximum, depth);
                return maximum;
            }
            return System.FormattableString.Invariant($"{Depth(heads):R},{Depth(helmets):R}");
        }
        finally
        {
            foreach (var probe in probes) Object.DestroyImmediate(probe);
            foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
        }
    }
}
