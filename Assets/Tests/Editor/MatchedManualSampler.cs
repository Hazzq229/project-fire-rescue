using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

// Sample between two measurements of the same simulation frame. Restore before yielding.
public sealed class MatchedManualSampler
{
    const string Folder = "Assets/Tests/Editor/ManualProof/";
    readonly Transform visual;
    readonly AnimationClip clip;
    readonly Transform[] joints;
    readonly Quaternion[] saved;
    readonly System.Action syncHead;
    readonly Transform neck;
    readonly Vector3 restNeck;
    Vector3 adaptiveNeck;
    bool applied;

    public MatchedManualSampler(Transform playerRoot, string caseName)
    {
        var head = playerRoot.GetComponentsInChildren<Component>().FirstOrDefault(c=>c && c.GetType().Name=="CharacterRigidHeadFollower");
        if (head) syncHead = (System.Action)System.Delegate.CreateDelegate(typeof(System.Action),head,"SyncPose");
        visual = playerRoot.Find("CharacterAppearance");
        Assert.IsTrue(visual, playerRoot.name);
        if (caseName.Contains("_Badak"))
        {
            // Capture the neck pivot before pickup and exclude the procedural brace.
            neck = visual.GetComponentsInChildren<Transform>().Single(t=>t.name=="spine.004");
            restNeck = neck.localPosition;
        }
        var source = AssetDatabase.LoadAssetAtPath<AnimationClip>(Folder + caseName + ".anim");
        Assert.IsTrue(source, caseName);
        bool matched = caseName.Contains("_Box") || caseName.StartsWith("Rubah_Badak");
        clip = matched ? MatchedClip(source) : source;
        Assert.AreEqual(24f, clip.frameRate, caseName);

        // Only rotation curves are reversible with this snapshot.
        var bindings = AnimationUtility.GetCurveBindings(clip);
        Assert.IsTrue(bindings.All(b => b.type == typeof(Transform) &&
            b.propertyName.StartsWith("m_LocalRotation.")), caseName);
        Assert.IsEmpty(AnimationUtility.GetObjectReferenceCurveBindings(clip), caseName);
        joints = bindings.Select(b => b.path).Distinct().Select(path => visual.Find(path)).ToArray();
        Assert.AreEqual(15, joints.Length, caseName);
        Assert.IsTrue(joints.All(joint => joint && joint != visual), caseName);
        saved = new Quaternion[joints.Length];
    }

#pragma warning disable 0649
    [System.Serializable] class PoseKeys { public Joint[] channels; }
    [System.Serializable] class Joint { public string joint; public float[] rotation; }
#pragma warning restore 0649

    // Only the reauthored FK rotations change. There is no live fitting to the sampled targets.
    static AnimationClip MatchedClip(AnimationClip source)
    {
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(Folder + "Matched/" + source.name + ".json");
        Assert.IsTrue(asset, source.name);
        var keys = JsonUtility.FromJson<PoseKeys>(asset.text).channels.ToDictionary(c => c.joint);
        // Unity hierarchy names may contain '|' (invalid in Windows file names).
        string JointName(string path) => path.Substring(path.LastIndexOf('/') + 1);
        var bindings = AnimationUtility.GetCurveBindings(source)
            .Where(b => keys.ContainsKey(JointName(b.path))).ToArray();
        Assert.AreEqual(source.name.Contains("_Box") ? 8 : 14, keys.Count, source.name);
        Assert.AreEqual(keys.Count * 4, bindings.Length, source.name);
        var curves = new AnimationCurve[bindings.Length];
        int frames = 1 + Mathf.RoundToInt(source.length * source.frameRate);
        for (int i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            var values = keys[JointName(binding.path)].rotation;
            Assert.AreEqual(frames * 4, values.Length);
            int axis = "xyzw".IndexOf(binding.propertyName.Last());
            Assert.GreaterOrEqual(axis, 0);
            curves[i] = new AnimationCurve();
            for (int f = 0; f < frames; f++)
                curves[i].AddKey(f / source.frameRate, values[f * 4 + axis]);
        }
        var copy = Object.Instantiate(source);
        copy.hideFlags = HideFlags.DontSaveInEditor;
        AnimationUtility.SetEditorCurves(copy, bindings, curves);
        copy.EnsureQuaternionContinuity();
        return copy;
    }

    public void Apply(float frame)
    {
        if (!applied)
        {
            for (int i = 0; i < joints.Length; i++)
                saved[i] = joints[i].localRotation;
            if (neck)
            {
                adaptiveNeck = neck.localPosition;
                neck.localPosition = restNeck;
            }
            applied = true;
        }

        float time = Mathf.Clamp((frame - 1f) / clip.frameRate, 0f, clip.length);
        clip.SampleAnimation(visual.gameObject, time);
        syncHead?.Invoke();
    }

    public void Restore()
    {
        if (!applied) return;
        for (int i = 0; i < joints.Length; i++)
            joints[i].localRotation = saved[i];
        syncHead?.Invoke();
        if (neck) neck.localPosition = adaptiveNeck;
        applied = false;
    }
}
