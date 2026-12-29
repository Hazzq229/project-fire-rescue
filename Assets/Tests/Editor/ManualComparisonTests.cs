using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

// Sampling is confined to the Editor test assembly. No Animator or scene asset is saved.
public class ManualComparisonTests
{
    const string Folder = "Assets/Tests/Editor/ManualProof/";
    const string Output = "Logs/BabIII_Rev10/";
    const string Scene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
#pragma warning disable 0649
    [Serializable] class Library { public int fps; public Cycle[] clips; }
    [Serializable] class Cycle
    {
        public string name;
        public int contactStart,contactEnd,last,activeL,activeR;
        public float[] left,right;
        public float topAboveGrip,offsetX,offsetY,offsetZ;
        public Key[] keys;
    }
    [Serializable] class Key { public int f; public float dx,dy,dz; public Joint[] bones; }
    [Serializable] class Joint { public string bone; public float x,y,z,w; }
#pragma warning restore 0649
    static Library Read()
    {
        var lib = JsonUtility.FromJson<Library>(File.ReadAllText(Folder+"manual.json"));
        Assert.AreEqual(24,lib.fps);
        Assert.AreEqual(18,lib.clips.Select(c=>c.name).Distinct().Count());
        return lib;
    }
    static Transform Bone(Transform root,string name) =>
        root.GetComponentsInChildren<Transform>(true).Single(t=>t.name==name);
    static float Pitch(Transform player,Transform chest)
    {
        var up=player.InverseTransformDirection(chest.up);
        return Mathf.Atan2(-up.z,up.y)*Mathf.Rad2Deg;
    }
    static Vector3 Point(float[] a) => new Vector3(a[0],a[1],a[2]);
    static Vector3 Shift(Key k) => new Vector3(k.dx,k.dy,k.dz);
    static int Marker(Cycle c)
    {
        if(c.name.EndsWith("_Lamp")) return 15;
        if(c.name.EndsWith("_Door")) return 22;
        return c.name.Contains("_Hose")?40:25;
    }
    static AnimationClip Build(Cycle c,int fps, Transform root)
    {
        Assert.AreEqual(c.last,c.keys.Length,c.name);
        var clip=new AnimationClip{name=c.name,frameRate=fps};
        var binds=new List<EditorCurveBinding>();
        var curves=new List<AnimationCurve>();
        foreach(var joint in c.keys[0].bones)
        {
            var path=AnimationUtility.CalculateTransformPath(Bone(root,joint.bone),root);
            var channels=new[]{new AnimationCurve(),new AnimationCurve(),new AnimationCurve(),new AnimationCurve()};
            Quaternion previous=Quaternion.identity;
            int index=0;
            foreach(var key in c.keys)
            {
                Assert.AreEqual(++index,key.f);
                var b=key.bones.Single(x=>x.bone==joint.bone);
                var q=new Quaternion(b.x,b.y,b.z,b.w);
                Assert.That(Quaternion.Dot(q,q),Is.EqualTo(1f).Within(.0001f));
                var sign=Quaternion.Dot(previous,q)<0?-1f:1f;
                for(int axis=0;axis<4;axis++)
                {
                    q[axis]*=sign;
                    channels[axis].AddKey((key.f-1)/(float)fps,q[axis]);
                }
                previous=q;
            }
            for(int i=0;i<4;i++)
            {
                binds.Add(EditorCurveBinding.FloatCurve(path,typeof(Transform),"m_LocalRotation."+"xyzw"[i]));
                curves.Add(channels[i]);
            }
        }
        AnimationUtility.SetEditorCurves(clip,binds.ToArray(),curves.ToArray());
        clip.EnsureQuaternionContinuity();
        return clip;
    }

    public static string[] Import()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Assert.AreEqual(Scene,scene.path);
        Assert.IsFalse(scene.isDirty || Application.isPlaying);
        var npc=GameObject.Find("Adaptive Animation System").GetComponents<MonoBehaviour>()
            .Single(c=>c.GetType().Name=="DemoRoom2NpcController");
        var links=new SerializedObject(npc);
        var lib=Read();
        var rows=new List<string>{"name,guid,local_id,duration_s,bindings"};
        foreach(var c in lib.clips)
        {
            var player=(Transform)links.FindProperty(c.name.StartsWith("Rubah")?"player1":"player2").objectReferenceValue;
            var root=player.Find("CharacterAppearance");
            var path=Folder+c.name+".anim";
            if(!File.Exists(path)) AssetDatabase.CreateAsset(Build(c,lib.fps,root),path);
            var saved=AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.AreEqual(c.name,saved.name);
            Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(saved,out string guid,out long id));
            rows.Add(FormattableString.Invariant($"{c.name},{guid},{id},{saved.length:F6},{AnimationUtility.GetCurveBindings(saved).Length}"));
        }
        Directory.CreateDirectory(Output);
        File.WriteAllLines(Output+"manual_inventory.csv",rows);
        return rows.ToArray();
    }

    [UnityTearDown]
    public IEnumerator Close()
    {
        if(Application.isPlaying) yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator SampleAllRoles()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        for(int i=0;i<12;i++)yield return null;
        var lib=Read();
        var rows=new List<string>{"name,frame,required,pitch_deg,change_deg,left_m,right_m,standing_left_m,standing_right_m"};
        var origins=new List<string>{"name,x_m,y_m,z_m,calX_m,calY_m,calZ_m"};
        var swap=new List<string>{"case,source,frame,pitch_deg,left_m,right_m"};
        foreach(var c in lib.clips)
        {
            var player=GameObject.Find(c.name.StartsWith("Rubah")?"Player1":"Player2").transform;
            var root=player.Find("CharacterAppearance");
            var chest=Bone(root,"spine.003");
            var left=Bone(root,"hand.L");
            var right=Bone(root,"hand.R");
            var clip=AssetDatabase.LoadAssetAtPath<AnimationClip>(Folder+c.name+".anim");
            Assert.NotNull(clip);
            Assert.That(clip.length,Is.EqualTo((c.last-1)/24f).Within(.0001f));
            var joints=c.keys[0].bones.ToDictionary(b=>b.bone,b=>Bone(root,b.bone));
            var saved=joints.ToDictionary(k=>k.Key,k=>k.Value.localRotation);
            Vector3 Local(Vector3 point)=>Quaternion.Inverse(player.rotation)*(point-player.position);
            // Independent calibration frame from the uncorrected stationary grip in the
            // authoring rig. This fixed pelvis origin is shared by all tasks per actor.
            var origin=Local(Bone(root,"spine").position);
            var reference=c.name.StartsWith("Rubah")
                ? new Vector3(-.046740f,.1316866f,.0167124f)
                : new Vector3(-.044970f,.1136435f,.0212107f);
            origins.Add(FormattableString.Invariant($"{c.name},{origin.x:R},{origin.y:R},{origin.z:R},{reference.x:R},{reference.y:R},{reference.z:R}"));
            string Errors(Key key, bool aligned=true)
            {
                var shift=Shift(key);
                string Distance(Vector3 pt,float[] tgt) => Vector3.Distance(pt+(aligned?reference-origin:Vector3.zero),Point(tgt)+shift).ToString("F7",CultureInfo.InvariantCulture);
                return (c.activeL!=0?Distance(Local(left.position),c.left):"")+","+(c.activeR!=0?Distance(Local(right.TransformPoint(new Vector3(c.offsetX,c.offsetY,c.offsetZ))),c.right):"");
            }
            try
            {
                float idle=0;
                foreach(var k in c.keys)
                {
                    clip.SampleAnimation(root.gameObject,(k.f-1)/24f);
                    foreach(var b in k.bones)
                    {
                        var q=new Quaternion(b.x,b.y,b.z,b.w);
                        Assert.That(Mathf.Abs(Quaternion.Dot(q,joints[b.bone].localRotation)),Is.GreaterThan(.99999f),c.name+" "+b.bone);
                    }
                    float a=Pitch(player,chest);
                    Assert.IsFalse(float.IsNaN(a)||float.IsInfinity(a));
                    if(k.f==1)idle=a;
                    var on=k.f>=c.contactStart&&k.f<=c.contactEnd;
                    rows.Add(FormattableString.Invariant($"{c.name},{k.f},{(on?1:0)},{a:F5},{a-idle:F5},")+Errors(k)+","+Errors(k,false));
                }
                // Transfer source rotations by joint name at homologous contact poses. Keep
                // target anatomy and intended grip positions fixed. No IK or target fitting.
                var sample=c.keys[Marker(c)-1];
                foreach(var source in lib.clips)
                {
                    foreach(var b in source.keys[Marker(source)-1].bones)
                        joints[b.bone].localRotation=new Quaternion(b.x,b.y,b.z,b.w);
                    swap.Add(FormattableString.Invariant($"{c.name},{source.name},{Marker(source)},{Pitch(player,chest):F5},")+Errors(sample));
                }
            }
            finally { foreach(var pair in saved)joints[pair.Key].localRotation=pair.Value; }
        }
        Directory.CreateDirectory(Output);
        File.WriteAllLines(Output+"manual_samples.csv",rows);
        File.WriteAllLines(Output+"transfer.csv",swap);
        File.WriteAllLines(Output+"origins.csv",origins);
    }
    // Camera.Render can reuse the GPU skin from the first render of the frame.
    // Bake the sampled character explicitly for both exposures. BakeMesh includes
    // transform scale, hence the temporary renderer uses unit world scale.
    public static void Expose(Transform[] roots,Vector3 center,Vector3 camera,float size,string label)
    {
        var skins=roots.SelectMany(root=>root.GetComponentsInChildren<SkinnedMeshRenderer>()).Where(v=>v.enabled && !v.forceRenderingOff).ToArray();
        var frozen=new List<GameObject>();
        var meshes=new List<Mesh>();
        try
        {
            foreach(var skin in skins)
            {
                var copy=new GameObject("Sample "+skin.name);
                frozen.Add(copy);
                copy.layer=skin.gameObject.layer;
                copy.transform.SetPositionAndRotation(skin.transform.position,skin.transform.rotation);
                var mesh=new Mesh();
                meshes.Add(mesh);
                skin.BakeMesh(mesh);
                mesh.RecalculateBounds();
                copy.AddComponent<MeshFilter>().sharedMesh=mesh;
                var renderer=copy.AddComponent<MeshRenderer>();
                renderer.sharedMaterials=skin.sharedMaterials;
                var block=new MaterialPropertyBlock();
                skin.GetPropertyBlock(block);
                renderer.SetPropertyBlock(block);
                skin.forceRenderingOff=true;
            }
            Assert.Greater(skins.Length,0);
            Photo(center,camera,size,label);
        }
        finally
        {
            foreach(var obj in frozen){obj.SetActive(false);UnityEngine.Object.Destroy(obj);}
            foreach(var mesh in meshes) UnityEngine.Object.Destroy(mesh);
            foreach(var skin in skins) skin.forceRenderingOff=false;
        }
    }
    static void Photo(Vector3 center, Vector3 camera,float size,string label)
    {
        var go=new GameObject("Test camera");
        var cam=go.AddComponent<Camera>();
        cam.enabled=false;
        var rt=RenderTexture.GetTemporary(720,560,24);
        var old=RenderTexture.active;
        var img=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        try
        {
            cam.clearFlags=CameraClearFlags.SolidColor;
            cam.backgroundColor=new Color(.82f,.87f,.89f);
            cam.farClipPlane=camera.magnitude+1.85f;
            cam.nearClipPlane=Mathf.Max(.03f,camera.magnitude-1.4f);
            cam.targetTexture=rt;
            cam.orthographic=true;
            cam.orthographicSize=size;
            go.transform.position=center+camera;
            go.transform.LookAt(center);
            cam.Render();
            RenderTexture.active=rt;
            img.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);
            img.Apply();
            Directory.CreateDirectory("Logs/MatchedInteraction/Technical/poses");
            File.WriteAllBytes("Logs/MatchedInteraction/Technical/poses/"+label+".png",img.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active=old;
            cam.targetTexture=null;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(img);
            UnityEngine.Object.Destroy(go);
        }
    }
}
