using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class DemoDoorContactTests
{
    static object Read(object target, string property) => target.GetType().GetProperty(property).GetValue(target);
    static object Field(object target, string name) => target.GetType().GetField(name,
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(target);

    static void Keys(params string[] keys) => typeof(CooperativeHoseTests)
        .GetMethod("KeyboardState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        .Invoke(null, new object[] { keys });

    [UnityTest]
    public IEnumerator WalkThroughOnGripContact()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        float previous = Time.captureDeltaTime;
        try
        {
            Keys();
            Time.captureDeltaTime = 1f / 60;
            var door = GameObject.Find("Demo_InteractiveDoor").GetComponent("DoorInteractable");
            var hinge = (Rigidbody)Field(door, "hingeBody");
            foreach (var id in new[] { "Player1", "Player2" })
            {
                var player = GameObject.Find(id);
                var actor = player.GetComponent("DoorInteractionController");
                var reach = player.GetComponent("AdaptiveDoorReach");
                var mover = player.GetComponent("ThirdPersonPlayerController");
                var animator = player.GetComponent<Animator>();
                var hand = player.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>()
                    .Single(t => t.name == "hand.R");
                var body = player.GetComponent<Rigidbody>();
                var home = body.position;
                var point = door.transform.Find(id == "Player1" ? "ClosedFrontPoint" : "ClosedBackPoint");
                body.position = point.position;
                body.rotation = point.rotation;
                body.velocity = Vector3.zero;
                Physics.SyncTransforms();
                for (int i = 0; i < 20; i++) yield return null;

                var closed = hinge.rotation;
                actor.GetType().GetMethod("TryInteract").Invoke(actor, null);
                Assert.AreSame(door, Read(actor, "ActiveTarget"));
                var grip = (Transform)Field(reach, "grip");
                var palm = (Vector3)Field(reach, "palmLocal");
                Keys(id == "Player1" ? "D" : "LeftArrow");
                for (int i = 0; i < 60 && !(bool)Read(door, "IsMoving"); i++)
                {
                    Assert.IsTrue((bool)Field(mover, "_movementLocked"));
                    yield return null;
                }
                Assert.IsTrue((bool)Read(door, "IsMoving"));
                Assert.IsFalse((bool)Field(mover, "_movementLocked"));
                float gap = Vector3.Distance(hand.TransformPoint(palm), grip.position);
                Assert.Less(gap, .003f, id + " grip at contact");
                var start = body.position;
                float contact = Time.time, step = -1f, walk = -1f, peak = 0f, rebound = 0f;
                while ((bool)Read(door, "IsMoving") && Time.time - contact < .6f)
                {
                    float angle = Quaternion.Angle(closed, hinge.rotation);
                    peak = Mathf.Max(peak, angle);
                    rebound = Mathf.Max(rebound, peak - angle);
                    if (step < 0 && Vector3.Dot(body.position - start, point.forward) > .001f)
                        step = Time.time - contact;
                    if (walk < 0 && animator.GetCurrentAnimatorStateInfo(0).IsName("Walking"))
                        walk = Time.time - contact;
                    yield return null;
                }
                Debug.Log($"DOOR {id} grip={gap:F4} step={step:F3} walk={walk:F3} swing={Time.time-contact:F3} rebound={rebound:F2} start={start} now={body.position}");
                Assert.That(step, Is.InRange(0f, .051f));
                Assert.GreaterOrEqual(walk, 0f);
                Assert.That(rebound, Is.InRange(1f, 5f));
                Assert.IsTrue((bool)Read(door, "IsOpen"));
                for (int i = 0; i < 42 && Vector3.Dot(body.position - hinge.position, point.forward) < .15f; i++)
                {
                    yield return null;
                    Assert.IsTrue(animator.GetCurrentAnimatorStateInfo(0).IsName("Walking"), id + " interrupted at " + body.position);
                }
                Keys();
                Assert.Greater(Vector3.Dot(body.position - hinge.position, point.forward), .1f, id + " threshold");
                Assert.IsFalse((bool)Read(actor, "IsInteractingWithObject"));

                // Return to this side to reset the same door for the other player.
                body.position = point.position;
                body.rotation = point.rotation;
                body.velocity = Vector3.zero;
                Physics.SyncTransforms();
                for (int i = 0; i < 20; i++) yield return null;
                actor.GetType().GetMethod("TryInteract").Invoke(actor, null);
                for (int i = 0; i < 100 && (bool)Read(actor, "IsInteractingWithObject"); i++) yield return null;
                Assert.IsFalse((bool)Read(door, "IsOpen"));
                body.position = home;
                Physics.SyncTransforms();
            }
        }
        finally { Keys(); Time.captureDeltaTime = previous; }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator SharedFastClipReachesMovingDoorWithBothPlayers()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        var previous = Time.captureDeltaTime;
        Time.captureDeltaTime = 1f/60;
        try
        {
            var door = GameObject.Find("Demo_InteractiveDoor").GetComponent("DoorInteractable");
            var leaf = door.GetComponentInChildren<BoxCollider>();
            AnimationClip shared = null;
            float worst = 0, worstDepth = 0;
            foreach (string id in new[]{"Player1","Player2"})
            {
                var player = GameObject.Find(id);
                Assert.IsNotNull(player, id);
                var actor = player.GetComponent("DoorInteractionController");
                var manager = player.GetComponent("AdaptiveAnimationManager");
                var visual = player.transform.Find("CharacterAppearance");
                var hand = visual.GetComponentsInChildren<Transform>().Single(t=>t.name=="hand.R");
                var body = player.GetComponent<Rigidbody>();
                var capsule = player.GetComponent<CapsuleCollider>();
                var clip = player.GetComponent<Animator>().runtimeAnimatorController.animationClips
                    .Distinct().Single(t=>t.name=="ObjectInteraction_Fast");
                if (shared) Assert.AreSame(shared, clip);
                shared = clip;
                var contact = clip.events.Single(e => e.functionName == "Object_Contact");
                Assert.That(1f + contact.time * clip.frameRate, Is.EqualTo(6.35f).Within(.01f));
                // The shared state plays at 1.35x. Input also covers alignment and frame scheduling.
                float reachSeconds = contact.time / 1.35f;
                var home = body.position;
                foreach(string side in new[]{"ClosedFrontPoint","ClosedBackPoint"})
                {
                    var anchor = door.transform.Find(side);
                    body.position = anchor.position;
                    body.rotation = anchor.rotation;
                    body.velocity = Vector3.zero;
                    Physics.SyncTransforms();
                    foreach(bool open in new[]{true,false})
                    {
                        for(int i=0;i<14;i++) yield return null;
                        float start = Time.time;
                        actor.GetType().GetMethod("TryInteract").Invoke(actor,null);
                        Assert.AreSame(door, Read(actor,"ActiveTarget"),id+" "+side+" open="+open);
                        Assert.AreEqual("Base Layer.ObjectInteraction", Read(Read(manager,"Result"),"BaseAnimationState"));
                        var grip = (Transform)Field(player.GetComponent("AdaptiveDoorReach"), "grip");
                        float hit = -1, gap = -1, depth = 0, follow = 0;
                        int palmFrame = -1, triggerFrame = -1;
                        var contactPoint=grip.position;
                        var palmLocal=(Vector3)Field(player.GetComponent("AdaptiveDoorReach"),"palmLocal");
                        for(int i=0;i<110 && (bool)Read(actor,"IsInteractingWithObject");i++)
                        {
                            yield return null;
                            if (palmFrame < 0 && Vector3.Distance(hand.TransformPoint(palmLocal), grip.position) <= .003f)
                                palmFrame = Time.frameCount;
                            if (hit < 0 && (bool)Read(door,"IsMoving"))
                            {
                                hit=Time.time-start;
                                triggerFrame = Time.frameCount;
                                var palm=hand.TransformPoint(palmLocal);
                                gap=Vector3.Distance(palm,grip.position);
                                var renderer=visual.GetComponentsInChildren<SkinnedMeshRenderer>()
                                    .Single(r=>r.name=="Tangan" || r.name=="Kucing Rig | Lengan dan telapak");
                                var skin=SkinDistance(renderer,hand,grip);
                                Debug.Log($"DOOR_SKIN {id} {side} open={open} skin={skin:F4}");
                                worst=Mathf.Max(worst,skin-.0265f);
                                worst=Mathf.Max(worst,gap);
                                if (side=="ClosedFrontPoint") Capture(id+open,player.transform,grip.position);
                            }
                            if(hit>=0 && Time.time-start-hit<=.035f && Vector3.Distance(contactPoint,grip.position)>.001f)
                                follow=Mathf.Max(follow,Vector3.Distance(hand.TransformPoint(palmLocal),grip.position));
                            if (Physics.ComputePenetration(capsule,body.position,body.rotation,leaf,leaf.transform.position,leaf.transform.rotation,out _,out float dist))
                                depth=Mathf.Max(depth,dist);
                        }
                        Debug.Log($"DOOR_QA {id} {side} open={open} hit={hit:F3} duration={Time.time-start:F3} palm={gap:F4} depth={depth:F3} follow={follow:F4}");
                        worst=Mathf.Max(worst,follow);
                        worstDepth=Mathf.Max(depth,worstDepth);
                        Assert.That(hit, Is.InRange(reachSeconds - .0001f, open ? .23f : .44f));
                        Assert.That(palmFrame, Is.GreaterThanOrEqualTo(0), "Palm never reached the handle");
                        Assert.AreEqual(palmFrame, triggerFrame, $"{id} {side} open={open}: trigger on first palm contact");
                        Assert.AreEqual(open,Read(door,"IsOpen"));
                        Assert.IsFalse((bool)Read(actor,"IsInteractingWithObject"));
                        Assert.That(Time.time-start,Is.InRange(.88f,1.18f));
                    }
                }
                body.position=home;
                Physics.SyncTransforms();
            }
            Assert.Less(worst,.025f,"Visible palm must meet the lever at contact");
            Assert.Less(worstDepth,.025f,"Stay clear of the swinging leaf");
        }
        finally {Time.captureDeltaTime=previous;}
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator DoorCanBeReachedFromHigherAndOffCentreApproaches()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        var player=GameObject.Find("Player1");
        var actor=player.GetComponent("DoorInteractionController");
        var body=player.GetComponent<Rigidbody>();
        var door=GameObject.Find("Door2_North").GetComponent("DoorInteractable");
        var point=door.transform.Find("ClosedFrontPoint");
        foreach (var offset in new[]{Vector3.up*.31f, -point.forward*1.32f + Vector3.forward*.27f,
                                    Vector3.forward*.45f, Vector3.back*.47f, Vector3.up*.8f})
        {
            body.position=point.position+offset;
            body.rotation=point.rotation;
            Physics.SyncTransforms();
            actor.GetType().GetMethod("TryInteract").Invoke(actor,null);
            if (offset.y>.45f) Assert.IsNull(Read(actor,"ActiveTarget"));
            else Assert.AreSame(door,Read(actor,"ActiveTarget"),offset.ToString());
            ((Behaviour)actor).enabled=false;
            ((Behaviour)actor).enabled=true;
        }
        // Only the recovery point is occupied. A clear push should still work.
        var obstacle=GameObject.CreatePrimitive(PrimitiveType.Cube);
        obstacle.transform.position=point.position + Vector3.up*.5f - Vector3.forward*.08f;
        obstacle.transform.localScale=new Vector3(.1f,1.6f,.28f);
        body.position=point.position - point.forward*.45f - Vector3.forward*.65f;
        Physics.SyncTransforms();
        actor.GetType().GetMethod("TryInteract").Invoke(actor,null);
        Assert.AreSame(door,Read(actor,"ActiveTarget"));
        ((Behaviour)actor).enabled=false;
        ((Behaviour)actor).enabled=true;
        // Move the obstacle onto the nearer handle's approach. The south leaf remains reachable.
        var handle=door.transform.Find("DoorHinge/GripFront");
        obstacle.transform.position=handle.position + handle.forward*.265f;
        Physics.SyncTransforms();
        actor.GetType().GetMethod("TryInteract").Invoke(actor,null);
        Assert.AreSame(GameObject.Find("Door2_South").GetComponent("DoorInteractable"),Read(actor,"ActiveTarget"));
        Object.Destroy(obstacle);
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator PartnerClosesFromOutsideAcrossBothDoorPairs()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        var previous=Time.captureDeltaTime;
        Time.captureDeltaTime=1f/50;
        try
        {
            int index=0;
            foreach(string name in new[]{"Demo_InteractiveDoor","Door1_North","Door2_South","Door2_North"})
            {
                var door=GameObject.Find(name).GetComponent("DoorInteractable");
                var leaf=door.GetComponentInChildren<BoxCollider>();
                bool front=index++%2==0;
                foreach(bool open in new[]{true,false})
                {
                    var player=GameObject.Find(open==front?"Player1":"Player2");
                    var rb=player.GetComponent<Rigidbody>();
                    var capsule=player.GetComponent<CapsuleCollider>();
                    var home=rb.position;
                    var point=door.transform.Find(open==front?"ClosedFrontPoint":"ClosedBackPoint");
                    rb.position=point.position;
                    rb.rotation=point.rotation;
                    rb.velocity=Vector3.zero;
                    Physics.SyncTransforms();
                    for(int i=0;i<10;i++) yield return null;
                    var actor=player.GetComponent("DoorInteractionController");
                    actor.GetType().GetMethod("TryInteract").Invoke(actor,null);
                    if (!ReferenceEquals(Read(actor,"ActiveTarget"), door))
                    {
                        var ani = player.GetComponent<Animator>();
                        Debug.Log($"PARTNER missed {name} {player.name} pos={rb.position} at={point.position} available={Read(door,"Available")} busy={Read(actor,"IsInteractingWithObject")} lock={Read(player.GetComponent("InteractionController"),"ExternalInteractionLocked")} transition={ani.IsInTransition(0)} interaction={ani.GetCurrentAnimatorStateInfo(0).IsName("ObjectInteraction")}");
                        foreach(var obj in Physics.OverlapSphere(rb.position,1f,~0,QueryTriggerInteraction.Ignore))
                            Debug.Log($"PARTNER near {obj.name} {obj.bounds}");
                    }
                    Assert.AreSame(door,Read(actor,"ActiveTarget"),name+" open="+open);
                    var reach=player.GetComponent("AdaptiveDoorReach");
                    var grip=(Transform)Field(reach,"grip");
                    var hand=player.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>().Single(t=>t.name=="hand.R");
                    float gap=-1,depth=0;
                    for(int i=0;i<90 && (bool)Read(actor,"IsInteractingWithObject");i++)
                    {
                        yield return null;
                        if(gap<0 && (bool)Read(door,"IsMoving"))
                            gap=Vector3.Distance(hand.TransformPoint((Vector3)Field(reach,"palmLocal")),grip.position);
                        if(Physics.ComputePenetration(capsule,rb.position,rb.rotation,leaf,leaf.transform.position,leaf.transform.rotation,out _,out float dist))
                            depth=Mathf.Max(depth,dist);
                    }
                    Debug.Log($"PARTNER {name} {player.name} open={open} gap={gap:F4} depth={depth:F4}");
                    Assert.AreEqual(open,Read(door,"IsOpen"));
                    Assert.That(gap,Is.InRange(0f,.025f),name);
                    Assert.Less(depth,.025f,name);
                    if (open)
                    {
                        var check=actor.GetType().GetMethod("ApproachBlocked",System.Reflection.BindingFlags.NonPublic |
                            System.Reflection.BindingFlags.Instance);
                        var across=grip.forward*.7f;
                        var centre=leaf.bounds.center;
                        centre.y=rb.position.y;
                        Assert.IsTrue((bool)check.Invoke(actor,new object[]{centre-across,centre+across,door}),
                            "The approach must not cross the open leaf");
                    }
                    rb.position=home;
                    Physics.SyncTransforms();
                }
            }
        }
        finally {Time.captureDeltaTime=previous;}
        yield return new ExitPlayMode();
    }

    static float SkinDistance(SkinnedMeshRenderer renderer,Transform hand, Transform grip)
    {
        float min=float.PositiveInfinity;
        foreach (var v in HandVertices(renderer, hand))
        {
            var delta=v-grip.position;
            min=Mathf.Min(min,(delta-grip.right*Mathf.Clamp(Vector3.Dot(delta,grip.right),-.0825f,.0825f)).magnitude);
        }
        return min;
    }

    internal static System.Collections.Generic.IEnumerable<Vector3> HandVertices(SkinnedMeshRenderer renderer, Transform hand)
    {
        var mesh=renderer.sharedMesh;
        var verts=mesh.vertices;
        var bones=renderer.bones;
        var weights=mesh.boneWeights;
        var bind=mesh.bindposes;
        var matrices=bones.Select((bone,i)=>bone.localToWorldMatrix * bind[i]).ToArray();
        for(int i=0;i<weights.Length;i++)
        {
            var w=weights[i];
            if(bones[w.boneIndex0]!=hand) continue;
            var v=matrices[w.boneIndex0].MultiplyPoint3x4(verts[i])*w.weight0+
                  matrices[w.boneIndex1].MultiplyPoint3x4(verts[i])*w.weight1+
                  matrices[w.boneIndex2].MultiplyPoint3x4(verts[i])*w.weight2+
                  matrices[w.boneIndex3].MultiplyPoint3x4(verts[i])*w.weight3;
            yield return v;
        }
    }

    internal static void Capture(string label, Transform player,Vector3 grip)
    {
        var cam=Camera.main;
        if (!cam) return;
        var pos=cam.transform.position;
        var rot=cam.transform.rotation;
        var last=cam.targetTexture;
        var prev=RenderTexture.active;
        var rt=RenderTexture.GetTemporary(640,540,24);
        var tex=new Texture2D(640,540,TextureFormat.RGB24,false);
        try
        {
            var focus=grip-player.forward*.18f+Vector3.up*.085f;
            cam.transform.position=focus+player.right*1.52f-player.forward*.36f+Vector3.up*.42f;
            cam.transform.LookAt(focus);
            cam.targetTexture=rt;
            cam.Render();
            RenderTexture.active=rt;
            tex.ReadPixels(new Rect(0,0,640,540),0,0);
            tex.Apply();
            System.IO.File.WriteAllBytes("Temp/Grip"+label+".png",tex.EncodeToPNG());
        }
        finally
        {
            cam.transform.SetPositionAndRotation(pos,rot);
            cam.targetTexture=last;
            RenderTexture.active=prev;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(tex);
        }
    }
}
