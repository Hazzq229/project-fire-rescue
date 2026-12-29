using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

// Exercise the destination scene's saved setup, rather than the adaptive demo fixtures.
public class GameloopMigrationTests
{
    const string Scene = "Assets/Scenes/Gameloop_Demo.unity";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static Component C(GameObject go, string type) => go.GetComponent(T(type));
    static object P(object o, string name) => o.GetType().GetProperty(name).GetValue(o);
    static object F(object o, string name) => o.GetType().GetField(name, Flags).GetValue(o);
    static object Call(object o, string name, params object[] args) => o.GetType().GetMethods(Flags)
        .First(m => m.Name == name && m.GetParameters().Length == args.Length &&
            m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(v => v)).Invoke(o, args);
    static object HoseCheck(string name, params object[] args) => typeof(CooperativeHoseTests)
        .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
    static void Keys(params string[] keys) => HoseCheck("KeyboardState", new object[] { keys });
    static void Position(GameObject go, Vector3 point, Quaternion rotation)
    {
        go.transform.SetPositionAndRotation(point, rotation);
        var body = go.GetComponent<Rigidbody>();
        body.position = point; body.rotation = rotation;
        if (!body.isKinematic) body.velocity = Vector3.zero;
        Physics.SyncTransforms();
    }
    static IEnumerator Wait(float seconds)
    {
        for (float until = Time.time + seconds; Time.time < until;) yield return null;
    }
    static IEnumerator WaitInteraction(Component controller)
    {
        for (float until = Time.time + 10f; (bool)P(controller, "IsInteractingWithObject") && Time.time < until;) yield return null;
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (Application.isPlaying)
        {
            HoseCheck("ResetKeyboard");
            yield return new ExitPlayMode();
        }
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
    }

    [UnityTest]
    public IEnumerator MenuKeyboardJoinPreservesAssignmentsIntoGameloop()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        yield return Wait(.4f);
        var menu = (Component)UnityEngine.Object.FindObjectOfType(T("MainMenuUIManager"));
        Assert.NotNull(menu);
        Call(menu, "ShowCharacterSelect");
        Keys("A"); yield return Wait(.2f); Keys(); yield return Wait(.2f);
        Keys("LeftArrow"); yield return Wait(.2f); Keys(); yield return Wait(.2f);
        Assert.IsTrue((bool)T("LocalCoopSession").GetMethod("IsJoined").Invoke(null, new object[] { 0 }));
        Assert.IsTrue((bool)T("LocalCoopSession").GetMethod("IsJoined").Invoke(null, new object[] { 1 }));
        Call(menu, "StartGame");
        yield return Wait(.6f);
        Assert.AreEqual("Gameloop_IJUN", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        Assert.IsTrue((bool)P(C(GameObject.Find("FR_Level_1"), "TA.AdaptiveAnimation.AdaptiveSceneProps"), "IsReady"));
        var basePlayer = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player.prefab");
        var baseController = basePlayer.GetComponent<Animator>().runtimeAnimatorController;
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(name); Assert.NotNull(player);
            bool isSecond = name == "Player2";
            var input = C(player, "UnityEngine.InputSystem.PlayerInput");
            Assert.AreEqual(isSecond ? "KeyboardArrows" : "KeyboardWASD", P(input, "currentControlScheme"));
            Assert.AreEqual("Player", P(P(input, "currentActionMap"), "name"));
            Assert.IsNotNull(C(player, "ThirdPersonPlayerController"));
            var animator = player.GetComponent<Animator>();
            Assert.AreSame(baseController, animator.runtimeAnimatorController);

            var slot = C(player, "TA.AdaptiveAnimation.CharacterModelSlot");
            Assert.AreEqual(isSecond ? "Kucing" : "Rubah_P1", ((GameObject)F(slot, "appliedModel")).name);
            string helmetName = (string)F(slot, "headgearMeshName");
            var appearance = (GameObject)F(slot, "generatedVisuals");
            Assert.AreSame(animator, F(C(appearance, "TA.AdaptiveAnimation.CharacterModelAnimatorMirror"), "sourceAnimator"));
            var skins = appearance.GetComponentsInChildren<SkinnedMeshRenderer>();
            var helmet = skins.Single(r => r.name == helmetName);
            Assert.IsTrue(helmet.enabled);
            Assert.IsNotNull(helmet.sharedMesh);
            if (isSecond)
            {
                var eyes = skins.Single(r => r.name == "Kucing Rig | Mata");
                Assert.IsTrue(eyes.enabled);
                CollectionAssert.AreEquivalent(new[] { "Kucing_Sclera", "Kucing_Iris", "Kucing_Pupil" },
                    eyes.sharedMaterials.Select(material => material.name));
                Assert.IsTrue(eyes.sharedMaterials.All(material => material.GetFloat("_Cull") == 0f),
                    "The cat must inherit its two-sided eye materials from the imported model");
            }
        }

        var badak = CheckLevelSurvivors();
        var start = badak.transform.position;
        float deadline = Time.time + 8f;
        while (Vector3.ProjectOnPlane(badak.transform.position - start, Vector3.up).sqrMagnitude < .25f * .25f &&
               Time.time < deadline)
            yield return null;
        Assert.That(Vector3.ProjectOnPlane(badak.transform.position - start, Vector3.up).magnitude,
            Is.GreaterThanOrEqualTo(.25f), "Badak must move on the authored NavMesh");
    }

    static Behaviour CheckLevelSurvivors()
    {
        var victims = UnityEngine.Object.FindObjectsOfType(T("VictimAI")).Cast<Behaviour>().ToArray();
        Assert.AreEqual(4, victims.Length);
        var manager = UnityEngine.Object.FindObjectOfType(T("GameManager"));
        CollectionAssert.AreEquivalent(victims, (IList)F(manager, "activeVictims"));

        foreach (var victim in victims) Assert.IsTrue(victim.isActiveAndEnabled, victim.name);
        CollectionAssert.AreEquivalent(new[] { "TupaiSurvivor", "TupaiSurvivor", "TupaiSurvivor", "BadakSurvivor" },
            victims.Select(victim => victim.GetComponentInChildren<Animator>().runtimeAnimatorController.name));
        var badak = victims.Single(victim => victim.name == "Badak - Survivor");
        var agent = badak.GetComponent<UnityEngine.AI.NavMeshAgent>();
        Assert.IsTrue(agent && agent.enabled && agent.isOnNavMesh, "Badak must bind to the interior NavMesh");
        var animator = badak.GetComponentInChildren<Animator>();
        CollectionAssert.AreEquivalent(new[] { "Idle", "Jalan Santai", "Lari Panik", "Sesak lalu Pingsan", "Sadar Kembali" },
            animator.runtimeAnimatorController.animationClips.Select(clip => clip.name));

        var camera = Camera.main;
        Assert.NotNull(camera, "The shared gameplay camera must render the initial view for both players");
        const float margin = .04f;
        var capsule = badak.GetComponent<CapsuleCollider>();
        Vector3 head = capsule.bounds.center + Vector3.up * (capsule.bounds.extents.y * .78f);
        Vector3 viewport = camera.WorldToViewportPoint(head);
        Assert.Greater(viewport.z, camera.nearClipPlane, "Badak camera depth");
        Assert.That(viewport.x, Is.InRange(margin, 1f - margin), "Badak horizontal viewport position");
        Assert.That(viewport.y, Is.InRange(margin, 1f - margin), "Badak vertical viewport position");
        return badak;
    }

    [UnityTest]
    public IEnumerator SpawnedPlayersKeepModelsMoveIndependentlyAndDash()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        yield return Wait(.4f);
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        Assert.NotNull(p1); Assert.NotNull(p2);
        Assert.AreEqual(2, UnityEngine.Object.FindObjectsOfType(T("UnityEngine.InputSystem.PlayerInput")).Length);
        foreach (var player in new[] { p1, p2 })
        {
            var input = C(player, "UnityEngine.InputSystem.PlayerInput");
            Assert.AreEqual(player == p1 ? "KeyboardWASD" : "KeyboardArrows", P(input, "currentControlScheme"));
            Assert.AreEqual("Player", P(P(input, "currentActionMap"), "name"));
            var slot = C(player, "TA.AdaptiveAnimation.CharacterModelSlot");
            var visual = (GameObject)F(slot, "generatedVisuals");
            Assert.NotNull(visual);
            var skins = visual.GetComponentsInChildren<SkinnedMeshRenderer>();
            var hat = skins.Single(r => r.name == (string)F(slot, "headgearMeshName"));
            Assert.IsTrue(hat.enabled); Assert.NotNull(hat.sharedMesh);
            Assert.AreEqual(player == p1 ? "Rubah_Helm_Pemadam" : "Kucing_Helm_Pemadam", hat.sharedMesh.name);
            Assert.IsTrue(UnityEditor.AssetDatabase.Contains(hat.sharedMesh), "The fitted rigid helmet must remain a persistent asset");
            Assert.Greater(hat.sharedMesh.vertexCount, 100);
        }
        foreach (string key in new[] { "D", "RightArrow" })
        {
            Position(p1, new Vector3(9.3f, .35f, -22.9f), Quaternion.identity);
            Position(p2, new Vector3(11f, .35f, -22.9f), Quaternion.identity);
            yield return Wait(.2f);
            Vector3 a = p1.transform.position, b = p2.transform.position;
            Keys(key); yield return Wait(.65f); Keys();
            float d1 = Vector3.Distance(a, p1.transform.position), d2 = Vector3.Distance(b, p2.transform.position);
            Debug.Log("MIGRATION walk " + key + " P1=" + d1 + " P2=" + d2);
            Assert.Greater(key == "D" ? d1 : d2, .35f, "Paired movement must displace its player");
            Assert.Less(key == "D" ? d2 : d1, .08f, "Other player must stay still");
            yield return Wait(.5f);
            Assert.IsFalse(p1.GetComponent<Animator>().GetBool("isWalking"));
            Assert.IsFalse(p2.GetComponent<Animator>().GetBool("isWalking"));
        }
        foreach (string key in new[] { "LeftShift", "RightAlt" })
        {
            Position(p1, new Vector3(9.3f, .35f, -22.9f), Quaternion.LookRotation(Vector3.back));
            Position(p2, new Vector3(11f, .35f, -22.9f), Quaternion.LookRotation(Vector3.back));
            yield return Wait(.2f);
            var player = key == "LeftShift" ? p1 : p2;
            Vector3 before = player.transform.position;
            Keys(key); yield return Wait(.06f);
            Assert.IsTrue(player.GetComponent<Animator>().GetBool("isDashing"), key);
            Keys(); yield return Wait(.35f);
            float distance = Vector3.Distance(before, player.transform.position);
            Debug.Log("MIGRATION dash " + player.name + " distance=" + distance);
            Assert.Greater(distance, .8f);
            Assert.IsFalse(player.GetComponent<Animator>().GetBool("isDashing"));
            yield return Wait(.8f);
        }
    }

    static void OpenInteractionScene()
    {
        EditorSceneManager.OpenScene(Scene);
        // Test the whole route without random hazard damage cancelling an interaction.
        foreach (Behaviour spawner in UnityEngine.Object.FindObjectsOfType(T("FireSpawner"))) spawner.enabled = false;
        foreach (Behaviour fire in UnityEngine.Object.FindObjectsOfType(T("Fire")))
        {
            fire.enabled = false;
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(fire);
        }
    }

    [UnityTest]
    public IEnumerator GameplayDoorPalmsMeetBothSidesAtContact()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        Keys();
        yield return Wait(.4f);
        var doors = UnityEngine.Object.FindObjectsOfType(T("HGame.Objects.DoorInteractable")).Cast<Component>().ToArray();
        Assert.AreEqual(7, doors.Length);
        var failures = new List<string>();
        float previous = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = .02f;
            foreach (string id in new[] { "Player1", "Player2" })
            {
                var player = GameObject.Find(id);
                Position(GameObject.Find(id == "Player1" ? "Player2" : "Player1"), new Vector3(35, .35f, 30), Quaternion.identity);
                var actor = player.GetComponent("DoorInteractionController");
                var reach = player.GetComponent("AdaptiveDoorReach");
                Assert.IsNotNull(reach, player.name);
                var palm = (Vector3)F(reach, "palmLocal");
                var hand = player.transform.Find("CharacterAppearance").GetComponentsInChildren<Transform>().Single(t => t.name == "hand.R");
                foreach (var door in doors)
                foreach (int side in new[] { 0, 1 })
                {
                    var point = (Transform)Call(door, "GetInteractionPoint", side);
                    Position(player, point.position, point.rotation);
                    yield return Wait(.22f);
                    foreach (bool opening in new[] { true, false })
                    {
                        string label = $"{player.name} {door.name} side={side} opening={opening}";
                        Keys(id == "Player1" ? "E" : "RightShift");
                        yield return null;
                        Keys();
                        for (int tick = 0; tick < 3 && P(actor, "ActiveTarget") == null; tick++) yield return null;
                        if (!ReferenceEquals(door, P(actor, "ActiveTarget")))
                        {
                            failures.Add(label + " unreachable, selected " + P(actor, "ActiveTarget"));
                            yield return WaitInteraction(actor);
                            break;
                        }
                        var grip = (Transform)F(reach, "grip");
                        float start = Time.time;
                        while (!(bool)P(door, "IsMoving") && Time.time - start < 1f) yield return null;
                        Assert.IsTrue((bool)P(door, "IsMoving"), label);
                        float gap = Vector3.Distance(hand.TransformPoint(palm), grip.position);
                        Debug.Log($"PALM {label} gap={gap:F4} time={Time.time-start:F3}");
                        if (gap > .025f) failures.Add(label + $" missed by {gap:F3} m");
                        Assert.IsTrue(player.GetComponent<Animator>().GetCurrentAnimatorClipInfo(0)
                            .Any(info => info.clip.name == "ObjectInteraction_Fast"), label);
                        if (door.name == "MainDoor_Left" || door.name == "PF_InteractiveDoor (3)")
                            DemoDoorContactTests.Capture("Gameplay_" + label, player.transform, grip.position);
                        yield return WaitInteraction(actor);
                        Assert.AreEqual(opening, P(door, "IsOpen"), label);
                        yield return Wait(.18f);
                    }
                }
            }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }
        finally { Time.captureDeltaTime = previous; Keys(); }
    }

    [UnityTest]
    public IEnumerator BothPlayersWalkThroughDuringTheOpeningSwing()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        Keys();
        yield return Wait(.6f);
        var door = C(GameObject.Find("PF_InteractiveDoor (3)"), "HGame.Objects.DoorInteractable");
        var leaf = (Rigidbody)F(door, "hingeBody");
        float previous = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = .02f;
            foreach (int side in new[] { 0, 1 })
            {
                var player = GameObject.Find(side == 0 ? "Player1" : "Player2");
                var other = GameObject.Find(side == 0 ? "Player2" : "Player1");
                var controller = C(player, "HPlayer.DoorInteractionController");
                var mover = C(player, "ThirdPersonPlayerController");
                var animator = player.GetComponent<Animator>();
                var body = player.GetComponent<Rigidbody>();
                var point = (Transform)Call(door, "GetInteractionPoint", side);
                Position(other, new Vector3(35f, .35f, 28f), Quaternion.identity);
                Position(player, point.position - point.forward * .2f, point.rotation);
                yield return Wait(.25f);
                var closed = leaf.rotation;
                var forward = Vector3.ProjectOnPlane(point.forward, Vector3.up).normalized;
                // Camera-relative input can point into the hinge. Aim into the clear side of the opening.
                Vector3 away = Vector3.ProjectOnPlane(point.position - leaf.position, Vector3.up);
                Vector3 aim = forward + .2f * Vector3.ProjectOnPlane(away, forward).normalized;
                var keys = side == 0 ? new[] { "W", "D", "S", "A" } :
                    new[] { "UpArrow", "RightArrow", "DownArrow", "LeftArrow" };
                var directions = new[] { Vector2.up, Vector2.right, Vector2.down, Vector2.left };
                var input = Enumerable.Range(0, 4)
                    .SelectMany(i => new[] { new[] { i }, new[] { i, (i + 1) % 4 } })
                    .OrderByDescending(indices => Vector3.Dot(aim, (Vector3)Call(mover, "GetCameraRelativeDirection",
                        indices.Aggregate(Vector2.zero, (v, i) => v + directions[i]).normalized)))
                    .First();
                Call(controller, "TryInteract");
                Assert.AreSame(door, P(controller, "ActiveTarget"));
                Keys(input.Select(i => keys[i]).ToArray());
                for (float until = Time.time + 1f; !(bool)P(door, "IsMoving") && Time.time < until;)
                {
                    Assert.IsTrue((bool)F(mover, "_movementLocked"));
                    yield return null;
                }
                Assert.IsTrue((bool)P(door, "IsMoving"));
                Assert.IsTrue((bool)F(controller, "contactReceived"));
                Assert.IsFalse((bool)F(mover, "_movementLocked"));
                Assert.IsTrue((bool)P(C(player, "HPlayer.InteractionController"), "ExternalInteractionLocked"));
                float contact = Time.time, firstStep = -1f, walk = -1f, peak = 0f, rebound = 0f;
                Vector3 start = body.position;
                while ((bool)P(door, "IsMoving") && Time.time < contact + .5f)
                {
                    float angle = Quaternion.Angle(closed, leaf.rotation);
                    peak = Mathf.Max(peak, angle);
                    rebound = Mathf.Max(rebound, peak - angle);
                    if (firstStep < 0f && Vector3.Dot(body.position - start, forward) > .001f)
                        firstStep = Time.time - contact;
                    if (walk < 0f && animator.GetCurrentAnimatorStateInfo(0).IsName("Walking"))
                        walk = Time.time - contact;
                    yield return null;
                }
                float travel = Vector3.Dot(body.position - start, forward);
                Debug.Log($"DOOR {player.name} step={firstStep:F3} walk={walk:F3} swing={Time.time-contact:F3} travel={travel:F3} rebound={rebound:F2}");
                Assert.IsTrue((bool)P(door, "IsOpen"));
                Assert.That(firstStep, Is.InRange(0f, .041f));
                Assert.GreaterOrEqual(walk, 0f);
                Assert.Greater(travel, .05f);
                Assert.That(rebound, Is.InRange(1f, 5f));
                Assert.Less(Quaternion.Angle(leaf.rotation, (Quaternion)F(door, "targetRotation")), .1f);
                for (float until = Time.time + .55f; Time.time < until; )
                {
                    yield return null;
                    Assert.IsTrue(animator.GetCurrentAnimatorStateInfo(0).IsName("Walking"),
                        $"{player.name} interrupted at {body.position}, input={F(mover, "_inputVector")}");
                    if (Vector3.Dot(body.position - leaf.position, forward) > .12f) break;
                }
                float crossed = Vector3.Dot(body.position - leaf.position, forward);
                Debug.Log($"DOOR {player.name} depth={crossed:F3} t={Time.time-contact:F3}");
                Keys();
                Assert.Greater(crossed, 0f, "Did not cross the doorway");
                yield return Wait(.25f);
                Position(player, point.position, point.rotation);
                yield return Wait(.2f);
                Call(controller, "TryInteract");
                yield return WaitInteraction(controller);
                Assert.IsFalse((bool)P(door, "IsOpen"));
            }
        }
        finally { Keys(); Time.captureDeltaTime = previous; }
    }

    [UnityTest]
    public IEnumerator GameplayDoorKeepsContactAndSoloCarryForBothPlayers()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        Keys();
        yield return Wait(.6f);
        var door = C(GameObject.Find("PF_InteractiveDoor (3)"), "HGame.Objects.DoorInteractable");
        var lamp = C(GameObject.Find("Adaptive_Lamp"), "HGame.Objects.LampInteractable");
        var computer = GameObject.Find("Carry_Props_Computer_01");
        var item = C(computer, "HInteractions.Liftable");
        float previous = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = .02f;
            foreach (int side in new[] { 0, 1 })
            {
                var player = GameObject.Find(side == 0 ? "Player1" : "Player2");
                var other = GameObject.Find(side == 0 ? "Player2" : "Player1");
                var controller = C(player, "HPlayer.DoorInteractionController");
                var interaction = C(player, "HPlayer.InteractionController");
                var mover = C(player, "ThirdPersonPlayerController");
                var point = (Transform)Call(door, "GetInteractionPoint", side);
                Position(other, new Vector3(35f, .35f, 28f), Quaternion.identity);
                Position(player, point.position - point.forward * .2f, point.rotation);
                yield return Wait(.25f);
                var body = player.GetComponent<Rigidbody>();
                body.velocity = point.forward * .5f;
                float start = Time.time;
                Call(controller, "TryInteract");
                Assert.AreSame(door, P(controller, "ActiveTarget"));
                Assert.IsFalse((bool)P(door, "IsMoving"), "Input must wait for Object_Contact");
                Assert.IsFalse((bool)Call(door, "TryReserve", C(other, "HPlayer.DoorInteractionController"), true));
                while (!(bool)P(door, "IsMoving") && Time.time < start + 1f) yield return null;
                Assert.IsTrue((bool)F(controller, "contactReceived"));
                Assert.IsTrue(player.GetComponent<Animator>().GetCurrentAnimatorClipInfo(0)
                    .Any(info => info.clip.name == "ObjectInteraction_Fast"));
                Assert.That((float)F(door, "duration"), Is.EqualTo(.22f).Within(.001f));
                Assert.IsFalse((bool)F(mover, "_movementLocked"), "Movement must unlock at palm contact");
                float contact = Time.time;
                yield return WaitInteraction(controller);
                Debug.Log($"DOOR {player.name} contact={contact-start:F3} release={Time.time-start:F3}");
                Assert.IsTrue((bool)P(door, "IsOpen"));
                // Walking unlocks at contact. With no move input the arm completes its authored recovery.
                Assert.That(Time.time - start, Is.InRange(.88f, 1.18f));
                Assert.IsFalse((bool)F(mover, "_movementLocked"));
                yield return Wait(.2f);
                Call(controller, "TryInteract");
                yield return WaitInteraction(controller);
                Assert.IsFalse((bool)P(door, "IsOpen"));
                Position(player, new Vector3(30f, .35f, 28f), Quaternion.identity);
                Position(computer, new Vector3(30f, .75f, 28.65f), Quaternion.identity);
                Call(interaction, "PickUpObject", item);
                yield return Wait(.5f);
                Assert.AreSame(item, P(interaction, "HeldObject"));
                var lampPoint = (Transform)Call(lamp, "GetInteractionPoint", 0);
                Position(player, lampPoint.position, lampPoint.rotation);
                bool lit = (bool)P(lamp, "IsOn");
                Call(controller, "TryInteract");
                Assert.IsNull(P(controller, "ActiveTarget"));
                Assert.AreEqual(lit, P(lamp, "IsOn"));
                Position(player, point.position - point.forward * .55f, point.rotation);
                foreach (bool open in new[] { true, false })
                {
                    Call(controller, "TryInteract");
                    Assert.IsTrue((bool)P(door, "IsMoving"), player.name + " solo carry");
                    Assert.IsFalse((bool)P(door, "Available"));
                    Assert.IsFalse((bool)P(controller, "IsInteractingWithObject"));
                    Assert.IsFalse((bool)P(interaction, "ExternalInteractionLocked"));
                    Assert.IsFalse((bool)F(mover, "_movementLocked"));
                    yield return Wait(.4f);
                    Assert.AreEqual(open, P(door, "IsOpen"));
                    Assert.IsTrue((bool)P(door, "Available"));
                    Assert.AreSame(item, P(interaction, "HeldObject"));
                    VisiblePropContacts(player);
                }
                Call(interaction, "ReleaseHeldObject");
                Position(computer, new Vector3(32f, .75f, 28f), Quaternion.identity);
            }
        }
        finally { Time.captureDeltaTime = previous; }
    }

    [UnityTest]
    public IEnumerator TeamAndHoseGripsCannotOperateDoor()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        Keys();
        yield return Wait(.6f);
        var player = GameObject.Find("Player1");
        var actor = C(player, "HPlayer.InteractionController");
        var controller = C(player, "HPlayer.DoorInteractionController");
        var door = C(GameObject.Find("PF_InteractiveDoor (3)"), "HGame.Objects.DoorInteractable");
        var point = (Transform)Call(door, "GetInteractionPoint", 0);
        var table = C(GameObject.Find("Carry_Props_Table_05"), "TA.AdaptiveAnimation.CooperativeCarryObject");
        var nozzle = C(GameObject.Find("HoseNozzle"), "TA.AdaptiveAnimation.CooperativeHoseGrip");
        foreach (var held in new[] { table, nozzle })
        {
            Vector3 stance = held == table
                ? (Vector3)Call(table, "GetStance", Enum.Parse(T("TA.AdaptiveAnimation.CarryRole"), "Back"), .35f)
                : nozzle.transform.position - Vector3.forward * .45f;
            Position(player, stance, Quaternion.identity);
            Call(actor, "PickUpObject", held);
            Assert.AreSame(held, P(actor, "HeldObject"));
            Position(player, point.position, point.rotation);
            Call(controller, "TryInteract");
            Assert.IsTrue((bool)P(door, "Available"));
            Assert.IsFalse((bool)P(door, "IsMoving"));
            Assert.AreSame(held, P(actor, "HeldObject"));
            Assert.Greater((float)F(actor, "blockedUntil"), Time.time);
            Call(actor, "ReleaseHeldObject");
            yield return Wait(.6f);
        }
    }

    [UnityTest]
    public IEnumerator AllDestinationDoorsOpenAwayAndCloseFromTheSamePosition()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        var player = GameObject.Find("Player1");
        Position(GameObject.Find("Player2"), new Vector3(30f, .35f, 30f), Quaternion.identity);
        var controller = C(player, "HPlayer.DoorInteractionController");
        yield return Wait(.4f);
        var doors = UnityEngine.Object.FindObjectsOfType(T("HGame.Objects.DoorInteractable")).Cast<Component>().ToArray();
        Assert.AreEqual(7, doors.Length);
        var failures = new List<string>();
        foreach (var door in doors)
        {
            var leaf = (Rigidbody)F(door, "hingeBody");
            Quaternion closed = leaf.rotation;
            float firstSign = 0f;
            foreach (int side in new[] { 0, 1 })
            {
                var point = (Transform)Call(door, "GetInteractionPoint", side);
                Position(player, point.position, point.rotation);
                yield return Wait(.5f);
                Call(controller, "TryInteract");
                if (!ReferenceEquals(door, P(controller, "ActiveTarget")))
                {
                    failures.Add(door.name + " side=" + side + " cannot select/open at " + player.transform.position +
                        " point=" + point.position + " selected=" + P(controller, "ActiveTarget") +
                        " state=" + player.GetComponent<Animator>().GetCurrentAnimatorStateInfo(0).fullPathHash);
                    continue;
                }
                yield return WaitInteraction(controller);
                if (!(bool)P(door, "IsOpen")) { failures.Add(door.name + " did not open"); continue; }
                float sign = Vector3.SignedAngle(closed * Vector3.forward, leaf.rotation * Vector3.forward, Vector3.up);
                if (side == 0) firstSign = sign;
                else if (firstSign * sign >= 0f) failures.Add(door.name + " does not reverse swing");
                Vector3 openingPosition = player.transform.position;
                yield return Wait(.6f);
                Call(controller, "TryInteract");
                if (!ReferenceEquals(door, P(controller, "ActiveTarget"))) failures.Add(door.name + " cannot close at opening position");
                yield return WaitInteraction(controller);
                if ((bool)P(door, "IsOpen")) failures.Add(door.name + " stays open");
                if (Vector3.Distance(openingPosition, player.transform.position) > .08f) failures.Add(door.name + " closing moves opener");
                yield return Wait(.5f);
            }
        }
        Debug.Log("MIGRATION door checks: " + string.Join("; ", failures));
        Assert.IsEmpty(failures);
    }

    [UnityTest]
    public IEnumerator DestinationLampTogglesThroughAnimationContact()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        var lamp = C(GameObject.Find("Adaptive_Lamp"), "HGame.Objects.LampInteractable");
        var point = (Transform)Call(lamp, "GetInteractionPoint", 0);
        var light = lamp.GetComponentInChildren<Light>();
        float maxPenetration = 0f;
        foreach (int slot in new[] { 0, 1 })
        {
            var player = GameObject.Find(slot == 0 ? "Player1" : "Player2");
            var other = GameObject.Find(slot == 0 ? "Player2" : "Player1");
            Position(other, new Vector3(30f, .35f, 30f), Quaternion.identity);
            var controller = C(player, "HPlayer.DoorInteractionController");
            // Both approaches are beyond the previous .45 m reach, and neither
            // requires the player to face the precise animation anchor.
            Vector3 offset = slot == 0 ? new Vector3(-.6f, 0f, -.2f) : new Vector3(.3f, 0f, -.5f);
            Position(player, point.position + offset, Quaternion.LookRotation(Vector3.left));
            yield return Wait(.5f);
            Assert.Greater(Vector3.ProjectOnPlane(player.transform.position - point.position, Vector3.up).magnitude, .5f);
            maxPenetration = Mathf.Max(maxPenetration, LampPlayerPenetration(player));
            foreach (int attempt in new[] { 0, 1 })
            {
                bool before = (bool)P(lamp, "IsOn");
                Vector3 beforePosition = player.transform.position;
                Keys(slot == 0 ? "E" : "RightShift"); yield return null; yield return null; Keys();
                Assert.AreSame(lamp, P(controller, "ActiveTarget"), player.name + " attempt=" + attempt);
                Assert.AreEqual(before, P(lamp, "IsOn"), "Input reserves; the animation contact toggles");
                for (float until = Time.time + 10f; (bool)P(controller, "IsInteractingWithObject") && Time.time < until;)
                {
                    maxPenetration = Mathf.Max(maxPenetration, LampPlayerPenetration(player));
                    yield return null;
                }
                Assert.IsFalse((bool)P(controller, "IsInteractingWithObject"), "Must release the animation lock");
                Assert.AreEqual(!before, P(lamp, "IsOn"));
                Assert.AreEqual(!before, light.enabled);
                Assert.IsFalse((bool)P(C(player, "HPlayer.InteractionController"), "ExternalInteractionLocked"));
                Assert.Less(Vector3.ProjectOnPlane(player.transform.position - point.position, Vector3.up).magnitude, .04f);
                if (attempt == 1) Assert.Less(Vector3.Distance(beforePosition, player.transform.position), .04f,
                    "Switching back must work from the same settled position");
                yield return Wait(.6f);
            }
        }
        Debug.Log("MIGRATION lamp both keyboard slots: four contact toggles; max player penetration=" + maxPenetration);
    }

    static float LampPlayerPenetration(GameObject player)
    {
        var capsule = player.GetComponent<CapsuleCollider>();
        float maximum = 0f;
        foreach (var obstacle in Physics.OverlapBox(capsule.bounds.center, capsule.bounds.extents + Vector3.one * .02f,
            Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
        {
            if (obstacle.transform.IsChildOf(player.transform)) continue;
            if (!Physics.ComputePenetration(capsule, capsule.transform.position, capsule.transform.rotation,
                obstacle, obstacle.transform.position, obstacle.transform.rotation, out _, out float depth)) continue;
            maximum = Mathf.Max(maximum, depth);
            Assert.Less(depth, .008f, "Lamp alignment must not push into " + obstacle.name);
        }
        return maximum;
    }

    [UnityTest]
    public IEnumerator DestinationLampRejectsBlockedAndOutOfRangeApproaches()
    {
        OpenInteractionScene();
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        var player = GameObject.Find("Player1");
        Position(GameObject.Find("Player2"), new Vector3(30f, .35f, 30f), Quaternion.identity);
        var lamp = C(GameObject.Find("Adaptive_Lamp"), "HGame.Objects.LampInteractable");
        var controller = C(player, "HPlayer.DoorInteractionController");
        var point = (Transform)Call(lamp, "GetInteractionPoint", 0);
        foreach (Vector3 offset in new[] { Vector3.back * 1.15f, Vector3.back * .7f })
        {
            Position(player, point.position + offset, point.rotation);
            GameObject blocker = null;
            if (offset.magnitude < 1f)
            {
                blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                blocker.name = "LampApproachTestWall";
                blocker.transform.position = point.position + Vector3.back * .15f + Vector3.up * .6f;
                blocker.transform.localScale = new Vector3(2f, 2f, .06f);
            }
            Physics.SyncTransforms();
            yield return Wait(.3f);
            bool before = (bool)P(lamp, "IsOn");
            Keys("E"); yield return Wait(.1f); Keys();
            Assert.IsNull(P(controller, "ActiveTarget"), "Reject " + (blocker ? "wall-obstructed" : "distant") + " interaction");
            Assert.AreEqual(before, P(lamp, "IsOn"));
            Assert.IsFalse((bool)P(C(player, "HPlayer.InteractionController"), "ExternalInteractionLocked"));
            if (blocker) UnityEngine.Object.Destroy(blocker);
            yield return null;
        }
        // This lamp is also a level prop. Its switch must not reserve a moving,
        // carried stand point while the partner has ownership of the prop.
        Position(player, point.position, point.rotation);
        var interaction = C(player, "HPlayer.InteractionController");
        var liftable = lamp.GetComponentInParent(T("HInteractions.Liftable"));
        Call(interaction, "PickUpObject", liftable);
        Assert.IsTrue((bool)P(liftable, "IsLifted"));
        Assert.IsFalse((bool)P(lamp, "Available"));
        Assert.IsFalse((bool)Call(lamp, "TryReserve", controller, !(bool)P(lamp, "IsOn")));
        Call(interaction, "ReleaseHeldObject");
    }

    static void PickUpHose()
    {
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        var front = GameObject.Find("HoseNozzle");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        Position(p1, new Vector3(front.transform.position.x, .35f, front.transform.position.z - .45f), Quaternion.identity);
        Call(C(p1, "HPlayer.InteractionController"), "PickUpObject", C(front, "TA.AdaptiveAnimation.CooperativeHoseGrip"));
        Position(p2, (Vector3)Call(hose, "RearStance"), Quaternion.identity);
        Call(C(p2, "HPlayer.InteractionController"), "PickUpObject", C(GameObject.Find("Hose_RearGrip"), "TA.AdaptiveAnimation.CooperativeHoseGrip"));
    }

    [UnityTest]
    public IEnumerator DestinationHoseMatchesIjunCarrySettings()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard"); yield return Wait(.3f);
        var hose=C(GameObject.Find("HoseNozzle"),"TA.AdaptiveAnimation.CooperativeFireHose");
        Assert.That((float)F(hose,"handHeight"),Is.EqualTo(.6f).Within(.0001f));
        Assert.That((float)F(hose,"handForward"),Is.EqualTo(.17f).Within(.0001f));
        Assert.That((float)F(hose,"movementSpeed"),Is.EqualTo(2f).Within(.0001f));
        Assert.That((float)F(hose,"aimSpeed"),Is.EqualTo(220f).Within(.0001f));
        Assert.That((float)F(hose,"bodyTurnSpeed"),Is.EqualTo(540f).Within(.0001f));
        Assert.That((float)F(hose,"tetherMultiplier"),Is.EqualTo(1.85f).Within(.0001f));
        PickUpHose();yield return Wait(1.5f);
        Assert.IsTrue((bool)P(hose,"ReadyToSpray"));
        var players=new[]{GameObject.Find("Player1"),GameObject.Find("Player2")};
        var before=players.Select(p=>p.transform.position).ToArray();
        foreach(var player in players)HoseCheck("CheckMovingContacts",player);
        Keys("W","UpArrow");yield return Wait(.6f);
        for(int i=0;i<players.Length;i++)
        {
            Assert.Greater(Vector3.ProjectOnPlane(players[i].transform.position-before[i],Vector3.up).magnitude,.1f,players[i].name+" must move while holding the hose");
            HoseCheck("CheckMovingContacts",players[i]);
        }
        Keys();yield return Wait(.6f);
        foreach(var player in players)HoseCheck("CheckMovingContacts",player);
        System.IO.Directory.CreateDirectory("Logs/CodexVerification");
        typeof(GameloopCarryMotionTests).GetMethod("CaptureTable",BindingFlags.Static|BindingFlags.NonPublic)
            .Invoke(null,new object[]{"Logs/CodexVerification/Hose-Demo-aligned.png",players[0].transform.position+Vector3.up*.4f,true});
        Call(C(players[0],"HPlayer.InteractionController"),"ReleaseHeldObject");
        Assert.IsNull(P(C(players[1],"HPlayer.InteractionController"),"HeldObject"));
    }

    [UnityTest]
    public IEnumerator DestinationHoseMaintainsVisibleContactsAndClearance()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        yield return Wait(.3f);
        PickUpHose(); yield return Wait(1.5f);
        var hose = C(GameObject.Find("HoseNozzle"), "TA.AdaptiveAnimation.CooperativeFireHose");
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
        foreach (string name in new[] { "Player1", "Player2" })
        {
            HoseCheck("CheckMovingContacts", GameObject.Find(name));
            HoseCheck("CheckNozzleGeometry", GameObject.Find(name), GameObject.Find("HoseNozzle"));
        }
        HoseCheck("CheckStraightSpan", hose);
        var player = GameObject.Find("Player1"); Vector3 before = player.transform.position;
        Keys("W"); yield return Wait(.7f);
        Assert.Greater(Vector3.Distance(before, player.transform.position), .15f);
        foreach (string name in new[] { "Player1", "Player2" }) HoseCheck("CheckMovingContacts", GameObject.Find(name));
        Keys(); yield return Wait(.6f);
        Assert.IsFalse(player.GetComponent<Animator>().GetBool("isWalking"));
    }

    [UnityTest]
    public IEnumerator SprayHitsEachFireOncePerStepAndStopsAtSolids()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return null;
        var water = C(GameObject.Find("HoseNozzle"), "HGame.Objects.HoseWaterController");
        var origin = (Transform)F(water, "raycastOrigin");
        water.GetType().GetField("flow", Flags).SetValue(water, 1f);
        // Use the saved nozzle settings in an empty part of the scene.
        origin.SetPositionAndRotation(new Vector3(100f, 50f, 100f), Quaternion.identity);
        BoxCollider Box(float x, float z, bool trigger)
        {
            var box = new GameObject("Water arc probe").AddComponent<BoxCollider>();
            box.transform.position = origin.position + new Vector3(x, 0f, z);
            box.size = new Vector3(.08f, .5f, .4f);
            box.isTrigger = trigger;
            return box;
        }
        var first = Box(.23f, .95f, true).gameObject.AddComponent(T("Fire"));
        var second = Box(-.22f, 1.55f, true).gameObject.AddComponent(T("Fire"));
        var outside = Box(.42f, .75f, true).gameObject.AddComponent(T("Fire"));
        var behind = Box(0f, 2.65f, true).gameObject.AddComponent(T("Fire"));
        var wall = Box(0f, 2.1f, false);
        wall.size = new Vector3(2f, 2f, .1f);
        Box(0f, .55f, true);
        Physics.SyncTransforms();

        float amount = (float)F(water, "extinguishRate") * (float)F(water, "flow") * Time.fixedDeltaTime;
        Assert.Greater(amount, 0f);
        for (int step = 1; step <= 2; step++)
        {
            Call(water, "HandleFireExtinguishing");
            Assert.That((float)Call(first, "GetIntensity"), Is.EqualTo(1f - amount * step).Within(.0001f),
                "A flame crossing two adjacent segments must receive one dose");
            Assert.That((float)Call(second, "GetIntensity"), Is.EqualTo(1f - amount * step).Within(.0001f));
            Assert.AreEqual(1f, Call(outside, "GetIntensity"));
            Assert.AreEqual(1f, Call(behind, "GetIntensity"));
        }
        wall.isTrigger = true;
        Call(water, "HandleFireExtinguishing");
        Assert.Less((float)Call(behind, "GetIntensity"), 1f, "A trigger must pass water");
    }

    [UnityTest]
    public IEnumerator ExtinguishingSpawnedFlameAlsoClearsBurningObject()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        yield return new EnterPlayMode();
        var item = new GameObject("Combustible").AddComponent(T("CombustObject"));
        var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/VFX/PREFABS/Mini Fire.prefab");
        Assert.NotNull(prefab);
        item.GetType().GetField("firePrefab", Flags).SetValue(item, prefab);
        yield return null;
        Call(item, "ApplyHeat", 100f / Time.deltaTime);
        Assert.AreEqual("Ignited", F(item, "state").ToString());
        yield return null;
        var fire = (Component)UnityEngine.Object.FindObjectOfType(T("Fire"));
        Assert.NotNull(fire);
        Call(item, "ApplyHeat", 100f / Time.deltaTime);
        Assert.AreEqual("Burning", F(item, "state").ToString());
        Assert.IsFalse((bool)Call(fire, "TryExtinguish", .25f));
        yield return null;
        Assert.AreEqual("Burning", F(item, "state").ToString());
        Assert.IsTrue((bool)Call(fire, "TryExtinguish", 1f));
        yield return null;
        Assert.AreEqual("Extinguised", F(item, "state").ToString());
        Call(item, "ApplyHeat", 100f / Time.deltaTime);
        Assert.AreEqual("Extinguised", F(item, "state").ToString());
    }

    [UnityTest]
    public IEnumerator SafeZoneRescuesWithoutRecentDropAndFinishesRecovery()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return new WaitForSecondsRealtime(.6f);
        var zone = (Component)UnityEngine.Object.FindObjectOfType(T("SafeZoneTrigger"));
        var center = zone.GetComponent<Collider>().bounds.center + Vector3.up * .4f;
        var survivor = C(GameObject.Find("Victim"), "VictimAI");
        var badak = C(GameObject.Find("BadakSurvivor"), "VictimAI");
        var manager = (Component)UnityEngine.Object.FindObjectOfType(T("GameManager"));
        Assert.IsFalse((bool)F(survivor, "isSafe"));
        Call(survivor, "ApplyFireDamage", 10000f);
        Assert.AreEqual("Downed", F(survivor, "currentState").ToString());
        Position(survivor.gameObject, center - Vector3.right, Quaternion.identity);
        yield return new WaitForSecondsRealtime(.15f);
        Assert.IsTrue((bool)F(survivor, "isSafe"), "A downed survivor in the trigger needs no prior pickup");
        Assert.AreEqual("Recovering", F(survivor, "currentState").ToString());
        Assert.IsFalse(((Behaviour)C(survivor.gameObject, "HInteractions.Liftable")).enabled);
        Assert.AreEqual("Playing", P(manager, "CurrentState").ToString());

        Position(badak.gameObject, center + Vector3.right, Quaternion.identity);
        float deadline = Time.realtimeSinceStartup + 10f;
        while (Time.timeScale > 0f && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.AreEqual("Rescued", F(badak, "currentState").ToString());
        Assert.AreEqual("Rescued", F(survivor, "currentState").ToString());
        Assert.IsTrue(survivor.GetComponentInChildren<Animator>().GetCurrentAnimatorStateInfo(0).IsName("Base Layer.Idle"));
        Assert.AreEqual("Victory", P(manager, "CurrentState").ToString());
        Assert.AreEqual("2", P(F(manager, "victimRescuedText"), "text"));
        Assert.AreEqual(0f, Time.timeScale);
    }

    [UnityTest]
    public IEnumerator SafeZoneWaitsForBothPlayersToReleaseBadak()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/AdaptiveAnimation_Demo.unity");
        yield return new EnterPlayMode();
        yield return new WaitForSecondsRealtime(.4f);
        var badak = GameObject.Find("Demo_BadakSurvivor");
        Assert.NotNull(badak);
        var victim = C(badak, "VictimAI");
        var team = C(badak, "TA.AdaptiveAnimation.CooperativeCarryObject");
        Assert.NotNull(team);
        var zone = (Component)UnityEngine.Object.FindObjectOfType(T("SafeZoneTrigger"));
        var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
        var actors = players.Select(p => C(p, "HPlayer.InteractionController")).ToArray();
        Position(badak, new Vector3(4.8f, 1.15f, 0f), Quaternion.Euler(0f, 90f, 0f));
        yield return new WaitForSecondsRealtime(.15f);
        for (int i = 0; i < 2; i++)
        {
            Vector3 inward = badak.transform.right * (i == 0 ? 1f : -1f);
            Vector3 stance = badak.transform.position - inward * .65f;
            stance.y = .68f;
            Position(players[i], stance, Quaternion.LookRotation(inward));
        }
        yield return new WaitForSecondsRealtime(.2f);
        foreach (var actor in actors) Call(actor, "BeginPickup", team);
        float deadline = Time.realtimeSinceStartup + 6f;
        // Avoid capturing team across the EnterPlayMode domain reload.
        while (actors.Any(a => P(a, "HeldObject") == null || (bool)P(a, "IsPickingUp")) &&
               Time.realtimeSinceStartup < deadline) yield return null;
        // The relocated zone can cover both Room 2 survivors. Establish the fatality before either enters.
        var dead = C(GameObject.Find("Demo_TupaiSurvivor"), "VictimAI");
        Assert.IsFalse((bool)F(dead, "isSafe"));
        Call(dead, "DieFromFire");
        zone.transform.position = badak.transform.position;
        Physics.SyncTransforms();
        yield return new WaitForSecondsRealtime(.6f);
        Assert.IsTrue(zone.GetComponent<Collider>().bounds.Intersects(badak.GetComponent<CapsuleCollider>().bounds));
        foreach (var actor in actors)
        {
            Assert.AreSame(team, P(actor, "HeldObject"));
            Assert.IsTrue((bool)P(C(actor.gameObject, "TA.AdaptiveAnimation.SurvivorCarryAnimation"), "UsesSideBySidePose"));
        }
        Assert.IsFalse((bool)F(victim, "isSafe"));
        Call(actors[0], "ReleaseHeldObject");
        yield return new WaitForSecondsRealtime(.15f);
        Assert.AreSame(team, P(actors[1], "HeldObject"));
        Assert.IsFalse((bool)F(victim, "isSafe"));
        Call(actors[1], "ReleaseHeldObject");
        yield return new WaitForSecondsRealtime(.25f);
        Assert.IsTrue((bool)F(victim, "isSafe"));
        Assert.AreEqual("Rescued", F(victim, "currentState").ToString());

        zone.transform.position = dead.transform.position;
        Physics.SyncTransforms();
        yield return new WaitForSecondsRealtime(.2f);
        Assert.IsTrue(zone.GetComponent<Collider>().bounds.Intersects(dead.GetComponent<CapsuleCollider>().bounds));
        Assert.AreEqual("Dead", F(dead, "currentState").ToString());
        Assert.IsFalse((bool)F(dead, "isSafe"));
    }

    [UnityTest]
    public IEnumerator DestinationHosePressureReelAndExtinguishing()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        yield return Wait(.3f);
        PickUpHose(); yield return Wait(1f);
        var front = GameObject.Find("HoseNozzle");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        var water = C(front, "HGame.Objects.HoseWaterController");
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
        // The saved hose initially faces a solid level wall. Turn onto the open road.
        Keys("L"); yield return Wait(.58f); Keys(); yield return Wait(.5f);
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
        for (int i = 0; i < 14; i++) Call(hose, "StepPressure", true, .1f);
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(.7f).Within(.01f));
        Call(hose, "LateUpdate");
        var bar = (RectTransform)F(hose, "pressureBar");
        Assert.IsTrue(bar.gameObject.activeInHierarchy);
        var fill = (RectTransform)((Component)F(hose, "pressureFill")).transform;
        Assert.That(fill.anchorMax.x, Is.EqualTo(.7f / 1.25f).Within(.001f));
        Assert.IsTrue((bool)P(water, "IsShooting"));
        float length = (float)P(hose, "HoseLength");
        Call(hose, "ToggleReel", C(GameObject.Find("Player2"), "HPlayer.InteractionController"), 1);
        Call(hose, "StepReel", 1f);
        Assert.Greater((float)P(hose, "HoseLength"), length);
        var origin = (Transform)F(water, "raycastOrigin");
        Assert.Less(Vector3.Angle(origin.forward, (Vector3)P(hose, "AimDirection")), 1f, "Muzzle must match aim");
        var fireObject = new GameObject("MigrationTestFire");
        fireObject.transform.position = origin.position + origin.forward * 1.2f - Vector3.up * .35f;
        var shape = fireObject.AddComponent<BoxCollider>(); shape.isTrigger = true; shape.size = Vector3.one;
        var fire = fireObject.AddComponent(T("Fire"));
        Physics.SyncTransforms();
        for (int i = 0; i < 100; i++) Call(water, "HandleFireExtinguishing");
        Assert.LessOrEqual((float)Call(fire, "GetIntensity"), 0f, "ray=" + origin.position + " aim=" + origin.forward +
            " hits=" + string.Join(",", Physics.RaycastAll(origin.position, origin.forward, 3f, ~0, QueryTriggerInteraction.Collide)
                .OrderBy(h => h.distance).Select(h => h.collider.name + ":" + h.distance + ":" + h.collider.isTrigger)));
        Call(hose, "StepPressure", false, .1f);
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(.645f).Within(.001f));
        for (int i = 0; i < 29; i++) Call(hose, "StepPressure", false, .1f);
        Assert.IsFalse((bool)P(water, "IsShooting"));
        Call(C(GameObject.Find("Player1"), "HPlayer.InteractionController"), "ReleaseHeldObject");
        Assert.IsNull(P(C(GameObject.Find("Player2"), "HPlayer.InteractionController"), "HeldObject"));
        yield return null;
        Assert.IsFalse(bar.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator DestinationHosePickupUsesGrabInputAndAnimationEvents()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard"); yield return Wait(.3f);
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        var front = GameObject.Find("HoseNozzle");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        Position(p1, new Vector3(front.transform.position.x, .35f, front.transform.position.z - .45f), Quaternion.identity);
        Position(p2, p1.transform.position - Vector3.forward * 1.05f, Quaternion.identity);
        yield return Wait(.4f);
        Keys("F"); yield return Wait(.08f); Keys();
        var a = C(p1, "HPlayer.InteractionController");
        Assert.IsTrue((bool)P(a, "IsPickingUp"), "Grab must start pickup animation");
        for (float until = Time.time + 4f; (bool)P(a, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(C(front, "TA.AdaptiveAnimation.CooperativeHoseGrip"), P(a, "HeldObject"));
        var b = C(p2, "HPlayer.InteractionController");
        var rear = GameObject.Find("Hose_RearGrip");
        var rearGrip = C(rear, "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var rearTrigger = rear.GetComponent<BoxCollider>();
        var handTrigger = (BoxCollider)F(b, "handTrigger");
        // The unheld grip follows the cable, so aim the grab trigger at its live position.
        yield return Wait(.4f);
        for (float until = Time.time + .8f; !ReferenceEquals(P(b, "SelectedObject"), rearGrip) && Time.time < until;)
        {
            Vector3 handOffset = handTrigger.transform.TransformPoint(handTrigger.center) - p2.transform.position;
            Vector3 stance = rearTrigger.bounds.center - handOffset;
            stance.y = .35f;
            Position(p2, stance, Quaternion.identity);
            yield return Wait(.08f);
        }
        Assert.AreSame(rearGrip, P(b, "SelectedObject"), "Player 2 must be within grab reach of the live rear grip");
        Keys("RightCtrl"); yield return Wait(.08f); Keys();
        Assert.IsTrue((bool)P(b, "IsPickingUp"), "Player 2 Grab must start the rear pickup animation");
        for (float until = Time.time + 4f; (bool)P(b, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(rearGrip, P(b, "HeldObject"));
        yield return Wait(.8f);
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));
    }

    [UnityTest]
    public IEnumerator DestinationHoseHorizontalOnlyLightTurnAndFreeControl()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo_IJUN.unity");
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard"); yield return Wait(.3f);
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        var front = GameObject.Find("HoseNozzle");
        var hose = C(front, "TA.AdaptiveAnimation.CooperativeFireHose");
        var fg = C(front, "TA.AdaptiveAnimation.CooperativeHoseGrip");
        var a = C(p1, "HPlayer.InteractionController");
        var b = C(p2, "HPlayer.InteractionController");
        PickUpHose(); yield return Wait(1.0f);
        Assert.IsTrue((bool)P(hose, "ReadyToSpray"));

        // 1. Vertical aim inputs (keyboard & direct ApplyAim) must never pitch the hose up or down.
        Vector3 initialAim = (Vector3)P(hose, "AimDirection");
        Assert.That(Mathf.Abs(initialAim.y), Is.LessThan(.0001f), "Initial hose aim must be horizontal");
        Keys("I"); yield return Wait(.35f); Keys(); yield return Wait(.05f);
        Assert.That(Mathf.Abs(((Vector3)P(hose, "AimDirection")).y), Is.LessThan(.0001f), "Up key (I) must not pitch hose");
        Assert.That(Vector3.Angle(initialAim, (Vector3)P(hose, "AimDirection")), Is.LessThan(.5f));
        Keys("K"); yield return Wait(.35f); Keys(); yield return Wait(.05f);
        Assert.That(Mathf.Abs(((Vector3)P(hose, "AimDirection")).y), Is.LessThan(.0001f), "Down key (K) must not pitch hose");
        Assert.That(Vector3.Angle(initialAim, (Vector3)P(hose, "AimDirection")), Is.LessThan(.5f));
        Call(hose, "ApplyAim", a, Vector2.up, .5f);
        Call(hose, "ApplyAim", a, Vector2.down, .5f);
        Call(hose, "AttachNozzle"); Physics.SyncTransforms();
        Assert.That(Mathf.Abs(((Vector3)P(hose, "AimDirection")).y), Is.LessThan(.0001f));
        Assert.That(Mathf.Abs(front.transform.forward.y), Is.LessThan(.01f), "Nozzle transform must stay level");

        // 2. Horizontal turning (L/J) must feel light/responsive, stay level, keep body synced and hands on grip.
        Vector3 beforeTurn = (Vector3)P(hose, "AimDirection");
        Keys("L"); yield return Wait(.45f); Keys(); yield return Wait(.1f);
        Vector3 afterRight = (Vector3)P(hose, "AimDirection");
        Assert.That(Mathf.Abs(afterRight.y), Is.LessThan(.0001f), "Right turn must stay strictly horizontal");
        Assert.GreaterOrEqual(Vector3.SignedAngle(beforeTurn, afterRight, Vector3.up), 75f, "Right turn must be light and fast");
        Assert.Less(Vector3.Angle(p1.transform.forward, afterRight), 5f, "Front player body must stay synced with nozzle");
        HoseCheck("CheckMovingContacts", p1);
        HoseCheck("CheckMovingContacts", p2);
        CooperativeHoseTests.Capture("Temp/HoseLightControl-Verify.png", p1.transform.position + Vector3.up * .4f);

        Keys("J"); yield return Wait(.35f); Keys(); yield return Wait(.1f);
        Vector3 afterLeft = (Vector3)P(hose, "AimDirection");
        Assert.That(Mathf.Abs(afterLeft.y), Is.LessThan(.0001f), "Left turn must stay strictly horizontal");
        Assert.LessOrEqual(Vector3.SignedAngle(afterRight, afterLeft, Vector3.up), -55f, "Left turn must be light and fast");
        Assert.Less(Vector3.Angle(p1.transform.forward, afterLeft), 5f, "Front player body must stay synced turning left");

        // 3. Generous cooperative tether & smooth wall sliding (diagonal contact must slide, not freeze).
        var p1Mover = C(p1, "ThirdPersonPlayerController");
        Vector3 camFwd = (Vector3)Call(p1Mover, "GetCameraRelativeDirection", Vector2.up);
        Vector3 camRight = (Vector3)Call(p1Mover, "GetCameraRelativeDirection", Vector2.right);
        for (int i = 0; i < 6; i++) Call(hose, "ApplyReelStep", b, 1);
        Position(p1, new Vector3(9.0f, .35f, -20.0f), Quaternion.identity);
        Position(p2, new Vector3(9.0f, .35f, -20.0f) - camFwd * 1.05f, Quaternion.identity);
        yield return Wait(.15f);
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.name = "HoseWallSlideProbe";
        try
        {
            wall.transform.position = p1.transform.position + camFwd * .55f + Vector3.up * .5f;
            wall.transform.rotation = Quaternion.LookRotation(camFwd, Vector3.up);
            wall.transform.localScale = new Vector3(4f, 2f, .2f);
            Physics.SyncTransforms();
            Vector3 slideStart = p1.transform.position;
            Keys("W", "D"); yield return Wait(.45f); Keys(); yield return Wait(.05f);
            Vector3 slideDelta = p1.transform.position - slideStart;
            Assert.Greater(Vector3.Dot(slideDelta, camRight), .15f, "Diagonal wall contact must slide smoothly instead of dead-stopping");
            Assert.Less(Vector3.Dot(slideDelta, camFwd), .30f, "Wall sliding must not penetrate the solid wall");
        }
        finally
        {
            UnityEngine.Object.Destroy(wall);
        }
        yield return Wait(.05f);

        // Front player maneuvering freely beyond old 1.42m tether while Rear stays anchor.
        Position(p1, new Vector3(9.0f, .35f, -20.5f), Quaternion.identity);
        Position(p2, new Vector3(9.0f, .35f, -20.5f) + camFwd * 1.05f, Quaternion.identity);
        yield return Wait(.1f);
        Keys("S"); yield return Wait(.75f); Keys(); yield return Wait(.05f);
        float teamDist = Vector3.Distance(
            new Vector3(p1.transform.position.x, 0f, p1.transform.position.z),
            new Vector3(p2.transform.position.x, 0f, p2.transform.position.z));
        Assert.Greater(teamDist, 1.6f, "Expanded tether must allow freer maneuvering around the rear anchor");

        // 4. Solo mode: body rotates smoothly with aim and taut cable slides tangentially instead of freezing.
        Call(a, "ReleaseHeldObject");
        yield return Wait(.15f);
        Call(a, "PickUpObject", fg);
        yield return Wait(.15f);
        Vector3 soloAimBefore = (Vector3)P(hose, "AimDirection");
        Keys("L"); yield return Wait(.35f); Keys(); yield return Wait(.1f);
        Vector3 soloAimAfter = (Vector3)P(hose, "AimDirection");
        Assert.GreaterOrEqual(Vector3.SignedAngle(soloAimBefore, soloAimAfter, Vector3.up), 55f, "Solo horizontal turn must be responsive");
        Assert.Less(Vector3.Angle(p1.transform.forward, soloAimAfter), 5f, "Solo front player body must rotate with nozzle");

        var cable = (Component)F(hose, "cable");
        Call(cable, "SetCableLength", 3.0f);
        Vector3 source = (Vector3)P(cable, "SourcePosition");
        Position(p1, new Vector3(source.x - 2.95f, .35f, source.z), Quaternion.LookRotation(Vector3.left, Vector3.up));
        Call(hose, "AttachNozzle"); Physics.SyncTransforms();
        Vector3 arcStart = p1.transform.position;
        for (int i = 0; i < 12; i++)
        {
            Call(hose, "MoveTeam", new Vector2(-.7f, -.7f));
            yield return Wait(.025f);
        }
        float tangentialMove = Mathf.Abs(p1.transform.position.z - arcStart.z);
        Assert.Greater(tangentialMove, .10f, "Taut cable must allow smooth tangential arc movement instead of freezing");
        Call(a, "ReleaseHeldObject");
    }

    static Transform VisibleBone(GameObject player, string name)
    {
        var visual = (GameObject)F(C(player, "TA.AdaptiveAnimation.CharacterModelSlot"), "generatedVisuals");
        return visual.GetComponentsInChildren<Transform>().First(t => t.name == name);
    }

    static void VisiblePropContacts(GameObject player)
    {
        // The same analytical visible-hand checks used for hoses apply to prop IK targets.
        HoseCheck("CheckMovingContacts", player);
    }

    static float BackwardChestRotation(GameObject player, Quaternion neutral)
    {
        var delta = VisibleBone(player, "spine.003").rotation * Quaternion.Inverse(neutral);
        delta.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180f) angle -= 360f;
        return Vector3.Dot(axis * angle, Vector3.Cross(Vector3.up, -player.transform.forward));
    }

    static Vector3 ClosestTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
            return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        float sum = va + vb + vc;
        return Mathf.Abs(sum) < 1e-12f ? a : a + ab * (vb / sum) + ac * (vc / sum);
    }

    static void CheckPropSurface(GameObject player, GameObject item, List<string> issues)
    {
        // A corner grip targets the wrist behind the lip. Measure the glove against the mesh.
        Vector3[] glove = null;
        if (item.GetComponent(T("TA.AdaptiveAnimation.CooperativeCarryObject")))
        {
            var renderer = player.transform.Find("CharacterAppearance").GetComponentsInChildren<SkinnedMeshRenderer>()
                .First(r => r.enabled && (r.name == "Tangan" || r.name.Contains("telapak")));
            var baked = new Mesh();
            renderer.BakeMesh(baked, true);
            glove = baked.vertices.Select(renderer.transform.TransformPoint).ToArray();
            UnityEngine.Object.Destroy(baked);
        }
        foreach (string side in new[] { "L", "R" })
        {
            Vector3 hand = VisibleBone(player, "hand." + side).position;
            var points = glove == null ? new[] { hand } : glove.Where(p => Vector3.Distance(p, hand) < .155f).ToArray();
            float distance = float.PositiveInfinity;
            foreach (var filter in item.GetComponentsInChildren<MeshFilter>())
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                if (!renderer || !renderer.enabled || !filter.sharedMesh) continue;
                // Read imported desk geometry in the editor without enabling Read/Write in the game.
                using var snapshot = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(filter.sharedMesh);
                var mesh = snapshot[0];
                using var positions = new Unity.Collections.NativeArray<Vector3>(mesh.vertexCount, Unity.Collections.Allocator.Temp);
                mesh.GetVertices(positions);
                var vertices = positions.ToArray();
                var triangles = new List<int>();
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    using var indices = new Unity.Collections.NativeArray<int>(mesh.GetSubMesh(sub).indexCount, Unity.Collections.Allocator.Temp);
                    mesh.GetIndices(indices, sub);
                    triangles.AddRange(indices.ToArray());
                }
                for (int i = 0; i < vertices.Length; i++) vertices[i] = filter.transform.TransformPoint(vertices[i]);
                foreach (var point in points)
                for (int i = 0; i < triangles.Count; i += 3)
                    distance = Mathf.Min(distance, Vector3.Distance(point, ClosestTriangle(point,
                        vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]])));
            }
            string sample = item.name + " " + player.name + " " + side + " hand-to-visible-surface=" + distance;
            Debug.Log(sample);
            if (distance > .025f) issues.Add(sample);
        }
    }

    [UnityTest]
    public IEnumerator DestinationPropsPickupVisibleContactsAndBodyLean()
    {
        GameloopCarryMotionTests.OpenTableMotionScene();
        yield return new EnterPlayMode();
        HoseCheck("ResetKeyboard");
        var adapter = C(GameObject.Find("FR_Level_1"), "TA.AdaptiveAnimation.AdaptiveSceneProps");
        for (float until = Time.time + 3f; !(bool)P(adapter, "IsReady") && Time.time < until;) yield return null;
        Assert.IsTrue((bool)P(adapter, "IsReady"));
        var p1 = GameObject.Find("Player1"); var p2 = GameObject.Find("Player2");
        var a = C(p1, "HPlayer.InteractionController"); var b = C(p2, "HPlayer.InteractionController");
        var surfaceIssues = new List<string>();
        var computer = GameObject.Find("Carry_Props_Computer_01");
        var item = C(computer, "HInteractions.Liftable");
        Assert.IsTrue((bool)P(C(computer, "TA.AdaptiveAnimation.ScenePropGripProvider"), "HasSurfaceGrips"));
        var load = C(computer, "TA.AdaptiveAnimation.CarryAnimationLoad");
        float originalWeight = (float)P(load, "WeightKg");
        Position(p1, new Vector3(30f, .35f, 28f), Quaternion.identity);
        Position(p2, new Vector3(34f, .35f, 28f), Quaternion.identity);
        Position(computer, new Vector3(30f, .75f, 28.65f), Quaternion.identity);
        yield return Wait(.3f);
        Call(a, "BeginPickup", item);
        Assert.IsTrue((bool)P(a, "IsPickingUp"));
        for (float until = Time.time + 4f; (bool)P(a, "IsPickingUp") && Time.time < until;) yield return null;
        Assert.AreSame(item, P(a, "HeldObject"), "Pickup_Grab must attach the level prop");
        F(load, "weightKg"); // Verify the authored load field before changing this test instance.
        load.GetType().GetField("weightKg", Flags).SetValue(load, 0f);
        yield return Wait(1.5f);
        Quaternion neutral = VisibleBone(p1, "spine.003").rotation;
        load.GetType().GetField("weightKg", Flags).SetValue(load, 50f);
        yield return Wait(1.5f);
        var lean = p1.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectBodyLeanController"));
        Assert.That((float)F(lean, "currentLoadKg"), Is.EqualTo(50f).Within(.01f));
        Assert.That((float)F(lean, "currentStylizedAngle"), Is.EqualTo(24f).Within(.6f));
        Assert.Greater((float)F(lean, "currentHeadLookUp"), 3f);
        float backward = BackwardChestRotation(p1, neutral);
        Debug.Log("GAMELOOP PROPS computer visible backward lean=" + backward);
        Assert.Greater(backward, 15f, "Visible replacement chest must lean backward under load");
        VisiblePropContacts(p1);
        CheckPropSurface(p1, computer, surfaceIssues);
        Keys("D"); yield return Wait(.5f); Keys();
        VisiblePropContacts(p1);
        CheckPropSurface(p1, computer, surfaceIssues);
        CooperativeHoseTests.Capture("Temp/Gameloop-Computer-Carry.png", p1.transform.position + Vector3.up * .4f);
        load.GetType().GetField("weightKg", Flags).SetValue(load, originalWeight);
        Call(a, "ReleaseHeldObject"); yield return Wait(1f);
        Assert.Less(Mathf.Abs((float)F(lean, "currentStylizedAngle")), .1f);

        var table = GameObject.Find("Carry_Props_Table_05");
        var team = C(table, "TA.AdaptiveAnimation.CooperativeCarryObject");
        Assert.IsTrue((bool)F(team, "cornerGrip"), "Office desk uses the calibrated corner grip");
        var teamLoad = C(table, "TA.AdaptiveAnimation.CarryAnimationLoad");
        Position(table, new Vector3(30f, .75f, 32f), Quaternion.identity);
        var role = T("TA.AdaptiveAnimation.CarryRole");
        Position(p1, (Vector3)Call(team, "GetStance", Enum.Parse(role, "Front"), .35f), Quaternion.Euler(0f, 180f, 0f));
        Position(p2, (Vector3)Call(team, "GetStance", Enum.Parse(role, "Back"), .35f), Quaternion.identity);
        Call(a, "PickUpObject", team); Call(b, "PickUpObject", team);
        for (float until = Time.time + 4f; P(team, "State").ToString() != "Carrying" && Time.time < until;) yield return null;
        Assert.AreEqual("Carrying", P(team, "State").ToString());
        teamLoad.GetType().GetField("weightKg", Flags).SetValue(teamLoad, 0f);
        yield return Wait(1.5f);
        Quaternion neutral1 = VisibleBone(p1, "spine.003").rotation;
        Quaternion neutral2 = VisibleBone(p2, "spine.003").rotation;
        teamLoad.GetType().GetField("weightKg", Flags).SetValue(teamLoad, 60f);
        yield return Wait(1.5f);
        foreach (var player in new[] { p1, p2 })
        {
            var teamLean = player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectBodyLeanController"));
            Assert.That((float)F(teamLean, "currentLoadKg"), Is.EqualTo(30f).Within(.1f));
            Assert.That((float)F(teamLean, "currentStylizedAngle"), Is.EqualTo(16f).Within(.6f));
            Assert.Greater(BackwardChestRotation(player, player == p1 ? neutral1 : neutral2), 10f);
            VisiblePropContacts(player);
            CheckPropSurface(player, table, surfaceIssues);
        }
        Vector3 before = table.transform.position;
        Keys("D", "RightArrow"); yield return Wait(.8f); Keys();
        Assert.Greater(Vector3.Distance(before, table.transform.position), .1f, "Team input moves actual furniture");
        VisiblePropContacts(p1); VisiblePropContacts(p2);
        CheckPropSurface(p1, table, surfaceIssues); CheckPropSurface(p2, table, surfaceIssues);
        CooperativeHoseTests.Capture("Temp/Gameloop-Table-Carry.png", (p1.transform.position + p2.transform.position) * .5f + Vector3.up * .4f);
        Call(a, "ReleaseHeldObject"); yield return Wait(1f);
        Assert.AreSame(team, P(b, "HeldObject"), "The remaining player must still hold the table");
        Position(p1, p1.transform.position + p1.transform.right * 4f, p1.transform.rotation);
        var support = GameObject.CreatePrimitive(PrimitiveType.Cube);
        support.transform.localScale = new Vector3(8f, .2f, 8f);
        support.transform.position = new Vector3(table.transform.position.x, -.1f, table.transform.position.z);
        Physics.SyncTransforms();
        Call(b, "BeginPlaceDown");
        Assert.IsTrue((bool)P(b, "IsPlacingDown"), "The remaining player can place the table on the fixture floor");
        for (float until = Time.time + 5f; (bool)P(b, "IsPickingUp") && Time.time < until;) yield return null;
        yield return Wait(1f);
        Assert.IsNull(P(b, "HeldObject"));
        var pushable = C(table, "TA.AdaptiveAnimation.ScenePropPushable");
        Assert.AreEqual(!(bool)P(pushable, "CanBePushed"), table.GetComponent<Rigidbody>().isKinematic,
            "Settled heavy furniture stays fixed; pushable props remain dynamic");
        foreach (var player in new[] { p1, p2 })
            Assert.Less(Mathf.Abs((float)F(player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectBodyLeanController")), "currentStylizedAngle")), .1f);
        Assert.IsEmpty(surfaceIssues, "Contact targets must also match the visible prop surface");
    }
}
