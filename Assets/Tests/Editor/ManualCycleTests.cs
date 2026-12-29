using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

// Editor-only fixture. Never binds the comparison to a controller or a prefab.
public class ManualCycleTests
{
    const string Folder = "Assets/Tests/Editor/U02Proof/";
    const string Output = "Temp/ManualCycleU02";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
#pragma warning disable 0649
    [Serializable] class Library { public int fps; public Cycle[] clips; }
    [Serializable] class Cycle
    {
        public string name;
        public int contactStart, holdStart, carryStart, lowerStart, contactEnd, release, last;
        public Key[] keys;
    }
    [Serializable] class Key { public int f; public float dx,dy,dz; public Joint[] bones; }
    [Serializable] class Joint { public string bone; public float x,y,z,w; }
#pragma warning restore 0649

    static Library Read()
    {
        var lib = JsonUtility.FromJson<Library>(File.ReadAllText(Folder + "manual.json"));
        Assert.AreEqual(24,lib.fps);
        Assert.AreEqual(4,lib.clips.Select(c=>c.name).Distinct().Count());
        return lib;
    }

    static AnimationClip Build(Cycle c, int fps, Func<string,string> path)
    {
        Assert.AreEqual(85,c.keys.Length);
        var result = new AnimationClip { name = c.name, frameRate = fps };
        foreach(var joint in c.keys[0].bones)
        {
            string binding = path(joint.bone);
            var channels = new[]{ new AnimationCurve(),new AnimationCurve(),new AnimationCurve(),new AnimationCurve() };
            Quaternion previous = Quaternion.identity;
            int frame = 0;
            foreach(var key in c.keys)
            {
                Assert.AreEqual(++frame,key.f);
                var bone = key.bones.Single(b=>b.bone==joint.bone);
                var q = new Quaternion(bone.x,bone.y,bone.z,bone.w);
                Assert.That(Quaternion.Dot(q,q),Is.EqualTo(1f).Within(.0001f));
                float sign = Quaternion.Dot(q, previous) < 0 ? -1 : 1;
                for(int j=0;j<4;j++)
                {
                    q[j] *= sign;
                    channels[j].AddKey((frame-1)/(float)fps,q[j]);
                }
                previous = q;
            }
            for(int i=0;i<4;i++)
                result.SetCurve(binding,typeof(Transform),"localRotation."+"xyzw"[i],channels[i]);
        }
        result.EnsureQuaternionContinuity();
        return result;
    }

    // Creates separate preview assets on explicit request only. Existing clips are never overwritten.
    public static void CreatePreviewClips()
    {
        var lib = Read();
        foreach(var c in lib.clips)
        {
            string dest = Folder+c.name+".anim";
            if(File.Exists(dest)) continue;
            var source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/Animations/AdaptiveAnimationSystem/DemoDoor/"+c.name.Replace("Cycle","Hold")+".anim");
            var paths = AnimationUtility.GetCurveBindings(source).Select(b=>b.path).Distinct().ToArray();
            var clip = Build(c,lib.fps,n=>paths.Single(p=>p.EndsWith("/"+n,StringComparison.Ordinal)));
            AssetDatabase.CreateAsset(clip,dest);
        }
    }

    static string Phase(Cycle c,int f) => f<c.contactStart?"reach":f<c.holdStart?"lift":
        f<c.carryStart?"hold":f<c.lowerStart?"carry":f<=c.contactEnd?"lower":f<71?"release":"recover";

    static IEnumerator Wait(float seconds)
    {
        for(float until=Time.time+seconds;Time.time<until;) yield return null;
    }
    static Component Find(GameObject obj,string name) =>
        obj.GetComponentsInChildren<Component>(true).Single(c=>c && c.GetType().Name==name);
    static void Place(GameObject obj, Vector3 pos,Quaternion rotation)
    {
        var body = obj.GetComponent<Rigidbody>();
        obj.transform.SetPositionAndRotation(pos,rotation);
        body.position=pos; body.rotation=rotation;
        if(!body.isKinematic) body.velocity=body.angularVelocity=Vector3.zero;
        Physics.SyncTransforms();
    }

    [UnityTearDown]
    public IEnumerator Close()
    {
        if(Application.isPlaying) yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator SampleAllPhases()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        yield return Wait(.5f);
        Directory.CreateDirectory(Output);
        var lib=Read();
        var toggle=Find(GameObject.Find("Adaptive Animation System"),"ProceduralLayerDemoToggle");
        toggle.GetType().GetMethod("SetProceduralEnabled").Invoke(toggle,new object[]{false});
        var rows=new List<string>{"clip,frame,seconds,phase,required,left_m,right_m,left_x,left_y,left_z,right_x,right_y,right_z,targetL_x,targetL_y,targetL_z,targetR_x,targetR_y,targetR_z"};
        foreach(var c in lib.clips)
        {
            var player=GameObject.Find(c.name.StartsWith("Rubah")?"Player1":"Player2");
            var box=GameObject.Find(c.name.Contains("15kg")?"Demo_Box_Blue":"Demo_Box_Red");
            var home=box.transform.position;
            var original=box.transform.rotation;
            var provider=Find(box,"BoxGripProvider");
            var actor=Find(player,"InteractionController");
            var item=Find(box,"Liftable");
            var visual=player.transform.Find("CharacterAppearance");
            var parts=visual.GetComponentsInChildren<Transform>(true);
            Transform Bone(string n)=>parts.Single(t=>t.name==n);
            Place(player,new Vector3(-10.1f,.68f,-.4f),Quaternion.identity);
            Place(box,new Vector3(-10.1f,home.y+.03f,.35f),Quaternion.identity);
            yield return Wait(.2f);
            actor.GetType().GetMethod("PickUpObject",Flags).Invoke(actor,new object[]{item});
            yield return Wait(1.2f);
            Assert.AreSame(item,actor.GetType().GetProperty("HeldObject",Flags).GetValue(actor));
            Assert.IsFalse(((Behaviour)Find(player,"HeldObjectGripController")).enabled);
            Assert.IsFalse(((Behaviour)Find(player,"HeldObjectBodyLeanController")).enabled);
            var method=provider.GetType().GetMethods().Single(m=>m.Name=="TryGetGripPoints" && m.GetParameters().Length==2);
            var pts=new object[]{Vector3.zero,Vector3.zero};
            Assert.IsTrue((bool)method.Invoke(provider,pts));
            var a=(Vector3)pts[0];var b=(Vector3)pts[1];
            if(player.transform.InverseTransformPoint(a).x>player.transform.InverseTransformPoint(b).x) (a,b)=(b,a);
            var left=Bone("hand.L");var right=Bone("hand.R");
            var fk=Build(c,lib.fps,n=>AnimationUtility.CalculateTransformPath(Bone(n),visual));
            var reference=box.transform.position;
            var preview=AssetDatabase.LoadAssetAtPath<AnimationClip>(Folder+c.name+".anim");
            Assert.NotNull(preview);
            Assert.AreEqual(3.5f,preview.length,.001f);
            var channels=AnimationUtility.GetCurveBindings(preview);
            Assert.AreEqual(60,channels.Length);
            foreach(var binding in channels)
            {
                string joint=binding.path.Split('/').Last();
                int axis="xyzw".IndexOf(binding.propertyName.Last());
                var curve=AnimationUtility.GetEditorCurve(preview,binding);
                for(int i=0;i<c.keys.Length;i++)
                {
                    var j=c.keys[i].bones.Single(x=>x.bone==joint);
                    float expected=new Quaternion(j.x,j.y,j.z,j.w)[axis];
                    Assert.AreEqual(Mathf.Abs(expected),Mathf.Abs(curve.Evaluate(i/(float)lib.fps)),.0001f);
                }
            }
            // Offline sampling in one frame. Grip motion is a pre-authored path relative to the
            // measured box pose, never driven by the animated hand. No physics step during sampling.
            foreach(var k in c.keys)
            {
                var seconds=(k.f-1)/(float)lib.fps;
                fk.SampleAnimation(visual.gameObject,seconds);
                var shift=player.transform.TransformDirection(new Vector3(k.dx,k.dy,k.dz));
                box.transform.position=reference+shift;
                var l=left.position;var r=right.position;
                var gl=a+shift;var gr=b+shift;
                float dl=Vector3.Distance(l,gl),dr=Vector3.Distance(r,gr);
                Assert.IsTrue(dl>=0 && dl<float.PositiveInfinity && dr>=0 && dr<float.PositiveInfinity);
                int contact=k.f>=c.contactStart && k.f<=c.contactEnd?1:0;
                rows.Add(FormattableString.Invariant($"{c.name},{k.f},{seconds:F6},{Phase(c,k.f)},{contact},{dl:F6},{dr:F6},{l.x:R},{l.y:R},{l.z:R},{r.x:R},{r.y:R},{r.z:R},{gl.x:R},{gl.y:R},{gl.z:R},{gr.x:R},{gr.y:R},{gr.z:R}"));
                if(new[]{1,9,15,25,45,61,65,69,85}.Contains(k.f)) Capture(player.transform,c.name+"_"+k.f);
            }
            box.transform.position=reference;
            UnityEngine.Object.Destroy(fk);
            actor.GetType().GetMethod("ReleaseHeldObject",Flags).Invoke(actor,null);
            yield return Wait(.3f);
            Place(box,home,original);
            Place(player,new Vector3(-7f,.68f,0),Quaternion.identity);
        }
        Assert.AreEqual(341,rows.Count);
        File.WriteAllLines(Output+"/cycles.csv",rows);
    }
    static void Capture(Transform player, string label)
    {
        var go = new GameObject("Hold comparison camera");
        var cam = go.AddComponent<Camera>();
        var rt = RenderTexture.GetTemporary(640, 480, 24);
        var old = RenderTexture.active;
        var image = new Texture2D(rt.width, rt.height,TextureFormat.RGB24,false);
        try
        {
            cam.enabled = false;
            cam.nearClipPlane = .03f;
            cam.targetTexture = rt;
            cam.orthographic = true;
            cam.orthographicSize = .86f;
            var target = player.position + new Vector3(0,.34f,.23f);
            cam.transform.position = target + new Vector3(1.6f,.5f,.42f);
            cam.transform.LookAt(target);
            cam.Render();
            RenderTexture.active = rt;
            image.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);
            image.Apply();
            File.WriteAllBytes($"{Output}/{label}.png",image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = old;
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.Destroy(image);
            UnityEngine.Object.Destroy(go);
        }
    }

}
