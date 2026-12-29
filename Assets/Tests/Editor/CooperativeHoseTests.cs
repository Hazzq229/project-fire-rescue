using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class CooperativeHoseTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static object Call(object o, string method, params object[] args) => o.GetType().GetMethods(Flags)
        .First(m => m.Name == method && m.GetParameters().Length == args.Length &&
            m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(v => v)).Invoke(o, args);
    static object P(object o, string p) => o.GetType().GetProperty(p).GetValue(o);
    static object F(object o, string f)
    {
        Assert.IsNotNull(o, "Reading field " + f);
        var field = o.GetType().GetField(f, Flags);
        Assert.IsNotNull(field, "Missing field " + o.GetType().FullName + "." + f);
        return field.GetValue(o);
    }
    static Component C(GameObject o, string type) => o.GetComponent(T(type));
    // Use the paired keyboard through the real Input System without coupling this
    // editor test assembly to Assembly-CSharp or package assembly references.
    static void KeyboardState(params string[] pressed)
    {
        // The editor test runner's progress window can own native focus even
        // after GameView.Focus(). Notify the player loop of the same focus
        // event before injecting this test's synthetic keyboard state.
        UnityEditorInternal.InternalEditorUtility.OnGameViewFocus(true);
        var keyType = T("UnityEngine.InputSystem.Key");
        var keys = Array.CreateInstance(keyType, pressed.Length);
        for (int i = 0; i < pressed.Length; i++) keys.SetValue(Enum.Parse(keyType, pressed[i]), i);
        var stateType = T("UnityEngine.InputSystem.LowLevel.KeyboardState");
        object state = Activator.CreateInstance(stateType, new object[] { keys });
        var keyboard = T("UnityEngine.InputSystem.Keyboard").GetProperty("current").GetValue(null);
        Assert.IsNotNull(keyboard, "The demo's shared keyboard must be available");
        T("UnityEngine.InputSystem.InputSystem").GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "QueueStateEvent" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(stateType).Invoke(null, new[] { keyboard, state, (object)(-1d) });
    }
    static void ResetKeyboard()
    {
        KeyboardState();
        // Flush the release before ExitPlayMode reloads the domain; otherwise
        // the following test can inherit the previous synthetic aim key.
        T("UnityEngine.InputSystem.InputSystem").GetMethod("Update", Type.EmptyTypes).Invoke(null, null);
    }
    internal static void CheckMovingContacts(GameObject player)
    {
        var grip = player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"));
        Assert.Greater((float)F(grip, "currentWeight"), .95f, player.name + " must keep the carry grip active");
        var slot = C(player, "TA.AdaptiveAnimation.CharacterModelSlot");
        var visuals = (GameObject)F(slot, "generatedVisuals");
        foreach (string side in new[] { "L", "R" })
        {
            var constraint = F(grip, side == "L" ? "leftArmIK" : "rightArmIK");
            Type type = constraint.GetType(); FieldInfo dataField = null;
            while (type != null && dataField == null) { dataField = type.GetField("m_Data", Flags); type = type.BaseType; }
            var target = (Transform)P(dataField.GetValue(constraint), "target");
            var visibleHand = visuals.GetComponentsInChildren<Transform>().First(t => t.name == "hand." + side);
            Assert.Less(Vector3.Distance(visibleHand.position, target.position), .045f,
                player.name + " visible hand " + side + " must stay on its grip target during movement");
        }
    }
    static void CheckStraightSpan(Component hose)
    {
        var cable = (Component)F(hose, "cable");
        var points = ((IEnumerable)P(cable, "Points")).Cast<Transform>().ToArray();
        var front = (Component)P(hose, "FrontPlayer");
        var rear = (Component)P(hose, "RearPlayer");
        Assert.Less(Vector3.Distance(rear.transform.position, (Vector3)Call(hose, "RearStance")), .05f,
            "Check straightness after the rear operator settles into formation");
        Vector3 forward = Vector3.ProjectOnPlane((Vector3)P(hose, "AimDirection"), Vector3.up).normalized;
        // The supported section now runs diagonally between two independent side mounts.
        // Check every link against that line, including the actual nozzle endpoint.
        int start = points.Length - 1 - (int)F(hose, "rearGripConnectorDistance");
        Vector3 nozzle = points[points.Length - 1].position;
        Vector3 span = Vector3.ProjectOnPlane(nozzle - points[start].position, Vector3.up);
        Assert.Greater(span.magnitude, .6f, "The straight supported span must extend between the two operators");
        for (int i = start; i < points.Length - 1; i++)
        {
            var link = Vector3.ProjectOnPlane(points[i + 1].position - points[i].position, Vector3.up);
            Assert.Less(Vector3.Cross(link, span.normalized).magnitude, .015f);
            Assert.Greater(Vector3.Dot(link.normalized, span.normalized), .995f);
        }
        Assert.Greater(Vector3.Dot(nozzle - front.transform.position, forward), .1f,
            "Keep the short nozzle lead in front of the front operator, outside the torso");
    }
    static void CheckNozzleGeometry(GameObject player, GameObject nozzle)
    {
        var slot = C(player, "TA.AdaptiveAnimation.CharacterModelSlot");
        var visuals = (GameObject)F(slot, "generatedVisuals");
        var visible = visuals.GetComponentsInChildren<SkinnedMeshRenderer>().Where(r => r.enabled).ToArray();
        var bodyNames = visible.Any(r => r.name == "Kucing Rig | Kepala")
            ? new[] { "Kucing Rig | Kepala", "Kucing Rig | Badan", "Kucing Rig | Baju", "Kucing Rig | Kerah" }
            : new[] { "Kepala", "Badan", "Baju", "Kerah_Baju" };
        var skins = visible.Where(r => bodyNames.Contains(r.name)).ToArray();
        foreach (string name in bodyNames)
            Assert.IsTrue(skins.Any(r => r.name == name), "Missing visible body geometry " + name);
        var filters = nozzle.GetComponentsInChildren<MeshFilter>()
            .Where(f => f.sharedMesh && f.TryGetComponent<MeshRenderer>(out var r) && r.enabled && !r.forceRenderingOff).ToArray();
        var barrel = GameObject.Find("Demo Nozzle Barrel");
        if (barrel) filters = filters.Append(barrel.GetComponent<MeshFilter>())
            .Append(GameObject.Find("Demo Nozzle Handle").GetComponent<MeshFilter>())
            .Append(GameObject.Find("Demo Nozzle Bracket").GetComponent<MeshFilter>()).ToArray();
        Assert.Greater(filters.Length, 0, "Nozzle must have visible geometry to test");
        var probes = new System.Collections.Generic.List<GameObject>();
        var bakedMeshes = new System.Collections.Generic.List<Mesh>();
        try
        {
            var bodyColliders = new System.Collections.Generic.List<MeshCollider>();
            foreach (var skin in skins)
            {
                var mesh = new Mesh { name = "Baked " + skin.name };
                bakedMeshes.Add(mesh);
                skin.BakeMesh(mesh, true);
                mesh.vertices = mesh.vertices.Select(skin.transform.TransformPoint).ToArray();
                mesh.RecalculateBounds();
                var probe = new GameObject("Hose body probe " + skin.name);
                probes.Add(probe);
                var collider = probe.AddComponent<MeshCollider>();
                collider.sharedMesh = mesh;
                // These colliders must remain enabled until the query has cooked
                // their meshes. They are destroyed before any physics step occurs.
                collider.convex = false;
                bodyColliders.Add(collider);
            }
            var nozzleColliders = new System.Collections.Generic.List<Collider>();
            foreach (var filter in filters)
            {
                var probe = new GameObject("Hose nozzle probe " + filter.name);
                probes.Add(probe);
                probe.transform.SetPositionAndRotation(filter.transform.position, filter.transform.rotation);
                probe.transform.localScale = filter.transform.lossyScale;
                var collider = probe.AddComponent<MeshCollider>();
                collider.convex = true;
                collider.sharedMesh = filter.sharedMesh;
                nozzleColliders.Add(collider);
            }
            var hose = C(nozzle, "TA.AdaptiveAnimation.CooperativeFireHose");
            var cable = (Component)F(hose, "cable");
            var points = ((IEnumerable)P(cable, "Points")).Cast<Transform>().ToArray();
            float radius = (float)F(cable, "size") * .5f;
            var surface = cable.transform.Find("Demo Hose Surface");
            var vertices = surface ? surface.GetComponent<MeshFilter>().sharedMesh.vertices : null;
            int count = surface ? vertices.Length / 16 : points.Length;
            for (int i = surface ? 0 : count - 5; i < count - 1; i++)
            {
                Vector3 start, end;
                if (surface)
                {
                    // Opposite vertices recover the actual rendered centre and radius.
                    int k = i * 16;
                    start = surface.TransformPoint((vertices[k] + vertices[k+8]) * .5f);
                    end = surface.TransformPoint((vertices[k+16] + vertices[k+24]) * .5f);
                    radius = Vector3.Distance(start, surface.TransformPoint(vertices[k]));
                }
                else { start = points[i].position; end = points[i+1].position; }
                if ((start-end).sqrMagnitude < .00000001f) continue;
                var probe = new GameObject("Hose held span probe " + i);
                probes.Add(probe);
                probe.transform.SetPositionAndRotation((start + end) * .5f, Quaternion.LookRotation(end - start));
                var collider = probe.AddComponent<CapsuleCollider>();
                collider.direction = 2;
                collider.radius = radius;
                collider.height = Vector3.Distance(start, end) + radius * 2f;
                nozzleColliders.Add(collider);
            }
            Physics.SyncTransforms();
            foreach (var body in bodyColliders)
                Assert.Greater(body.bounds.size.sqrMagnitude, .000001f, body.name + " must be cooked and enabled");
            foreach (var nozzleCollider in nozzleColliders)
            {
                Assert.Greater(nozzleCollider.bounds.size.sqrMagnitude, .000001f,
                    nozzleCollider.name + " must be cooked and enabled");
                foreach (var body in bodyColliders)
                {
                    Vector3 direction; float depth;
                    bool overlaps = Physics.ComputePenetration(nozzleCollider, nozzleCollider.transform.position,
                        nozzleCollider.transform.rotation, body, body.transform.position, body.transform.rotation,
                        out direction, out depth);
                    if (overlaps && depth >= .015f)
                        Assert.Fail($"{player.name}: {nozzleCollider.name} penetrates {body.name} by {depth:F3} m " +
                            $"normal {player.transform.InverseTransformDirection(direction)}. Local hose points " +
                            string.Join(" ", points.Skip(points.Length - 4).Select(p =>
                                (Quaternion.Inverse(player.transform.rotation) * (p.position - player.transform.position)).ToString("F3"))));
                }
            }
        }
        finally
        {
            foreach (var probe in probes) UnityEngine.Object.DestroyImmediate(probe);
            foreach (var mesh in bakedMeshes) UnityEngine.Object.DestroyImmediate(mesh);
        }
    }

    internal static void CheckHandContact(Component grip)
    {
        foreach (string name in new[] { "leftArmIK", "rightArmIK" })
        {
            var constraint = (Component)F(grip, name);
            Type type = constraint.GetType(); FieldInfo field = null;
            while (type != null && field == null) { field = type.GetField("m_Data", Flags); type = type.BaseType; }
            var data = field.GetValue(constraint);
            var tip = (Transform)P(data, "tip"); var target = (Transform)P(data, "target");
            Assert.Less(Vector3.Distance(tip.position, target.position), .035f, "Actual hand contact: " + name);
        }
    }
    static void Position(GameObject p, Vector3 position)
    {
        p.GetComponent<Rigidbody>().position = position;
        p.GetComponent<Rigidbody>().rotation = Quaternion.identity;
        p.GetComponent<Rigidbody>().velocity = Vector3.zero;
        Physics.SyncTransforms();
    }
    internal static void Capture(string path, Vector3 point)
        => CaptureShoulder(path, point, new Vector3(4, 3, -5));

    static void CaptureShoulder(string path, Vector3 point, Vector3 offset)
    {
        var go = new GameObject("HoseTestCamera");
        var camera = go.AddComponent<Camera>();
        go.transform.position = point + offset;
        go.transform.LookAt(point);
        camera.fieldOfView = 38;
        var rt = new RenderTexture(1280, 720, 24);
        var old = RenderTexture.active;
        camera.targetTexture = rt; camera.Render(); RenderTexture.active = rt;
        var texture = new Texture2D(1280, 720, TextureFormat.RGB24, false);
        texture.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); texture.Apply();
        System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
        RenderTexture.active = old; camera.targetTexture = null;
        UnityEngine.Object.Destroy(go); UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(texture);
    }

    [UnityTest]
    public IEnumerator PickupEventsAndAdaptiveHandContact()
    {
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        var a = C(p1, "HPlayer.InteractionController"); var b = C(p2, "HPlayer.InteractionController");
        var front = GameObject.Find("HoseNozzle"); var rear = GameObject.Find("Hose_RearGrip");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        for (float until = Time.time + .3f; Time.time < until;) yield return null;
        Position(p1, new Vector3(front.transform.position.x, .39f, front.transform.position.z - .45f));
        Position(p2, p1.transform.position - Vector3.forward * 1.05f);
        for (float until = Time.time + .3f; Time.time < until;) yield return null;
        Call(a, "BeginInteraction");
        Assert.IsTrue((bool)P(a, "IsPickingUp"), "Nozzle must be reachable through the normal grab trigger");
        for (float until = Time.time + 4f; (bool)P(a, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(C(front, "TA.AdaptiveAnimation.CooperativeHoseGrip"), P(a, "HeldObject"), "Actual Pickup_Grab event attaches nozzle");
        Position(p2, new Vector3(rear.transform.position.x, .39f, rear.transform.position.z - .42f));
        for (float until = Time.time + .3f; Time.time < until;) yield return null;
        Call(b, "BeginInteraction");
        for (float until = Time.time + 4f; (bool)P(b, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(C(rear, "TA.AdaptiveAnimation.CooperativeHoseGrip"), P(b, "HeldObject"), "Actual Pickup_Grab event attaches rear station");
        for (float until = Time.time + 1f; Time.time < until;) yield return null;
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
        Capture("Temp/CooperativeHose-Pickup.png", p1.transform.position + Vector3.up * .4f);
        foreach (var player in new[] { p1, p2 })
        {
            var grip = player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"));
            Debug.Log("HOSE hand status " + player.name + ": " + F(grip, "status") + " weight=" + F(grip, "currentWeight") +
                " left=" + F(grip, "leftDistance") + "/" + F(grip, "leftMaximumReach") +
                " right=" + F(grip, "rightDistance") + "/" + F(grip, "rightMaximumReach"));
            Assert.Greater((float)F(grip, "currentWeight"), .95f, "Both hands must reach the hose: " + player.name);
            CheckHandContact(grip);
            Assert.AreEqual(Animator.StringToHash("HoseHold"), player.GetComponent<Animator>().GetCurrentAnimatorStateInfo(2).shortNameHash);
        }
        // Compare the same locomotion frame, independent of spawn height and idle phase.
        foreach (var player in new[] { p1, p2 })
        {
            var animator = player.GetComponent<Animator>();
            int layer = animator.GetLayerIndex("Hose Layer");
            float weight = animator.GetLayerWeight(layer);
            Assert.Greater(weight, .99f);
            var feet = player.GetComponentsInChildren<Transform>()
                .Where(t => t.name == "foot.L" || t.name == "foot.R").ToArray();
            Assert.GreaterOrEqual(feet.Length, 2);
            var positions = feet.Select(t => t.position).ToArray();
            var rotations = feet.Select(t => t.rotation).ToArray();
            animator.SetLayerWeight(layer, 0f);
            animator.Update(0f);
            for (int i = 0; i < feet.Length; i++)
            {
                Assert.Less(Vector3.Distance(positions[i], feet[i].position), .001f);
                Assert.Less(Quaternion.Angle(rotations[i], feet[i].rotation), .1f);
            }
            animator.SetLayerWeight(layer, weight);
            animator.Update(0f);
        }
        foreach (float direction in new[] { 1f, -1f })
        {
            Call(hose, "ApplyAim", a, new Vector2(0, direction), 2f);
            for (float until = Time.time + .5f; Time.time < until;) yield return null;
            CheckHandContact(p1.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController")));
        }
        Capture("Temp/CooperativeHose-Pickup.png", p1.transform.position + Vector3.up * .4f);
        Call(a, "EndInteraction"); Call(a, "BeginInteraction");
        Assert.IsNull(P(a, "HeldObject")); Assert.IsNull(P(b, "HeldObject"));
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator LeftNozzleAndRightShoulder()
    {
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        yield return CheckHoseSide(-1);
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator RightNozzleAndLeftShoulder()
    {
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        yield return CheckHoseSide(1);
        yield return new ExitPlayMode();
    }

    static IEnumerator WaitForHose(float seconds)
    {
        float until = Time.time + seconds;
        while (Time.time < until) yield return null;
    }

    static IEnumerator CheckHoseSide(int side)
    {
        ResetKeyboard();
        yield return WaitForHose(.4f);
        var front = C(GameObject.Find("HoseNozzle"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var rear = C(GameObject.Find("Hose_RearGrip"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var hose = C(front.gameObject, "TA.AdaptiveAnimation.CooperativeFireHose");
        var frontPlayer = GameObject.Find("Player1");
        var rearPlayer = GameObject.Find("Player2");
        var frontActor = C(frontPlayer, "HPlayer.InteractionController");
        var rearActor = C(rearPlayer, "HPlayer.InteractionController");
        try
        {
            yield return GrabFromSide(frontActor, front, side);
            yield return GrabFromSide(rearActor, rear, -side);
            yield return WaitForHose(.7f);
            Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
            CheckHoseSidePose(hose, frontPlayer, rearPlayer, side);
            CheckNozzleGeometry(frontPlayer, front.gameObject);
            CheckNozzleGeometry(rearPlayer, front.gameObject);
            var before = frontPlayer.transform.position;
            KeyboardState("A", "LeftArrow");
            yield return WaitForHose(.40f);
            ResetKeyboard();
            Assert.Greater(Vector3.ProjectOnPlane(frontPlayer.transform.position - before, Vector3.up).magnitude,
                .06f, "The held team must still move");
            Assert.AreEqual(side, P(front, "PickupSide"));
            Assert.AreEqual(-side, P(rear, "PickupSide"));
            CheckHoseSidePose(hose, frontPlayer, rearPlayer, side);
            CheckNozzleGeometry(frontPlayer, front.gameObject);
            CheckNozzleGeometry(rearPlayer, front.gameObject);
            // Compare the two shoulder poses in the same formation after moving.
            Position(rearPlayer, (Vector3)Call(hose, "RearStance"));
            yield return WaitForHose(.6f);
            CheckHoseSidePose(hose, frontPlayer, rearPlayer, side);
            CheckNozzleGeometry(frontPlayer, front.gameObject);
            CheckNozzleGeometry(rearPlayer, front.gameObject);
            CaptureShoulder("Temp/Hose-Rear-" + (side < 0 ? "Right" : "Left") + ".png",
                rearPlayer.transform.position + Vector3.up * .4f, rearPlayer.transform.rotation *
                new Vector3(-side * 2.65f, 1.9f, 1.6f));
            Call(frontActor, "EndInteraction");
            Call(frontActor, "BeginInteraction");
            Assert.IsNull(P(frontActor, "HeldObject"));
            Assert.IsNull(P(rearActor, "HeldObject"));
            Assert.AreEqual(0, P(front, "PickupSide"));
            Assert.AreEqual(0, P(rear, "PickupSide"));
        }
        finally { ResetKeyboard(); }
    }

    static IEnumerator GrabFromSide(Component actor, Component station, int side)
    {
        var trigger = (BoxCollider)F(actor, "handTrigger");
        // The rear station follows a moving cable until contact. Recheck its current
        // location when positioning the normal hand trigger on the requested side.
        for (float until = Time.time + 3f; Time.time < until;)
        {
            Vector3 triggerOffset = Quaternion.Inverse(actor.transform.rotation) *
                (trigger.transform.TransformPoint(trigger.center) - actor.transform.position);
            Vector3 stance = station.GetComponent<BoxCollider>().bounds.center - triggerOffset;
            stance.x = station.transform.position.x - side * .13f;
            stance.y = .39f;
            Position(actor.gameObject, stance);
            float physicsTime = Time.fixedTime;
            do { yield return null; } while (Time.fixedTime == physicsTime);
            if (ReferenceEquals(P(actor, "SelectedObject"), station) &&
                Vector3.Dot(station.transform.position - actor.transform.position, actor.transform.right) * side > .035f)
                break;
        }
        Assert.AreSame(station, P(actor, "SelectedObject"), actor.name + " must select " + station.name);
        Assert.Greater(Vector3.Dot(station.transform.position - actor.transform.position, actor.transform.right) * side,
            .035f, "The grab must start from the intended side");
        Call(actor, "BeginInteraction");
        Assert.IsTrue((bool)P(actor, "IsPickingUp"));
        for (float until = Time.time + 5f; (bool)P(actor, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(station, P(actor, "HeldObject"), "Animation contact must complete the grab");
        Assert.AreEqual(side, P(station, "PickupSide"));
    }

    [UnityTest]
    public IEnumerator DemoLeftNozzleRightShoulder()
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        yield return CheckDemo(-1);
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator DemoRightNozzleLeftShoulder()
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        yield return CheckDemo(1);
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator DemoReversedRoles([Values(-1, 1)] int side)
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        yield return CheckDemo(side, true);
        yield return new ExitPlayMode();
    }

    static void OpenHoseDemo()
    {
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
    }

    [Test]
    public void DemoEffectsResolve()
    {
        OpenHoseDemo();
        var blockers = UnityEngine.Object.FindObjectsByType(T("TA.AdaptiveAnimation.DemoFireBarrierBlocker"), FindObjectsSortMode.None);
        Assert.AreEqual(5, blockers.Length);
        foreach (Component blocker in blockers)
        {
            Assert.IsNotNull(C(blocker.gameObject, "Fire"));
            Assert.IsNotNull(F(blocker, "blockerCollider"));
        }
        Assert.IsNotNull(GameObject.Find("VFX_SafeZone"));
    }

    [UnityTest]
    public IEnumerator DemoDoorInput()
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        ResetKeyboard();
        yield return WaitForHose(.6f);
        try
        {
            foreach (string doorName in new[] { "Door2_South", "Door2_North", "Door1_North", "Demo_InteractiveDoor" })
            {
                var door = C(GameObject.Find(doorName), "HGame.Objects.DoorInteractable");
                bool second = doorName.EndsWith("North");
                var p = GameObject.Find(second ? "Player2" : "Player1");
                var ctrl = C(p, "HPlayer.DoorInteractionController");
                var point = new[] { (Transform)Call(door, "GetInteractionPoint", 0),
                    (Transform)Call(door, "GetInteractionPoint", 1) }.OrderBy(t => t.position.x).First();
                Position(p, point.position - Vector3.right * .38f);
                p.GetComponent<Rigidbody>().rotation = point.rotation;
                yield return WaitForHose(.35f);
                KeyboardState(second ? "RightShift" : "E");
                yield return WaitForHose(.12f);
                KeyboardState();
                Assert.AreSame(door, P(ctrl, "ActiveTarget"), doorName);
                for (float until = Time.time + 6f; (bool)P(ctrl, "IsInteractingWithObject") && Time.time < until;)
                    yield return null;
                Assert.IsTrue((bool)P(door, "IsOpen"), doorName);
                Assert.IsFalse((bool)P(ctrl, "IsInteractingWithObject"));
            }
        }
        finally { ResetKeyboard(); }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator DemoSoloHoseRepeat([Values(false, true)] bool rear, [Values(false, true)] bool swap)
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        ResetKeyboard();
        yield return WaitForHose(.6f);
        var station = C(GameObject.Find(rear ? "Hose_RearGrip" : "HoseNozzle"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var actor = C(GameObject.Find(rear != swap ? "Player2" : "Player1"), "HPlayer.InteractionController");
        string key = rear != swap ? "RightCtrl" : "F";
        Vector3 stance = station.transform.position - Vector3.forward * .48f;
        stance.x += rear ? -.14f : .14f;
        stance.y = .68f;
        Position(actor.gameObject, stance);
        yield return WaitForHose(.3f);
        try
        {
            for (int i = 0; i < 4; i++)
            {
                Assert.AreSame(station, P(actor, "SelectedObject"), $"Selection {i} at {actor.transform.position:F3} grip={station.transform.position:F3}");
                KeyboardState(key);
                yield return WaitForHose(.1f);
                KeyboardState();
                yield return WaitForHose(1.7f);
                Assert.AreSame(station, P(actor, "HeldObject"), $"Grab {i} with {key} at {actor.transform.position:F3} grip={station.transform.position:F3}");
                KeyboardState(key);
                yield return WaitForHose(.1f);
                KeyboardState();
                yield return WaitForHose(i == 0 ? .12f : 1.2f);
                Assert.IsNull(P(actor, "HeldObject"));
            }
            var body = actor.GetComponent<Rigidbody>();
            var hose = P(station, "Hose");
            var hits = new RaycastHit[8];
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Vector3 origin = body.position + Vector3.up * .25f;
            Vector3 point = station.GetComponent<BoxCollider>().ClosestPoint(origin);
            wall.transform.position = (point + origin) * .5f;
            wall.transform.rotation = Quaternion.LookRotation(point - origin);
            wall.transform.localScale = new Vector3(1f, 1f, .02f);
            Physics.SyncTransforms();
            Assert.IsFalse((bool)Call(hose, "CanRegrab", body, station, hits), "A wall blocks the extra reach");
            UnityEngine.Object.Destroy(wall);
            Position(actor.gameObject, new Vector3(-8f, .68f, 2f));
            yield return WaitForHose(.25f);
            Assert.IsFalse((bool)Call(hose, "CanRegrab", body, station, hits), "No remote pickup");
            Assert.AreNotSame(station, P(actor, "SelectedObject"));

            // Return beside the settled grip, outside the forward hand trigger.
            // The original holder and then their partner must both be able to lift it.
            var partner = C(GameObject.Find(actor.name == "Player1" ? "Player2" : "Player1"), "HPlayer.InteractionController");
            var other = GameObject.Find(rear ? "HoseNozzle" : "Hose_RearGrip");
            foreach (var next in new[] { actor, partner })
            {
                yield return WaitForHose(.6f);
                Vector3 beside = station.transform.position;
                // A straight lateral approach to the centred nozzle puts the
                // second operator in the demo fire. Stay 72 cm away with the
                // grip behind the hand trigger, clear of the fire barrier.
                float side = beside.x >= other.transform.position.x ? 1f : -1f;
                beside += .72f * (rear ? Vector3.right * side : new Vector3(.6f * side, 0f, .8f));
                beside.y = .68f;
                Position(next.gameObject, beside);
                yield return WaitForHose(.25f);
                var hazard = C(next.gameObject, "DisasterSquad.PlayerHazard.PlayerFireHazardHandler");
                Assert.AreSame(station, P(next, "SelectedObject"), "Loose grip detectable beside player");
                string grab = next.name == "Player1" ? "F" : "RightCtrl";
                KeyboardState(grab);
                yield return WaitForHose(.1f);
                Assert.IsTrue((bool)P(next, "IsPickingUp"), "Pickup starts on return");
                KeyboardState();
                yield return WaitForHose(1.7f);
                Assert.AreEqual(0, P(hazard, "CurrentFireHits"), "Fire must not interrupt this pickup test");
                Assert.AreSame(station, P(next, "HeldObject"),
                    $"{next.name} returning to {station.name} at {next.transform.position:F3}, grip {station.transform.position:F3}, other {other.transform.position:F3}");
                KeyboardState(grab);
                yield return WaitForHose(.1f);
                KeyboardState();
                Assert.IsNull(P(next, "HeldObject"));
                Position(next.gameObject, new Vector3(-8f, .68f, 2f));
                yield return WaitForHose(.3f);
            }
        }
        finally { ResetKeyboard(); }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator DemoHoseGrabAgain([Values(false, true)] bool swap)
    {
        OpenHoseDemo();
        yield return new EnterPlayMode();
        ResetKeyboard();
        yield return WaitForHose(.5f);
        var front = C(GameObject.Find("HoseNozzle"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var rear = C(GameObject.Find("Hose_RearGrip"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var a = C(GameObject.Find("Player1"), "HPlayer.InteractionController");
        var b = C(GameObject.Find("Player2"), "HPlayer.InteractionController");
        if (swap) (a, b) = (b, a);
        yield return DemoPickup(a, front, swap ? 1 : -1);
        yield return DemoPickup(b, rear, swap ? -1 : 1);
        Position(a.gameObject, new Vector3(-1.15f, .68f, .65f));
        Position(b.gameObject, new Vector3(-1.15f, .68f, -.4f));
        yield return WaitForHose(.75f);
        try
        {
            KeyboardState("F");
            yield return WaitForHose(.1f);
            KeyboardState();
            yield return WaitForHose(1f);
            Assert.IsNull(P(a, "HeldObject"));
            Assert.IsNull(P(b, "HeldObject"));
            Assert.AreSame(front, P(a, "SelectedObject"));
            Assert.AreSame(rear, P(b, "SelectedObject"));
            KeyboardState("F", "RightCtrl");
            yield return WaitForHose(.1f);
            KeyboardState();
            yield return WaitForHose(2f);
            Assert.AreSame(front, P(a, "HeldObject"));
            Assert.AreSame(rear, P(b, "HeldObject"));
        }
        finally { ResetKeyboard(); }
        yield return new ExitPlayMode();
    }

    static IEnumerator CheckDemo(int side, bool swap = false)
    {
        ResetKeyboard();
        yield return WaitForHose(.5f);
        var front = C(GameObject.Find("HoseNozzle"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var rear = C(GameObject.Find("Hose_RearGrip"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var a = C(GameObject.Find("Player1"), "HPlayer.InteractionController");
        var b = C(GameObject.Find("Player2"), "HPlayer.InteractionController");
        if (swap) (a, b) = (b, a);
        string shot = (swap ? "Swap" : "") + side;
        var originalHands = new[] { a, b }.SelectMany(actor =>
            ((GameObject)F(C(actor.gameObject, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals"))
                .GetComponentsInChildren<SkinnedMeshRenderer>())
            .Where(r => r.enabled && (r.name == "Tangan" || r.name.Contains("telapak")))
            .ToDictionary(r => r, r => r.sharedMesh);
        Assert.AreEqual(2, originalHands.Count);
        var outlet = front.transform.Find("HoseEnd/WaterCanon");
        Vector3 sprayOrigin = front.transform.InverseTransformPoint(outlet.position);
        Vector3 sprayAxis = front.transform.InverseTransformDirection(outlet.forward);
        // The pose solver may rotate bones, but must preserve the authored arm lengths.
        var arms = new[] { a, b }.SelectMany(actor =>
            ((GameObject)F(C(actor.gameObject, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals"))
                .GetComponentsInChildren<Transform>())
            .Where(t => t.name.StartsWith("hand.") || t.name.StartsWith("forearm."))
            .ToDictionary(t => t, t => (t.localPosition, t.localScale));
        yield return DemoPickup(a, front, side);
        yield return DemoPickup(b, rear, -side);
        Vector3 leader = new Vector3(-1.15f, .68f, .65f);
        Position(a.gameObject, leader);
        Position(b.gameObject, leader - Vector3.forward * 1.05f);
        yield return WaitForHose(.75f);
        var surface = GameObject.Find("Demo Hose Surface").GetComponent<MeshFilter>();
        var cable = GameObject.Find("Hose").transform;
        float diameter = cable.Find("Connector0").lossyScale.x;
        Assert.AreEqual(.30f, diameter, .0001f);
        var vertices = surface.sharedMesh.vertices;
        for (int i = 0; i < vertices.Length; i += 16)
            Assert.AreEqual(diameter, surface.transform.TransformVector(vertices[i + 8] - vertices[i]).magnitude, .0001f);
        var mid = (a.transform.position + b.transform.position) * .5f + Vector3.up * .44f;
        CaptureShoulder("Temp/DemoHose-" + shot + ".png", mid, new Vector3(side * 2.08f, 1.5f, 2.65f));
        CaptureShoulder("Temp/DemoHose-Rear-" + shot + ".png", b.transform.position + Vector3.up * .42f,
            new Vector3(-side * 1.65f, -.39f, 1.4f));
        CaptureShoulder("Temp/DemoHose-Front-" + shot + ".png", a.transform.position + Vector3.up * .39f,
            new Vector3(side * .27f, .18f, 1.94f));
        CaptureShoulder("Temp/DemoHose-Top-" + shot + ".png", mid, new Vector3(-.1f, 4, 1));
        CaptureShoulder("Temp/DemoHose-Grip-" + shot + ".png", a.transform.position + Vector3.up * .33f,
            new Vector3(side * 1.31f, .48f, .84f));
        var gaps = new System.Collections.Generic.List<float>();
        CheckDemoContact(a, side, surface, gaps);
        CheckDemoContact(b, -side, surface, gaps);
        CheckNozzleGeometry(a.gameObject, front.gameObject);
        CheckNozzleGeometry(b.gameObject, front.gameObject);
        var before = a.transform.position;
        try
        {
            KeyboardState("W", "UpArrow");
            yield return WaitForHose(.35f);
            Assert.Greater(Vector3.ProjectOnPlane(a.transform.position - before, Vector3.up).magnitude, .06f);
            CaptureShoulder("Temp/DemoHose-Move-" + shot + ".png",
                (a.transform.position + b.transform.position) * .5f + Vector3.up * .42f,
                new Vector3(-side * 2.00f, .77f, 1.75f));
            Assert.AreEqual(side, P(front, "PickupSide"));
            Assert.AreEqual(-side, P(rear, "PickupSide"));
            Assert.Less(Vector3.Distance(sprayOrigin, front.transform.InverseTransformPoint(outlet.position)), .0001f);
            Assert.Less(Vector3.Distance(sprayAxis, front.transform.InverseTransformDirection(outlet.forward)), .0001f);
            foreach (var pair in arms)
            {
                Assert.AreEqual(pair.Value.localPosition, pair.Key.localPosition, pair.Key.name + " length");
                Assert.AreEqual(pair.Value.localScale, pair.Key.localScale, pair.Key.name + " scale");
            }
            CheckDemoContact(a, side, surface, gaps);
            CheckDemoContact(b, -side, surface, gaps);
            CheckNozzleGeometry(a.gameObject, front.gameObject);
            CheckNozzleGeometry(b.gameObject, front.gameObject);

            Vector3 initialAim = outlet.forward;
            KeyboardState(swap ? "P" : "J");
            yield return WaitForHose(.2f);
            KeyboardState();
            yield return WaitForHose(.3f);
            Assert.Greater(Vector3.Angle(initialAim, outlet.forward), 3f, "Nozzle turns on aim input");
            CheckDemoContact(a, side, surface, gaps);
            CheckNozzleGeometry(a.gameObject, front.gameObject);

            var hose = P(front, "Hose");
            for (int step = 0; step < 14; step++) Call(hose, "StepPressure", true, .1f);
            yield return WaitForHose(.35f);
            Assert.IsTrue((bool)P(F(hose, "water"), "IsShooting"), "Sample while the nozzle is spraying");
            CheckDemoContact(a, side, surface, gaps);
            CheckDemoContact(b, -side, surface, gaps);
        }
        finally { ResetKeyboard(); }
        Call(a, "EndInteraction");
        Call(a, "BeginInteraction");
        yield return WaitForHose(.35f);
        Assert.IsFalse(surface.GetComponent<MeshRenderer>().enabled);
        Assert.AreEqual(diameter, cable.Find("Part_9_Conn").lossyScale.x, .0001f);
        var point = cable.Find("Point0");
        Assert.AreEqual(diameter, point.lossyScale.x, .0001f);
        Assert.AreEqual(.15f, point.GetComponent<SphereCollider>().radius * diameter, .0001f);
        Assert.IsFalse(rear.GetComponentInChildren<MeshRenderer>().forceRenderingOff);
        Assert.AreEqual(0, P(front, "PickupSide"));
        Assert.AreEqual(0, P(rear, "PickupSide"));
        foreach (var pair in originalHands) Assert.AreSame(pair.Value, pair.Key.sharedMesh);
        Assert.IsNull(GameObject.Find("Demo Nozzle Barrel"));
        Assert.Less(Vector3.Distance(sprayOrigin, front.transform.InverseTransformPoint(outlet.position)), .0001f);
        Assert.That(gaps, Has.All.InRange(-.015f, .008f), "Palm, finger and barrel contact at rest and in motion");
    }

    static IEnumerator DemoPickup(Component actor, Component station, int side)
    {
        // Both triggers overlap at the demo hydrant. Isolate the selected station,
        // then use the real animation event to acquire it.
        var pos = station.GetComponent<Rigidbody>().position - Vector3.right * (side * .14f) - Vector3.forward * .42f;
        pos.y = .68f;
        Position(actor.gameObject, pos);
        Assert.AreEqual(side, Call(station, "SideRelativeTo", actor.transform), actor.name + " initial side");
        Call(actor, "BeginPickup", station);
        Assert.IsTrue((bool)P(actor, "IsPickingUp"));
        for (float until = Time.time + 5f; (bool)P(actor, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(station, P(actor, "HeldObject"));
        Assert.AreEqual(side, P(station, "PickupSide"));
    }

    internal static (float left, float right) MeasureNozzleWrists(Component actor)
    {
        var station = (Component)P(actor, "HeldObject");
        Assert.NotNull(station);
        Assert.AreEqual("Front", P(station, "Role").ToString());
        Assert.AreSame(actor, P(station, "Holder"));
        var presentation = station.GetType().GetProperty("Presentation", Flags).GetValue(station);
        var pose = F(presentation, "frontPose");
        var handle = (Transform)F(F(presentation, "tube"), "handle");
        Assert.IsTrue(handle.gameObject.activeInHierarchy);
        var visual = (GameObject)F(C(actor.gameObject, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals");
        var bones = visual.GetComponentsInChildren<Transform>();

        // Brace targets the visible skeleton directly. The shorter driver rig uses
        // an approach offset and its own hand mapping, even for the same holder.
        float Error(string bone, int sign)
        {
            var wrist = bones.Single(t => t.name == bone);
            var target = (Vector3)Call(pose, "FrontWrist", station, handle.position, sign);
            return Vector3.Distance(wrist.position, target);
        }
        return (Error("hand.L", -1), Error("hand.R", 1));
    }

    internal static void CheckDemoContact(Component actor, int side, MeshFilter surface, System.Collections.Generic.List<float> gaps)
    {
        var grip = actor.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"));
        Assert.Greater((float)F(grip, "currentWeight"), .95f);
        var animator = actor.GetComponent<Animator>();
        Assert.AreEqual("DemoHoseHold", animator.GetCurrentAnimatorClipInfo(animator.GetLayerIndex("Hose Layer"))[0].clip.name);
        var visual = (GameObject)F(C(actor.gameObject, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals");
        var bones = visual.GetComponentsInChildren<Transform>();
        var head = bones.First(t => t.name == "spine.006");
        Assert.Less(side * actor.transform.InverseTransformDirection(head.up).x, -.06f, actor.name + " head tilt");
        bool rear = P(P(actor, "HeldObject"), "Role").ToString() == "Back";
        var hand = visual.GetComponentsInChildren<SkinnedMeshRenderer>()
            .First(r => r.enabled && (r.name == "Tangan" || r.name.Contains("telapak")));
        Assert.AreEqual(0, hand.sharedMesh.GetBlendShapeIndex("HoseGrip"));
        Assert.Greater(hand.GetBlendShapeWeight(0), 95f);
        var mesh = new Mesh();
        try
        {
            hand.BakeMesh(mesh, true);
            var verts = surface.sharedMesh.vertices.Select(surface.transform.TransformPoint).ToArray();
            var palms = mesh.vertices.Select(hand.transform.TransformPoint).ToArray();
            var barrel = GameObject.Find("Demo Nozzle Barrel").transform;
            Vector3 start = barrel.TransformPoint(Vector3.down);
            Vector3 end = barrel.TransformPoint(Vector3.up);
            if (!rear)
            {
                var errors = MeasureNozzleWrists(actor);
                Debug.Log($"Demo nozzle {actor.name} side {side} frame {Time.frameCount} visible wrists L={errors.left:F5}m R={errors.right:F5}m");
                Assert.IsTrue(errors.left < .04f, actor.name + " nozzle hand.L must be below 4 cm");
                Assert.IsTrue(errors.right < .04f, actor.name + " nozzle hand.R must be below 4 cm");
                Transform tip = ((Component)P(actor, "HeldObject")).transform.Find("CableContactMale/male");
                Vector3 local = actor.transform.InverseTransformPoint(tip.position);
                Assert.Less(Mathf.Abs(local.x + .04f), .08f, "Nozzle centred in front of the operator");
                Assert.Greater(local.z, .60f, "Nozzle projects ahead of both hands");
                Assert.Less(Vector3.Distance(end, tip.position), .001f, "Nozzle tip alignment");
                Vector3 socket = (verts[verts.Length - 16] + verts[verts.Length - 8]) * .5f;
                Vector3 previous = (verts[verts.Length - 32] + verts[verts.Length - 24]) * .5f;
                Assert.Less(Vector3.Distance(start, socket), .001f, "Hose meets barrel");
                Assert.Greater(Vector3.Dot((socket - previous).normalized, barrel.up), .999f, "No bend at nozzle");
                Assert.Greater(Vector3.Dot(barrel.up, tip.forward), .999f, "Barrel follows nozzle");
                Transform outlet = ((Component)P(actor, "HeldObject")).transform.Find("HoseEnd/WaterCanon");
                Assert.Greater(Vector3.Dot(outlet.forward, barrel.up), .999f, "Spray follows barrel");
                Assert.Less(Vector3.Cross(outlet.position - tip.position, barrel.up).magnitude, .002f, "Spray centred on barrel");
                Assert.AreEqual(.3f, barrel.lossyScale.x, .0001f);
            }
            foreach (int sign in new[] { side, -side })
            {
                var wrist = bones.First(t => t.name == (sign < 0 ? "hand.L" : "hand.R"));
                int ring = sign == side ? 25 : 35;
                float gap = float.PositiveInfinity;
                float fingers = float.PositiveInfinity;
                Transform handle = GameObject.Find("Demo Nozzle Handle").transform;
                Vector3 from = handle.TransformPoint(Vector3.down);
                Vector3 to = handle.TransformPoint(Vector3.up);
                if (!rear)
                {
                    Vector3 rel = actor.transform.InverseTransformPoint(wrist.position);
                    Assert.Greater(sign * (rel.x + .04f), .07f, "Hands brace opposite sides of nozzle");
                    Assert.Greater(rel.z, .16f, "Both hands held in front");
                }
                var inv = Quaternion.Inverse(wrist.rotation);
                foreach (var p in palms)
                {
                    Vector3 q = inv * (p - wrist.position);
                    if (q.y < .025f || q.sqrMagnitude > .037f) continue;
                    bool pad = q.y <= .085f && Mathf.Abs(q.z) <= .065f && q.sqrMagnitude <= .0225f;
                    if (!rear)
                    {
                        float along = Mathf.Clamp(Vector3.Dot(p - from, handle.up), 0f, (to - from).magnitude);
                        float d = Vector3.Distance(p, from + handle.up * along) - handle.lossyScale.x * .5f;
                        if (pad) gap = Mathf.Min(gap, d);
                        if (q.y > .09f) fingers = Mathf.Min(fingers, d);
                        continue;
                    }
                    for (int k = (ring-6)*16; k <= (ring+6)*16; k += 16)
                    {
                        Vector3 center = (verts[k] + verts[k+8]) * .5f;
                        float radius = Vector3.Distance(verts[k], center);
                        float distance = Vector3.Distance(p, center) - radius;
                        if (pad)
                            gap = Mathf.Min(gap, distance);
                        if (q.y > .09f) fingers = Mathf.Min(fingers, distance);
                    }
                }
                Debug.Log($"Demo hose contact {actor.name} side {side} {wrist.name}, gap {gap:F4} m fingers {fingers:F4}");
                gaps.Add(gap);
                gaps.Add(fingers);
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(mesh); }
    }

    static void CheckHoseSidePose(Component hose, GameObject front, GameObject rear, int frontSide)
    {
        CheckMovingContacts(front);
        CheckMovingContacts(rear);
        var frontVisual = (GameObject)F(C(front, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals");
        var frontBones = frontVisual.GetComponentsInChildren<Transform>();
        var wristCenter = (frontBones.First(t => t.name == "hand.L").position +
            frontBones.First(t => t.name == "hand.R").position) * .5f;
        Assert.Greater(frontSide * Vector3.Dot(wristCenter - front.transform.position, front.transform.right), .035f,
            "The front operator must visibly hold the nozzle on the selected side");
        var rearVisual = (GameObject)F(C(rear, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals");
        string shoulderName = frontSide < 0 ? "upper_arm.R" : "upper_arm.L";
        var shoulder = rearVisual.GetComponentsInChildren<Transform>().First(t => t.name == shoulderName);
        var cablePoint = (Transform)Call(hose, "GetRearHosePoint");
        Assert.IsNotNull(cablePoint);
        Assert.Greater(-frontSide * Vector3.Dot(cablePoint.position - rear.transform.position, rear.transform.right),
            .035f, "The physical rear cable must cross the selected shoulder");
        Assert.Less(Mathf.Abs(cablePoint.position.y - shoulder.position.y), .075f,
            "The hose must be carried at shoulder height");
        var jacket = rearVisual.GetComponentsInChildren<SkinnedMeshRenderer>().First(r => r.enabled && r.name.EndsWith("Baju"));
        var mesh = new Mesh();
        try
        {
            jacket.BakeMesh(mesh, true);
            float radius = (float)F(F(hose, "cable"), "size") * .5f;
            float gap = mesh.vertices.Min(v => Vector3.Distance(jacket.transform.TransformPoint(v), cablePoint.position)) - radius;
            Assert.That(gap, Is.InRange(-.015f, .065f), "Hose surface must rest against the padded shoulder");
        }
        finally { UnityEngine.Object.DestroyImmediate(mesh); }
    }

    [UnityTest]
    public IEnumerator PressureRolesReelExtinguishingAndKnockback()
    {
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        ResetKeyboard();
        for (float until = Time.time + .3f; Time.time < until;) yield return null;
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        Assert.NotNull(p1); Assert.NotNull(p2);
        var a = C(p1, "HPlayer.InteractionController"); var b = C(p2, "HPlayer.InteractionController");
        var front = GameObject.Find("HoseNozzle"); var rear = GameObject.Find("Hose_RearGrip");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        var fg = C(front, "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var rg = C(rear, "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var water = C(front, "HGame.Objects.HoseWaterController");
        Debug.Log("HOSE phase setup: " + hose + " / " + water);
        // RearStance reads the Transform before the next interpolated physics frame.
        static void PlaceOperator(GameObject player, Vector3 point)
        {
            player.transform.SetPositionAndRotation(point, Quaternion.identity);
            Position(player, point);
        }
        var stance = new Vector3(front.transform.position.x, .35f, front.transform.position.z - .45f);
        PlaceOperator(p1, stance);
        Call(a, "PickUpObject", fg);
        Call(hose, "StepPressure", true, .1f);
        Assert.AreEqual(0f, P(hose, "Pressure"), "One player cannot spray");
        Call(water, "ToggleShooting");
        Assert.IsFalse((bool)P(water, "IsShooting"), "Legacy toggle cannot bypass the second role");
        Call(b, "PickUpObject", fg);
        Assert.IsNull(P(b, "HeldObject"), "Nozzle cannot be stolen");
        PlaceOperator(p2, (Vector3)Call(hose, "RearStance"));
        Call(b, "PickUpObject", rg);
        Physics.SyncTransforms();
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
        Debug.Log("HOSE phase team ready");
        // Gameloop raises pressure by 0.50/s and bleeds 0.55/s. Stay below the 1.25 burst.
        for (int i = 0; i < 14; i++) Call(hose, "StepPressure", true, .1f);
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(.7f).Within(.002f));
        Assert.AreEqual(0, P(hose, "BurstCount"));
        Assert.IsTrue((bool)P(water, "IsShooting"));
        var vfx = (Component)F(water, "waterFX");
        float highSpawn = (float)Call(vfx, "GetFloat", "SpawnRate");
        for (int i = 0; i < 6; i++) Call(hose, "StepPressure", false, .1f);
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(.37f).Within(.002f));
        Assert.Less((float)Call(vfx, "GetFloat", "SpawnRate"), highSpawn, "Release must visibly reduce flow");
        for (int i = 0; i < 20; i++) Call(hose, "StepPressure", false, .1f);
        Assert.AreEqual(0f, P(hose, "Pressure"));
        Assert.IsFalse((bool)P(water, "IsShooting"));
        Debug.Log("HOSE phase pressure decay passed");
        float initialLength = (float)P(hose, "HoseLength");
        Call(hose, "ToggleReel", a, 1);
        Assert.AreEqual(0, P(hose, "ReelDirection"), "Only rear can change length");
        Call(hose, "ToggleReel", b, 1);
        Call(hose, "StepReel", 2f);
        float extendedLength = (float)P(hose, "HoseLength");
        Assert.That(extendedLength, Is.EqualTo(initialLength + 3f).Within(.01f));
        var cable = front.GetComponentInParent(T("HPhysic.PhysicCable"));
        Assert.IsNotNull(cable, "Scene hose must retain cable reference");
        Debug.Log("HOSE reel length=" + extendedLength + " joints=" + cable.GetComponentsInChildren<SpringJoint>().Length);
        // Avoid capturing iterator locals across EnterPlayMode's domain reload.
        foreach (var joint in cable.GetComponentsInChildren<SpringJoint>())
            if (joint.connectedBody && joint.connectedBody.transform.IsChildOf(cable.transform))
                Assert.Greater(joint.maxDistance, 0f, "Physical cable joints must change length");
        Call(hose, "ToggleReel", b, 1);
        Assert.AreEqual(0, P(hose, "ReelDirection"), "Second press stops the toggle");
        Call(hose, "ToggleReel", b, -1); Call(hose, "StepReel", .5f);
        Assert.That((float)P(hose, "HoseLength"), Is.EqualTo(extendedLength - .75f).Within(.01f));
        Call(hose, "ToggleReel", b, 1); Call(hose, "StepReel", 100f);
        Assert.AreEqual(18f, P(hose, "HoseLength"));
        Assert.AreEqual(0, P(hose, "ReelDirection"));
        // Take up excess slack before resuming the physics simulation.
        Call(hose, "ToggleReel", b, -1);
        Call(hose, "StepReel", 8f);
        Call(hose, "ToggleReel", b, -1);
        Assert.That((float)P(hose, "HoseLength"), Is.EqualTo(6f).Within(.01f));
        Vector3 aim = (Vector3)P(hose, "AimDirection");
        Call(hose, "ApplyAim", b, Vector2.one, .2f);
        Assert.AreEqual(aim, P(hose, "AimDirection"), "Rear must not steer the nozzle");
        Call(hose, "ApplyAim", a, Vector2.up, .2f);
        Assert.That(Vector3.Angle(aim, (Vector3)P(hose, "AimDirection")), Is.LessThan(.01f), "Vertical aim input must not pitch the nozzle up");
        Assert.That(Mathf.Abs(((Vector3)P(hose, "AimDirection")).y), Is.LessThan(.0001f));
        Call(hose, "ApplyAim", a, Vector2.down, .2f);
        Assert.That(Vector3.Angle(aim, (Vector3)P(hose, "AimDirection")), Is.LessThan(.01f), "Vertical aim input must not pitch the nozzle down");
        Call(hose, "ApplyAim", a, Vector2.right, .2f);
        Vector3 turnedRight = (Vector3)P(hose, "AimDirection");
        Assert.That(Mathf.Abs(turnedRight.y), Is.LessThan(.0001f), "Horizontal turning must remain level");
        Assert.Greater(Vector3.SignedAngle(aim, turnedRight, Vector3.up), 30f, "Horizontal right aim must turn swiftly");
        Call(hose, "ApplyAim", a, Vector2.left, .2f);
        Assert.That(Vector3.Angle(aim, (Vector3)P(hose, "AimDirection")), Is.LessThan(.1f), "Horizontal left aim must return to start");
        // Turn away from the initial wall and let the physical nozzle follow the aim.
        Call(hose, "ApplyAim", a, Vector2.right, .58f);
        for (float until = Time.time + .5f; Time.time < until;) yield return null;

        // Exercise the existing Fire.TryExtinguish path, including an obstruction and a non-fire trigger.
        var origin = (Transform)F(water, "raycastOrigin");
        Assert.Less(Vector3.Angle(origin.forward, (Vector3)P(hose, "AimDirection")), 1f);
        var fireGo = new GameObject("HoseTargetFire");
        fireGo.transform.position = origin.position + origin.forward * 1.5f - Vector3.up * .35f;
        var fireCollider = fireGo.AddComponent<BoxCollider>(); fireCollider.size = Vector3.one; fireCollider.isTrigger = true;
        var fire = fireGo.AddComponent(T("Fire"));
        var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        blocker.transform.position = origin.position + origin.forward * .6f;
        blocker.transform.rotation = origin.rotation;
        blocker.transform.localScale = new Vector3(1, 1, .1f);
        Physics.SyncTransforms();
        for (int i = 0; i < 16; i++) Call(hose, "StepPressure", true, .1f);
        Assert.That((float)P(water, "Flow"), Is.EqualTo(.8f).Within(.002f));
        Call(water, "HandleFireExtinguishing");
        Assert.AreEqual(1f, Call(fire, "GetIntensity"), "Wall blocks the stream");
        blocker.GetComponent<Collider>().isTrigger = true; Physics.SyncTransforms();
        for (int i = 0; i < 100; i++) Call(water, "HandleFireExtinguishing");
        Assert.LessOrEqual((float)Call(fire, "GetIntensity"), 0f, "Existing fire extinguishes; non-fire triggers do not obstruct");
        UnityEngine.Object.Destroy(blocker); UnityEngine.Object.Destroy(fireGo);
        for (float until = Time.time + .8f; Time.time < until;) yield return null;
        Assert.AreEqual(0, P(hose, "BurstCount"));
        Assert.IsTrue((bool)P(water, "IsShooting"), "Check both hands while water is flowing");
        var hold = UnityEditor.AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Arts/Character/Using_Fire_Hose.anim");
        Assert.IsNotNull(hold);
        foreach (var player in new[] { p1, p2 })
        {
            CheckMovingContacts(player);
            var animator = player.GetComponent<Animator>();
            int layer = animator.GetLayerIndex("Hose Layer");
            Assert.Greater(animator.GetLayerWeight(layer), .95f, player.name);
            Assert.AreSame(hold, animator.GetCurrentAnimatorClipInfo(layer).Single().clip, player.name);
        }
        Capture("Temp/CooperativeHose-Team.png", p1.transform.position + Vector3.up * .4f);

        // Bleed the remaining flow, then straddle 1.25 without relying on float equality.
        for (int i = 0; i < 16; i++) Call(hose, "StepPressure", false, .1f);
        for (int i = 0; i < 24; i++) Call(hose, "StepPressure", true, .1f);
        Call(hose, "StepPressure", true, .08f);
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(1.24f).Within(.002f));
        Assert.AreEqual(0, P(hose, "BurstCount"));
        Call(hose, "StepPressure", true, .04f);
        Assert.AreEqual(1, P(hose, "BurstCount"));
        Assert.AreEqual(0f, P(hose, "Pressure"));
        Assert.IsNull(P(a, "HeldObject")); Assert.IsNull(P(b, "HeldObject"));
        Assert.IsFalse((bool)P(water, "IsShooting"));
        var mover = C(p1, "ThirdPersonPlayerController");
        Assert.IsTrue((bool)P(mover, "IsKnockedBack"));
        Vector3 before = p1.transform.position;
        for (float until = Time.time + 1.3f; Time.time < until;) yield return null;
        Assert.Greater(Vector3.Distance(before, p1.transform.position), .2f, "Front player must actually recoil");
        Assert.IsFalse((bool)P(mover, "IsKnockedBack"), "Movement control must recover");

        PlaceOperator(p2, stance);
        Call(b, "PickUpObject", fg);
        PlaceOperator(p1, (Vector3)Call(hose, "RearStance"));
        Call(a, "PickUpObject", rg); Physics.SyncTransforms();
        Assert.AreSame(b, P(hose, "FrontPlayer")); Assert.AreSame(a, P(hose, "RearPlayer"));
        Assert.IsTrue((bool)P(hose, "HasTeam"), "Roles must work when players swap");
        ((Behaviour)a).enabled = false;
        Assert.IsFalse((bool)P(hose, "HasTeam")); Assert.IsNull(P(b, "HeldObject"));
        Assert.IsNull(P(C(p2, "ThirdPersonPlayerController"), "CooperativeHose"));
        yield return new ExitPlayMode();
    }
}
