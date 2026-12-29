using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class ManualHoldComparisonTests
{
    const string Demo = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    const string Controllers = "Assets/Animations/AdaptiveAnimationSystem/DemoDoor/";
    const string Output = "Temp/ManualHoldU02";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [TestCase(Controllers + "DemoPlayer.controller")]
    [TestCase("Assets/Arts/Character/Mulyono.controller")]
    public void LayerSlotsAndContactEvent(string path)
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        Assert.NotNull(controller);
        AnimationClip Clip(string layer, string state) =>
            (AnimationClip)controller.layers.Single(l => l.name == layer).stateMachine.states
                .Single(s => s.state.name == state).state.motion;
        var pickup = Clip("Base Layer", "Pickup");
        Assert.That(pickup.name, Is.EqualTo("PickupObject"));
        Assert.IsTrue(pickup.events.Any(e => e.functionName == "Pickup_Grab"));
        Assert.That(Clip("Carry Layer", "CarryHold").name, Is.EqualTo("CarryHold"));
        Assert.That(Clip("Hose Layer", "HoseHold").name, Is.EqualTo("Using_Fire_Hose"));
    }

    static Transform Bone(Transform root, string name) =>
        root.GetComponentsInChildren<Transform>(true).Single(t => t.name == name);
    static Component ComponentNamed(GameObject go, string name) =>
        go.GetComponentsInChildren<Component>(true).Single(c => c && c.GetType().Name == name);
    static void Place(GameObject go, Vector3 position)
    {
        var body = go.GetComponent<Rigidbody>();
        go.transform.SetPositionAndRotation(position, Quaternion.identity);
        body.position = position;
        body.rotation = Quaternion.identity;
        if (!body.isKinematic) body.velocity = body.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
    }
    static IEnumerator Wait(float seconds)
    {
        for (float until = Time.time + seconds; Time.time < until;) yield return null;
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
            cam.orthographicSize = .66f;
            var target = player.position + new Vector3(0,.34f,.23f);
            cam.transform.position = target + new Vector3(1.45f,.83f,.74f);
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

    [UnityTest]
    public IEnumerator CompareStationaryHolds()
    {
        EditorSceneManager.OpenScene(Demo);
        yield return new EnterPlayMode();
        yield return Wait(.5f);
        Directory.CreateDirectory(Output);
        var toggle = ComponentNamed(GameObject.Find("Adaptive Animation System"), "ProceduralLayerDemoToggle");
        var rows = new List<string>{"trial,character,object,condition,frame,seconds,left_m,right_m,pitch_deg"};
        foreach (var id in new[]{"Player1", "Player2"})
        {
            var player = GameObject.Find(id);
            var actor = ComponentNamed(player, "InteractionController");
            var animator = player.GetComponent<Animator>();
            var visual = player.transform.Find("CharacterAppearance");
            Assert.NotNull(visual);
            var grip = ComponentNamed(player,"HeldObjectGripController");
            var lean = ComponentNamed(player,"HeldObjectBodyLeanController");
            var chest = Bone(visual,"spine.003");
            var left = Bone(visual,"hand.L");
            var right = Bone(visual,"hand.R");
            var overrides = animator.runtimeAnimatorController as AnimatorOverrideController;
            Assert.NotNull(overrides);
            Assert.IsFalse(EditorUtility.IsPersistent(overrides));
            var who = id == "Player1" ? "Rubah" : "Kucing";
            var layer = animator.GetLayerIndex("Carry Layer");
            foreach (var label in new[]{"Blue","Red"})
            {
                var box = GameObject.Find("Demo_Box_" + label);
                var provider = ComponentNamed(box, "BoxGripProvider");
                var item = ComponentNamed(box, "Liftable");
                var home = box.transform.position;
                var originalRotation = box.transform.rotation;
                for (int trial = 1; trial <= 3; trial++)
                foreach (var mode in trial == 2 ? new[]{"E","A"} : new[]{"A","E"})
                {
                    toggle.GetType().GetMethod("SetProceduralEnabled").Invoke(toggle,new object[]{mode=="A"});
                    Place(player,new Vector3(-10.1f,.68f,-.4f));
                    Place(box,new Vector3(-10.1f,home.y+.03f,.35f));
                    yield return Wait(.2f);
                    actor.GetType().GetMethod("PickUpObject",Flags).Invoke(actor,new object[]{item});
                    var original = overrides["CarryHold"];
                    var clip = mode=="E" ? AssetDatabase.LoadAssetAtPath<AnimationClip>(
                        Controllers + who + "_U02_ManualHold_" + (label=="Blue" ? "15" : "20") + "kg.anim") : original;
                    Assert.NotNull(clip);
                    if(mode=="E") overrides["CarryHold"] = clip;
                    yield return Wait(1.2f);
                    Assert.That(animator.GetCurrentAnimatorClipInfo(layer).Any(c=>c.clip==clip && c.weight>.99f),
                        $"Expected active hold {clip.name} on {who}");
                    Assert.AreSame(item,actor.GetType().GetProperty("HeldObject",Flags).GetValue(actor));
                    Assert.AreEqual(mode=="A", ((Behaviour)grip).enabled);
                    Assert.AreEqual(mode=="A", ((Behaviour)lean).enabled);
                    Assert.That(animator.GetLayerWeight(layer),Is.GreaterThan(.99f));
                    var rig = (Component)grip.GetType().GetField("carryRig",Flags).GetValue(grip);
                    var weight = (float)rig.GetType().GetProperty("weight").GetValue(rig);
                    Assert.That(weight, Is.EqualTo(mode == "A" ? 1f : 0f).Within(.01f));
                    for(int i=0;i<10;i++)
                    {
                        yield return null;
                        var args = new object[]{Vector3.zero,Vector3.zero};
                        var get = provider.GetType().GetMethods().Single(m=>m.Name=="TryGetGripPoints" && m.GetParameters().Length==2);
                        Assert.IsTrue((bool)get.Invoke(provider,args));
                        var a=(Vector3)args[0]; var b=(Vector3)args[1];
                        if (player.transform.InverseTransformPoint(a).x>player.transform.InverseTransformPoint(b).x)
                            (a,b)=(b,a);
                        var l=Vector3.Distance(left.position,a); var r=Vector3.Distance(right.position,b);
                        var up=player.transform.InverseTransformDirection(chest.up);
                        var pitch=Mathf.Atan2(-up.z,up.y)*Mathf.Rad2Deg;
                        Assert.That(l>=0 && l<float.PositiveInfinity && r>=0 && r<float.PositiveInfinity && !float.IsNaN(pitch));
                        rows.Add(FormattableString.Invariant($"{trial},{who},{label},{mode},{Time.frameCount},{Time.time:F5},{l:F6},{r:F6},{pitch:F4}"));
                        if (i == 9 && trial == 1)
                            Capture(player.transform, $"{who}_{label}_{mode}");
                    }
                    if(mode=="E") overrides["CarryHold"] = original;
                    actor.GetType().GetMethod("ReleaseHeldObject",Flags).Invoke(actor,null);
                    yield return Wait(.3f);
                    Place(box,home);
                    box.GetComponent<Rigidbody>().rotation = originalRotation;
                }
            }
            Place(player,new Vector3(-7f,.68f,0));
        }
        File.WriteAllLines(Output+"/trials.csv",rows);
        yield return new ExitPlayMode();
    }
}
