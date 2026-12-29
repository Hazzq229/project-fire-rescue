using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Evaluates the AdaptiveAnimation_Demo showcase stations by comparing
/// condition D (grip and lean disabled) vs condition A (both enabled)
/// across all 4 interaction categories and logs quantitative metrics + screenshots.
/// </summary>
public class ProceduralShowcaseEvaluationTests
{
    private const string DemoScene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    private const string OutputDir = "Temp/EvalShowcase";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static Type T(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);

    private static Component C(GameObject go, string typeName) => go.GetComponent(T(typeName));
    private static object Prop(object o, string name) => o.GetType().GetProperty(name, Flags).GetValue(o);
    private static object Field(object o, string name) => o.GetType().GetField(name, Flags).GetValue(o);

    private static object Call(object o, string name, params object[] args)
    {
        var method = o.GetType().GetMethods(Flags).First(m =>
            m.Name == name &&
            m.GetParameters().Length == args.Length &&
            m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(v => v));
        return method.Invoke(o, args);
    }

    private static IEnumerator Wait(float seconds)
    {
        for (float until = Time.time + seconds; Time.time < until;) yield return null;
    }

    private static void Place(GameObject go, Vector3 pos, Quaternion rot)
    {
        go.transform.SetPositionAndRotation(pos, rot);
        var rb = go.GetComponent<Rigidbody>();
        if (rb)
        {
            rb.position = pos;
            rb.rotation = rot;
            if (!rb.isKinematic)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }
        Physics.SyncTransforms();
    }

    private static Transform FindBone(Transform root, string boneName)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == boneName) return t;
        return null;
    }

    private readonly struct HandErrors
    {
        public readonly float Left, Right;
        public HandErrors(float left, float right) { Left = left; Right = right; }
        public bool Valid => Left >= 0f && Right >= 0f && IsFinite(Left) && IsFinite(Right);
        public float Mean => Left * 0.5f + Right * 0.5f;
        public bool BothBelow(float limit) => Valid && Left < limit && Right < limit;
        public override string ToString() =>
            $"valid={Valid}, left={Left:F5}m, right={Right:F5}m, handErr={Mean:F5}m";
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private static Transform MeasureBody(GameObject player, out Component gripCtrl, out float spinePitchDeg, out float ikWeight)
    {
        gripCtrl = player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"), true);
        Assert.NotNull(gripCtrl, player.name + " missing grip controller");
        var carryRig = Field(gripCtrl, "carryRig");
        Assert.NotNull(carryRig, player.name + " missing carry rig");
        ikWeight = (float)Prop(carryRig, "weight");
        Assert.IsTrue(IsFinite(ikWeight), player.name + " invalid rig weight");

        Transform visualRoot = player.transform.Find("CharacterAppearance");
        Transform searchRoot = visualRoot ? visualRoot : player.transform.Find("IDLE");
        Assert.NotNull(searchRoot, player.name + " missing skeleton");
        Transform chest = FindBone(searchRoot, "spine.003");
        Assert.NotNull(chest, player.name + " valid=False, missing spine.003");
        Vector3 localUp = player.transform.InverseTransformDirection(chest.up);
        Assert.IsTrue(IsFinite(localUp.z) && IsFinite(localUp.y) && (localUp.z != 0f || localUp.y != 0f),
            player.name + " valid=False, undefined chest pitch");
        spinePitchDeg = Mathf.Atan2(-localUp.z, localUp.y) * Mathf.Rad2Deg;
        return searchRoot;
    }

    private static HandErrors MeasurePose(GameObject player, Component provider, out float spinePitchDeg, out float ikWeight)
    {
        Transform root = MeasureBody(player, out var gripCtrl, out spinePitchDeg, out ikWeight);
        Transform leftTip = FindBone(root, "hand.L");
        Transform rightTip = FindBone(root, "hand.R");
        string sample = $"{player.name} frame={Time.frameCount} valid=False";
        Assert.NotNull(leftTip, sample + " missing hand.L");
        Assert.NotNull(rightTip, sample + " missing hand.R");
        Assert.NotNull(provider, sample + " missing grip provider");
        var actor = C(player, "HPlayer.InteractionController");
        Assert.NotNull(actor, sample + " missing holder");
        var args = new object[] { actor, Vector3.zero, Vector3.zero };
        var point = typeof(Vector3).MakeByRefType();
        var method = provider.GetType().GetMethod("TryGetGripPoints", new[] { actor.GetType(), point, point });
        Assert.NotNull(method, sample + " missing holder-specific grip method");
        Assert.IsTrue((bool)method.Invoke(provider, args), sample + " missing grip points on " + provider.name);

        Vector3 a = (Vector3)args[1];
        Vector3 b = (Vector3)args[2];
        bool swap = (bool)Field(gripCtrl, "swapHands");
        Vector3 targetL = swap ? b : a;
        Vector3 targetR = swap ? a : b;
        float left = Vector3.Distance(leftTip.position, targetL);
        float right = Vector3.Distance(rightTip.position, targetR);
        var errors = new HandErrors(left, right);
        Assert.IsTrue(errors.Valid, $"{player.name} frame={Time.frameCount} {errors}");
        return errors;
    }

    [Test]
    public void ContactLimitRequiresTwoValidHands()
    {
        const float limit = 0.04f;
        foreach (float invalid in new[] { -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Assert.IsFalse(new HandErrors(invalid, 0f).BothBelow(limit));
            Assert.IsFalse(new HandErrors(0f, invalid).BothBelow(limit));
        }
        Assert.IsFalse(new HandErrors(0f, limit).BothBelow(limit));
        Assert.IsFalse(new HandErrors(0.06f, 0f).BothBelow(limit));
        Assert.IsTrue(new HandErrors(0f, 0.03f).BothBelow(limit));
    }

    private static void CaptureCloseUp(string fileName, Vector3 focus, Vector3 offset)
    {
        Directory.CreateDirectory(OutputDir);
        var camGo = new GameObject("EvalShotCam");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.fieldOfView = 45f;
        if (fileName.StartsWith("Brace_") || fileName.StartsWith("Stride_2_") || fileName.StartsWith("Stride_3_")) cam.cullingMask &= ~LayerMask.GetMask("UI", "WorldSpace UI");
        cam.transform.position = focus + offset;
        cam.transform.LookAt(focus);

        var rt = new RenderTexture(800, 500, 24);
        cam.targetTexture = rt;
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        cam.Render();

        var tex = new Texture2D(800, 500, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 800, 500), 0, 0);
        tex.Apply();
        File.WriteAllBytes(Path.Combine(OutputDir, fileName), tex.EncodeToPNG());

        RenderTexture.active = prev;
        cam.targetTexture = null;
        UnityEngine.Object.DestroyImmediate(tex);
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(camGo);
    }

    static float HeadRoll(Transform rig)
    {
        var head = FindBone(rig, "spine.006");
        return Vector3.SignedAngle(Vector3.ProjectOnPlane(Vector3.up, head.forward), head.up, head.forward);
    }

    [UnityTest]
    public IEnumerator DemoSpawnKeepsBothPlayersOnFloor()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        var keyboard = typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic);
        void Keys(params string[] keys) => keyboard.Invoke(null, new object[] { keys });
        var mesh = new Mesh();
        float previous = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = Time.fixedDeltaTime;
            Keys();
            yield return Wait(.8f);
            // Measure the live spawn before Place() can hide a bad height on a Y-locked rigidbody.
            var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
            var start = players.Select(p => p.transform.position).ToArray();
            var floor = GameObject.Find("Floor").GetComponent<Collider>().bounds.max.y;
            var shoes = players.Select(p => p.transform.Find("CharacterAppearance")
                .GetComponentsInChildren<SkinnedMeshRenderer>().Single(r => r.enabled && r.name.EndsWith("Sepatu"))).ToArray();
            float[] minRoll = { 180f, 180f }, maxRoll = { -180f, -180f };
            for (int frame = 0; frame <= 42; frame++)
            {
                if (frame == 1) Keys("W", "UpArrow");
                if (frame == 21) Keys();
                yield return null;
                for (int i = 0; i < players.Length; i++)
                {
                    var player = players[i];
                    float gap = player.GetComponent<CapsuleCollider>().bounds.min.y - floor;
                    Assert.That(gap, Is.EqualTo(0f).Within(.002f), player.name + " collider at spawn");
                    shoes[i].BakeMesh(mesh, true);
                    float sole = mesh.vertices.Min(v => shoes[i].transform.TransformPoint(v).y) - floor;
                    Assert.That(sole, Is.InRange(-.009f, .018f), $"{player.name} support sole at frame {frame}");
                    var rig = player.transform.Find("CharacterAppearance");
                    float roll = HeadRoll(rig);
                    if (frame >= 6 && frame <= 21)
                    {
                        minRoll[i] = Mathf.Min(minRoll[i], roll);
                        maxRoll[i] = Mathf.Max(maxRoll[i], roll);
                    }
                    if (frame == 42)
                    {
                        Debug.Log($"WOBBLE free {player.name} arc={maxRoll[i] - minRoll[i]:F2} settled={roll:F2}");
                        Assert.That(maxRoll[i] - minRoll[i], Is.InRange(11f, 24f), player.name + " running head arc");
                        Assert.Less(Mathf.Abs(roll), 2f, player.name + " should settle after stopping");
                    }
                    if (frame == 0 || frame == 15 || frame == 42)
                        Debug.Log($"GROUND {player.name} frame={frame} capsule={gap:F5} sole={sole:F5}");
                    if (frame == 0)
                        CaptureCloseUp($"Ground_{player.name}.png", player.transform.position + Vector3.up * .45f,
                            new Vector3(1.1f, .02f, 2.3f));
                }
            }
            for (int i = 0; i < players.Length; i++)
                Assert.Greater(Vector3.Distance(players[i].transform.position, start[i]), .1f, players[i].name);
        }
        finally
        {
            Keys();
            Time.captureDeltaTime = previous;
            UnityEngine.Object.DestroyImmediate(mesh);
        }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator BadakCanBeRescuedAtDemoCorner() => ExerciseBadakFall(true);

    [UnityTest]
    public IEnumerator BadakCanBeRescuedAlongDemoWall() => ExerciseBadakFall(false);

    [UnityTest]
    public IEnumerator GameplayBadakCornerRescue() => ExerciseBadakFall(true, true);

    [UnityTest]
    public IEnumerator GameplayBadakWallRescue() => ExerciseBadakFall(false, true);

    // Reuse the demo measurements with the actual gameplay spawns. A temporary
    // platform outside the level keeps the samples independent of random fires and props.
    static void OpenRescueScene(bool gameplay)
    {
        if (gameplay) GameloopCarryMotionTests.OpenTableMotionScene();
        else EditorSceneManager.OpenScene(DemoScene);
    }

    static void RescuePlatform(bool walls)
    {
        void Block(string name, Vector3 position, Vector3 size)
        {
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.name = name;
            block.transform.position = position;
            block.transform.localScale = size;
        }
        Block("RescueFloor", Vector3.zero, new Vector3(24, 1, 24));
        if (!walls) return;
        Block("Col_North", new Vector3(0, 2, 3.9f), new Vector3(14, 4, .2f));
        Block("Col_South", new Vector3(0, 2, -3.9f), new Vector3(14, 4, .2f));
        Block("Col_Div2_N", new Vector3(6.47f, 2, 0), new Vector3(.2f, 4, 8));
        Physics.SyncTransforms(); // Read the placed wall bounds, not the default primitive at the origin.
    }

    static IEnumerator ExerciseBadakFall(bool corner, bool gameplay = false)
    {
        OpenRescueScene(gameplay);
        yield return new EnterPlayMode();
        var keyboard = typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic);
        void Keys(params string[] keys) => keyboard.Invoke(null, new object[] { keys });
        float previous = Time.captureDeltaTime;
        var mesh = new Mesh();
        try
        {
            Time.captureDeltaTime = Time.fixedDeltaTime;
            Keys();
            yield return Wait(.6f);
            var npc = GameObject.Find(gameplay ? "BadakSurvivor" : "Demo_BadakSurvivor");
            if (gameplay) RescuePlatform(true);
            var victim = C(npc, "VictimAI");
            var team = C(npc, "TA.AdaptiveAnimation.CooperativeCarryObject");
            var animator = npc.GetComponentInChildren<Animator>();
            var head = FindBone(animator.transform, "spine.006");
            var skins = npc.GetComponentsInChildren<SkinnedMeshRenderer>().Where(s => s.enabled).ToArray();
            float north = GameObject.Find("Col_North").GetComponent<Collider>().bounds.min.z;
            float south = GameObject.Find("Col_South").GetComponent<Collider>().bounds.max.z;
            float east = GameObject.Find("Col_Div2_N").GetComponent<Collider>().bounds.min.x;
            var start = new Vector3(corner ? east - .41f : 4.15f, 1.02f, north - .41f);
            Place(npc, start, Quaternion.LookRotation(corner ? Vector3.left : Vector3.back));
            Call(victim, "ApplyFireDamage", float.MaxValue);
            float maxX = -100f, maxZ = -100f, minZ = 100f, jitter = 0f;
            var vertices = new System.Collections.Generic.List<Vector3>();
            void CheckMesh()
            {
                foreach (var skin in skins)
                {
                    skin.BakeMesh(mesh, true);
                    mesh.GetVertices(vertices);
                    var world = skin.transform.localToWorldMatrix;
                    foreach (var v in vertices)
                    {
                        Vector3 point = world.MultiplyPoint3x4(v);
                        maxX = Mathf.Max(maxX, point.x);
                        maxZ = Mathf.Max(maxZ, point.z);
                        minZ = Mathf.Min(minZ, point.z);
                    }
                }
            }
            int frames = 0;
            while (animator.speed > 0f && frames++ < 350)
            {
                yield return null;
                if (frames % 4 == 0) CheckMesh();
            }
            Assert.Zero(animator.speed, "Collapse must finish before measuring the settled pose");
            var facing = head.rotation;
            var rest = npc.transform.position;
            for (int frame = 0; frame < 24; frame++)
            {
                yield return null;
                Assert.Less(Vector3.Distance(rest, npc.transform.position), .002f, "Downed root drift");
                jitter = Mathf.Max(jitter, Quaternion.Angle(facing, head.rotation));
                if (frame < 3) CheckMesh();
            }
            Debug.Log($"FALL corner={corner} north={north-maxZ:F3} east={east-maxX:F3} head={jitter:F2} root={rest:F2} yaw={npc.transform.eulerAngles.y:F1} frames={frames}");
            CaptureCloseUp($"Brace_Fall_{corner}.png", rest - npc.transform.forward * .85f, new Vector3(-1.8f, 3.5f, -2.1f));
            Assert.GreaterOrEqual(north - maxZ, -.015f, "Badak crosses the north wall");
            Assert.GreaterOrEqual(east - maxX, -.015f, "Badak crosses the partition");
            Assert.Less(jitter, .2f, "A settled head must stay still");

            var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
            var center = (Vector3)Prop(victim, "PickupCenter");
            if (!corner)
            {
                // The extended pickup axis must not bypass line of sight through a thin partition.
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.transform.position = center - npc.transform.right * .54f;
                wall.transform.rotation = npc.transform.rotation;
                wall.transform.localScale = new Vector3(.08f, 3f, 3f);
                var blocked = center - npc.transform.right * 1.05f;
                blocked.y = .674f;
                Place(players[0], blocked, Quaternion.LookRotation(npc.transform.right));
                var first = C(players[0], "HPlayer.InteractionController");
                Call(first, "RefreshCandidate");
                Assert.AreNotSame(team, Field(first, "currentCandidate"));
                wall.SetActive(false);
                UnityEngine.Object.Destroy(wall);
            }
            for (int i = 0; i < 2; i++)
            {
                Vector3 point = center + npc.transform.right * (i == 0 ? -.83f : .83f);
                point.y = .674f;
                Place(players[i], point, Quaternion.LookRotation(npc.transform.right * (i == 0 ? 1 : -1)));
            }
            yield return Wait(.14f);
            for (int i = 0; i < 2; i++)
            {
                var actor = C(players[i], "HPlayer.InteractionController");
                Keys(i == 0 ? "F" : "RightCtrl");
                yield return Wait(.08f);
                Keys();
                for (float until = Time.time + 2f; Prop(actor, "HeldObject") == null && Time.time < until;)
                    yield return null;
                Assert.AreSame(team, Prop(actor, "HeldObject"), players[i].name + " must pick up Badak");
                if (i == 0)
                {
                    yield return Wait(.3f);
                    Assert.Less(Quaternion.Angle(facing, head.rotation), .2f, "Waiting for P2 should not shake the head");
                }
            }
            yield return Wait(2f);
            Debug.Log($"LIFT {Prop(team, "State")} {npc.transform.position:F3} {players[0].transform.position:F3} {players[1].transform.position:F3}");
            Assert.AreEqual("Carrying", Prop(team, "State").ToString());
            CaptureCloseUp($"Brace_Rescue_{corner}.png", npc.transform.position + Vector3.up * .25f,
                -npc.transform.forward * 2.6f + Vector3.up * 1.8f);
            if (!corner)
            {
                // Move the formation to the opposite wall so the original fall direction is now blocked.
                Vector3 shift = Vector3.forward * (south + 1.25f - npc.transform.position.z);
                foreach (var player in players) Place(player, player.transform.position + shift, player.transform.rotation);
                Place(npc, npc.transform.position + shift, npc.transform.rotation);
                yield return Wait(.15f);
            }
            foreach (var player in players)
            {
                Call(C(player, "HPlayer.InteractionController"), "ReleaseHeldObject");
                for (int frame = 0; frame < 25; frame++)
                {
                    yield return null;
                    if (frame % 4 == 0) CheckMesh();
                }
            }
            Assert.AreEqual("Idle", Prop(team, "State").ToString());
            Assert.GreaterOrEqual(minZ - south, -.015f, "Staggered release crosses south wall");
            CheckMesh();
            Assert.GreaterOrEqual(north - maxZ, -.015f, "Set-down crosses wall");
            Assert.GreaterOrEqual(east - maxX, -.015f, "Set-down crosses partition");
        }
        finally
        {
            Keys();
            Time.captureDeltaTime = previous;
            UnityEngine.Object.DestroyImmediate(mesh);
        }
        yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator SurvivorStrideMatchesMovingCarryOnBothPlayers() => ExerciseSurvivorStride(false);

    [UnityTest]
    public IEnumerator BadakSupportWithRescuersOnOppositeSides() => ExerciseSurvivorStride(true);

    [UnityTest]
    public IEnumerator GameplaySurvivorStride() => ExerciseSurvivorStride(false, true);

    [UnityTest]
    public IEnumerator GameplayBadakSwappedSides() => ExerciseSurvivorStride(true, true);

    // Start with a fresh survivor for each assignment. Releasing the first carry can
    // trigger the rescue sequence, so the same NPC cannot be assumed liftable twice.
    private IEnumerator ExerciseSurvivorStride(bool oppositeSides, bool gameplay = false)
    {
        OpenRescueScene(gameplay);
        yield return new EnterPlayMode();
        var keyboard = typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic);
        void Keys(params string[] keys) => keyboard.Invoke(null, new object[] { keys });
        float previous = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = Time.fixedDeltaTime;
            Keys();
            yield return Wait(.5f);
            var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
            var actors = players.Select(p => C(p, "HPlayer.InteractionController")).ToArray();
            var tupai = GameObject.Find(gameplay ? "Victim" : "Demo_TupaiSurvivor");
            var badak = GameObject.Find(gameplay ? "BadakSurvivor" : "Demo_BadakSurvivor");
            if (gameplay)
            {
                RescuePlatform(false);
                foreach (var npc in new[] { tupai, badak })
                    Call(C(npc, "VictimAI"), "ApplyFireDamage", float.MaxValue);
            }
            Place(players[0], new Vector3(1f, .68f, -1f), Quaternion.identity);
            yield return Wait(7f);
            var origin = new Vector3(3.55f, 1.15f, 0f);
            var heading = Quaternion.Euler(0, 90, 0);
            Place(badak, new Vector3(4.2f, 1f, -2.6f), heading);
            foreach (int mode in oppositeSides ? new[] { 3 } : new[] { 0, 1, 2 })
            {
                bool pair = mode >= 2;
                var victim = pair ? badak : tupai;
                var item = C(victim, "HInteractions.Liftable");
                var grip = C(victim, "TA.AdaptiveAnimation." + (pair ? "SideBySideSurvivorGrip" : "SurvivorGripProvider"));
                Place(victim, origin, heading);
                yield return Wait(.25f);
                int[] carriers = pair ? new[] { 0, 1 } : new[] { mode };
                if (oppositeSides) Place(tupai, new Vector3(2f, 1f, -2.5f), heading);
                foreach (int i in carriers)
                {
                    Vector3 approach = pair ? victim.transform.right * (i == mode - 2 ? 1 : -1) : Vector3.right;
                    Vector3 pos = victim.transform.position - approach * (pair ? .65f : .48f);
                    pos.y = .68f;
                    Place(players[i], pos, Quaternion.LookRotation(approach));
                }
                yield return Wait(.4f);
                var originalBindings = players.SelectMany(p => p.transform.Find("CharacterAppearance")
                    .GetComponentsInChildren<SkinnedMeshRenderer>()).Where(r => r.enabled)
                    .ToDictionary(r => r, r => r.bones);
                foreach (int i in carriers) Call(actors[i], "BeginPickup", item);
                yield return Wait(3f);
                foreach (int i in carriers)
                {
                    Assert.AreSame(item, Prop(actors[i], "HeldObject"), $"mode {mode} player {i}");
                    Assert.IsTrue((bool)Prop(C(players[i], "ThirdPersonPlayerController"), "CanPlantWalkingFeet"));
                    Assert.IsTrue((bool)Prop(C(players[i], "TA.AdaptiveAnimation.SurvivorCarryAnimation"),
                        pair ? "UsesSideBySidePose" : "UsesShoulderPose"));
                }

                if (pair)
                {
                    CaptureCloseUp($"Brace_Oblique_{mode}.png", victim.transform.position + Vector3.up * .11f,
                        victim.transform.forward * 2.65f + victim.transform.right * (mode == 2 ? 1.15f : -1.15f)
                        + Vector3.up * 1.3f);
                    CaptureCloseUp($"Brace_Front_{mode}.png", victim.transform.position + Vector3.up * .22f,
                        victim.transform.forward * 2.84f + Vector3.up * .68f);
                    CaptureCloseUp($"Brace_{mode}.png", victim.transform.position + Vector3.up * .22f,
                        players[0].transform.forward * 3.05f + Vector3.up * 1.35f);
                    CaptureCloseUp($"Brace_Overhead_{mode}.png", victim.transform.position + Vector3.up * .2f,
                        players[0].transform.forward * 1.85f + Vector3.up * 3.1f);
                    foreach (var player in players)
                    {
                        CheckSupportTurn(player, victim);
                        CheckSupportJacket(player);
                    }
                }
                foreach (int i in carriers) CheckHeadClearance(players[i], victim, pair);
                var start = victim.transform.position;
                float span = Vector3.Distance(players[0].transform.position, players[1].transform.position);
                float[] peakError = new float[2], minStep = { 1f, 1f }, maxStep = { -1f, -1f };
                float[] minRoll = { 180f, 180f }, maxRoll = { -180f, -180f };
                Keys(mode == 1 ? "RightArrow" : "D");
                for (int frame = 0; frame < 30; frame++)
                {
                    if (frame == 15) Keys(pair ? "RightArrow" : mode == 1 ? "UpArrow" : "W");
                    yield return null;
                    if (frame < 6) continue;
                    foreach (int i in carriers)
                    {
                        var player = players[i];
                        var error = MeasurePose(player, grip, out _, out float ik);
                        Assert.Greater(ik, .9f);
                        peakError[i] = Mathf.Max(peakError[i], Mathf.Max(error.Left, error.Right));
                        var visual = player.transform.Find("CharacterAppearance");
                        float roll = HeadRoll(visual);
                        minRoll[i] = Mathf.Min(minRoll[i], roll);
                        maxRoll[i] = Mathf.Max(maxRoll[i], roll);
                        float step = FindBone(visual, "foot.L").position.y - FindBone(visual, "foot.R").position.y;
                        minStep[i] = Mathf.Min(minStep[i], step);
                        maxStep[i] = Mathf.Max(maxStep[i], step);
                        if (frame == 13 || frame == 28)
                        {
                            var animator = player.GetComponent<Animator>();
                            if (pair)
                            {
                                CheckSupportTurn(player, victim);
                                CheckSupportJacket(player);
                            }
                            CheckHeadClearance(player, victim, pair);
                            // A single leader moves the following rescuer more slowly than a solo carry.
                            var velocity = (Vector3)Prop(C(player, "ThirdPersonPlayerController"), "LocomotionVelocity");
                            float expectedMask = 1f - .36f * Mathf.SmoothStep(0f, 1f, velocity.magnitude / .7f);
                            float mask = animator.GetLayerWeight(animator.GetLayerIndex("Carry Layer"));
                            Debug.Log($"SURVIVOR {mode} {player.name} frame={frame} speed={velocity.magnitude:F3} mask={mask:F3}");
                            Assert.Less(mask, .95f);
                            Assert.That(mask, Is.EqualTo(expectedMask).Within(.03f));
                        }
                    }
                    if (frame == 13 || frame == 28)
                        CaptureCloseUp($"Stride_{mode}_{frame}.png", pair ? victim.transform.position + Vector3.up * .22f :
                            players[mode].transform.position + Vector3.up * .45f,
                            pair ? players[0].transform.forward * 3.15f + Vector3.up * 1.14f + players[0].transform.right * (frame == 13 ? -.45f : .45f) : players[mode].transform.forward * 2.35f + Vector3.up * (frame == 13 ? .42f : 1.1f) + players[mode].transform.right * (frame == 13 ? .12f : 1.25f));
                }
                if (pair)
                {
                    var before = victim.transform.position;
                    var facing = victim.transform.rotation;
                    Keys("W", "RightArrow");
                    yield return Wait(.3f);
                    Assert.Greater(Vector3.Distance(before, victim.transform.position), .05f);
                    foreach (var player in players) CheckSupportFit(player.transform.Find("CharacterAppearance"));
                    Assert.Greater(Quaternion.Angle(facing, victim.transform.rotation), 1f);
                    foreach (var player in players)
                        Assert.IsTrue(MeasurePose(player, grip, out _, out _).BothBelow(.04f));
                }
                Keys();
                float distance = Vector3.Distance(start, victim.transform.position);
                Assert.Greater(distance, .12f);
                if (pair) Assert.That(Vector3.Distance(players[0].transform.position, players[1].transform.position),
                    Is.EqualTo(span).Within(.025f));
                yield return Wait(.45f);
                if (pair && !gameplay)
                {
                    // Wider shoulder spacing must still fit through both open leaves.
                    var doorCtrl = C(players[0], "HPlayer.DoorInteractionController");
                    foreach (var doorName in new[] { "Door2_South", "Door2_North" })
                    {
                        var door = C(GameObject.Find(doorName), "HGame.Objects.DoorInteractable");
                        Call(door, "TryReserve", doorCtrl, true);
                        Call(door, "PerformReservedAction", doorCtrl);
                        Call(door, "Release", doorCtrl);
                    }
                    yield return Wait(.8f);
                    var lane = new Vector3(5.1f, victim.transform.position.y, 0f);
                    // Translate as a group. Overwriting the post-turn yaw would trigger
                    // re-levelling around a single grip and invalidate the spacing check.
                    Vector3 shift = lane - victim.transform.position;
                    foreach (var player in players)
                        Place(player, player.transform.position + shift, player.transform.rotation);
                    Place(victim, lane, victim.transform.rotation);
                    yield return Wait(.25f);
                    Keys("D", "RightArrow");
                    for (float end = Time.time + 7f; Time.time < end && victim.transform.position.x < 8.3f;)
                        yield return null;
                    Keys();
                    Debug.Log($"DOOR Badak {victim.transform.position:F3}, P1={players[0].transform.position:F3}, P2={players[1].transform.position:F3}");
                    foreach (var actor in actors)
                        Assert.AreSame(item, Prop(actor, "HeldObject"), "Both rescuers must still support Badak");
                    Assert.That(Vector3.Distance(players[0].transform.position, players[1].transform.position),
                        Is.EqualTo(span).Within(.025f));
                    Assert.Greater(victim.transform.position.x, 8.2f);
                    yield return Wait(.45f);
                }
                foreach (int i in carriers)
                {
                    var animator = players[i].GetComponent<Animator>();
                    Debug.Log($"SURVIVOR {victim.name} {players[i].name} travel={distance:F3} handMax={peakError[i]:F3} footRange={maxStep[i]-minStep[i]:F3}");
                    Assert.Less(peakError[i], .04f, "Moving wrist must stay on the survivor support point");
                    Assert.Greater(maxStep[i] - minStep[i], .01f);
                    float arc = maxRoll[i] - minRoll[i];
                    Debug.Log($"WOBBLE {victim.name} {players[i].name} arc={arc:F2}");
                    Assert.That(arc, Is.InRange(pair ? 3f : 5f, pair ? 11f : 20f), "Moving head must sway within the carry pose");
                    Assert.That(animator.GetLayerWeight(animator.GetLayerIndex("Carry Layer")), Is.EqualTo(1f).Within(.02f));
                    Call(actors[i], "ReleaseHeldObject");
                }
                yield return Wait(.5f);
                if (pair)
                    foreach (var entry in originalBindings)
                        CollectionAssert.AreEqual(entry.Value, entry.Key.bones, "Restore bones after release for " + entry.Key.name);
                if (!pair)
                {
                    Place(players[mode], new Vector3(2f, .68f, 1.5f), heading);
                    Place(tupai, new Vector3(2f, 1f, -2.5f), heading);
                }
            }
        }
        finally
        {
            Keys();
            Time.captureDeltaTime = previous;
        }
    }

    // Sample the rendered meshes. A wrist can reach its target while two heads still intersect.
    static void CheckHeadClearance(GameObject player, GameObject victim, bool pair)
    {
        var skin = player.transform.Find("CharacterAppearance").GetComponentsInChildren<SkinnedMeshRenderer>();
        var npc = victim.GetComponentsInChildren<SkinnedMeshRenderer>().Single(r => r.enabled &&
            r.name == (pair ? "Cube.143" : "FR_Tupai_Cube.013"));
        var head = skin.Single(r => r.enabled && r.name.EndsWith("Kepala"));
        var helmet = skin.Single(r => r.enabled && (r.name.EndsWith("Helm") || r.name == "Topi_Pemadam"));
        var axis = player.transform.right;
        if (pair && Vector3.Dot(victim.transform.position - player.transform.position, axis) < 0f) axis = -axis;
        var mesh = new Mesh();
        float Edge(SkinnedMeshRenderer renderer, Vector3 direction)
        {
            renderer.BakeMesh(mesh, true);
            var matrix = renderer.localToWorldMatrix;
            float edge = float.NegativeInfinity;
            foreach (var vertex in mesh.vertices)
                edge = Mathf.Max(edge, Vector3.Dot(matrix.MultiplyPoint3x4(vertex), direction));
            return edge;
        }
        try
        {
            float gap = -Edge(npc, -axis) - Mathf.Max(Edge(head, axis), Edge(helmet, axis));
            Debug.Log($"CLEARANCE {player.name} {victim.name} headGap={gap:F3}m");
            Assert.Greater(gap, .01f, player.name + " head and helmet clearance");
        }
        finally { UnityEngine.Object.DestroyImmediate(mesh); }
    }

    static void CheckSupportFit(Transform rig)
    {
        var chest = FindBone(rig, "spine.003");
        var neck = FindBone(rig, "spine.004");
        float offset = Vector3.ProjectOnPlane(neck.position - chest.position, Vector3.up).magnitude;
        Assert.Less(offset, .17f, rig.parent.name + " neck must stay over the collar");
        foreach (var side in new[] { "L", "R" })
        {
            var hand = FindBone(rig, "hand." + side);
            Assert.Less(Quaternion.Angle(hand.localRotation, Quaternion.identity), 30f,
                rig.parent.name + " wrist folded into the cuff on " + side);
        }
    }

    static void CheckSupportTurn(GameObject player, GameObject survivor)
    {
        var rig = player.transform.Find("CharacterAppearance");
        CheckSupportFit(rig);
        var toPatient = survivor.transform.position - player.transform.position;
        float sign = Mathf.Sign(Vector3.Dot(toPatient, survivor.transform.right));
        var across = FindBone(rig, "upper_arm.R").position - FindBone(rig, "upper_arm.L").position;
        float yaw = sign * Vector3.SignedAngle(survivor.transform.right,
            Vector3.ProjectOnPlane(across, Vector3.up), Vector3.up);
        // The visible face should look in at Badak and the helmet should tip out.
        var head = FindBone(rig, "spine.006");
        float gaze = sign * Vector3.Dot(head.forward, survivor.transform.right);
        float tilt = -sign * Vector3.Dot(head.up, survivor.transform.right);
        Assert.Greater(gaze, .75f, player.name + " should look toward the survivor");
        Assert.Greater(tilt, .10f, player.name + " helmet should lean away from the survivor");
        var outer = FindBone(rig, sign > 0 ? "hand.L" : "hand.R");
        var wrist = FindBone(survivor.GetComponentInChildren<Animator>().transform, sign > 0 ? "hand.L" : "hand.R");
        float gap = Vector3.Distance(outer.position, wrist.position);
        Debug.Log($"BRACE {player.name} side={sign} yaw={yaw:F1} wristGap={gap:F3}");
        Assert.That(yaw, Is.EqualTo(40f).Within(5f), player.name + " must turn toward Badak");
        Assert.Less(gap, .10f, player.name + " outer palm must support the draped wrist");
    }

    // A wrist can reach the target while the jacket is pulled apart by a different bone.
    static void CheckSupportJacket(GameObject player)
    {
        var skin = player.transform.Find("CharacterAppearance").GetComponentsInChildren<SkinnedMeshRenderer>()
            .Single(r => r.enabled && r.name.EndsWith("Baju") && !r.name.Contains("_"));
        var mesh = new Mesh();
        try
        {
            skin.BakeMesh(mesh, true);
            var posed = mesh.vertices;
            var rest = skin.sharedMesh.vertices;
            var triangles = mesh.triangles;
            int edges = 0, stretched = 0;
            for (int i = 0; i < triangles.Length; ++i)
            {
                int a = triangles[i], b = triangles[i % 3 == 2 ? i - 2 : i + 1];
                float length = Vector3.Distance(rest[a], rest[b]);
                if (length < .000001f) continue;
                ++edges;
                if (Vector3.Distance(posed[a], posed[b]) > 2.4f * length) ++stretched;
            }
            Assert.Greater(edges, 0);
            Assert.Less(stretched, edges * .01f, player.name + " jacket stretched during two-player support");
        }
        finally { UnityEngine.Object.DestroyImmediate(mesh); }
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (!Application.isPlaying) yield break;
        yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(DemoScene);
    }

    [UnityTest]
    public IEnumerator EvaluateProceduralLayerOffVsOnAcrossAllShowcaseStations()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return Wait(0.4f);

        var toggleGo = GameObject.Find("Adaptive Animation System");
        Assert.NotNull(toggleGo, "Adaptive Animation System must exist");
        var toggle = C(toggleGo, "TA.AdaptiveAnimation.ProceduralLayerDemoToggle");
        Assert.NotNull(toggle, "ProceduralLayerDemoToggle must be attached");
        Assert.IsTrue((bool)Prop(toggle, "ProceduralLayerEnabled"));

        var p1 = GameObject.Find("Player1");
        var p2 = GameObject.Find("Player2");
        var actor1 = C(p1, "HPlayer.InteractionController");
        var actor2 = C(p2, "HPlayer.InteractionController");

        // Confirm AdaptiveAnimationManager is active on both players in AdaptiveAnimation_Demo.
        var mgr1 = p1.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")) as Behaviour;
        var mgr2 = p2.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")) as Behaviour;
        Assert.NotNull(mgr1, "Player1 must have AdaptiveAnimationManager attached in AdaptiveAnimation_Demo");
        Assert.NotNull(mgr2, "Player2 must have AdaptiveAnimationManager attached in AdaptiveAnimation_Demo");
        Assert.IsTrue(mgr1.isActiveAndEnabled, "Player1 AdaptiveAnimationManager must be enabled");
        Assert.IsTrue(mgr2.isActiveAndEnabled, "Player2 AdaptiveAnimationManager must be enabled");

        var report = new System.Text.StringBuilder();
        report.AppendLine("=== GRIP AND LEAN SNAPSHOTS (A = ON, D = OFF). DISTANCES IN METRES ===");

        // 0a. Verify P1 & P2 Input Scheme Isolation (Bug 1 Fix: WASD must NOT move P2!)
        {
            var pi1 = p1.GetComponent(T("UnityEngine.InputSystem.PlayerInput"));
            var pi2 = p2.GetComponent(T("UnityEngine.InputSystem.PlayerInput"));
            string s1 = (string)Prop(pi1, "currentControlScheme");
            string s2 = (string)Prop(pi2, "currentControlScheme");
            report.AppendLine($"[InputIsolation] P1 scheme='{s1}' | P2 scheme='{s2}'");
            Assert.AreEqual("KeyboardWASD", s1, "Player1 must be bound exclusively to KeyboardWASD");
            Assert.AreEqual("KeyboardArrows", s2, "Player2 must be bound exclusively to KeyboardArrows");
        }

        // 0b. Overview & room close-ups of the Gameloop-style Modular 3-Room Tutorial
        CaptureCloseUp("Eval_Overview_3Rooms.png", new Vector3(1.5f, 0.5f, 0f), new Vector3(0f, 14.8f, -14.5f));
        CaptureCloseUp("Eval_Room1_Blockade.png", new Vector3(-6.2f, 0.7f, 0f), new Vector3(-5.8f, 5.2f, -4.4f));
        CaptureCloseUp("Eval_Dividers_Grounded.png", new Vector3(-1.8f, 1.0f, -0.5f), new Vector3(-4.2f, 1.2f, -4.6f));

        // 0b1. Verify all 4 interior glass dividers sit flush on the floor (minY == 0.50)
        foreach (string divName in new[] { "DividerGlass_1_North", "DividerGlass_1_South", "DividerGlass_2_North", "DividerGlass_2_South" })
        {
            var div = GameObject.Find(divName);
            Assert.NotNull(div, divName);
            Bounds b = default; bool has = false;
            foreach (var r in div.GetComponentsInChildren<Renderer>(true))
                if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds);
            Assert.That(b.min.y, Is.InRange(0.47f, 0.53f), divName + " must sit flush on floor (Y=0.50)");
        }

        // 0b2. Verify Room 1 messy two-stage barricade seals the corridor (no bypass without moving objects!)
        {
            int clearLanes = 0;
            for (float z = -3.55f; z <= 3.56f; z += 0.25f)
            {
                Vector3 pBottom = new Vector3(-8.8f, 0.75f, z);
                Vector3 pTop    = new Vector3(-8.8f, 1.35f, z);
                bool hit = Physics.CapsuleCast(pBottom, pTop, 0.22f, Vector3.right, 4.6f, ~0, QueryTriggerInteraction.Ignore);
                if (!hit) clearLanes++;
            }
            report.AppendLine($"[Room1:MessyBlockadeSeal] Clear bypass lanes across Z=[-3.55..+3.55] = {clearLanes} (must be 0)");
            Assert.AreEqual(0, clearLanes, "Room 1 obstacle barricade must completely block players from walking around without moving objects");
        }

        // 0b3. Verify Room 2 NPCs walk/panic inside confined post-fire pocket while players are in Room 1,
        //      never cross fire (X > 2.3), and do NOT collapse until 5 seconds after player enters Room 2!
        {
            var tupaiNpc = GameObject.Find("Demo_TupaiSurvivor");
            var badakNpc = GameObject.Find("Demo_BadakSurvivor");
            var r2Ctrl = C(toggleGo, "TA.AdaptiveAnimation.DemoRoom2NpcController");
            Assert.NotNull(r2Ctrl, "DemoRoom2NpcController must be attached");
            Vector3 tStart = tupaiNpc.transform.position;
            Vector3 bStart = badakNpc.transform.position;
            float tMaxDist = 0f, bMaxDist = 0f;
            float tMinX = tStart.x, bMinX = bStart.x;

            for (float until = Time.time + 1.8f; Time.time < until;)
            {
                tMaxDist = Mathf.Max(tMaxDist, Vector3.Distance(tStart, tupaiNpc.transform.position));
                bMaxDist = Mathf.Max(bMaxDist, Vector3.Distance(bStart, badakNpc.transform.position));
                tMinX = Mathf.Min(tMinX, tupaiNpc.transform.position.x);
                bMinX = Mathf.Min(bMinX, badakNpc.transform.position.x);
                yield return null;
            }
            var tAi = C(tupaiNpc, "VictimAI");
            var bAi = C(badakNpc, "VictimAI");
            string tStateBefore = Field(tAi, "currentState").ToString();
            string bStateBefore = Field(bAi, "currentState").ToString();
            report.AppendLine($"[Room2:NpcConfinedPatrol] Tupai moved={tMaxDist:0.00}m minX={tMinX:0.00} state={tStateBefore} | Badak moved={bMaxDist:0.00}m minX={bMinX:0.00} state={bStateBefore}");
            Assert.That(tMaxDist, Is.GreaterThan(0.15f), "Tupai should walk/panic in Room 2 post-fire zone");
            Assert.That(bMaxDist, Is.GreaterThan(0.15f), "Badak should walk/panic in Room 2 post-fire zone");
            Assert.That(tMinX, Is.GreaterThan(2.2f), "Tupai must stay confined behind the fire wall");
            Assert.That(bMinX, Is.GreaterThan(2.2f), "Badak must stay confined behind the fire wall");
            Assert.AreNotEqual("Downed", tStateBefore, "Tupai must NOT collapse before player enters Room 2");
            Assert.AreNotEqual("Downed", bStateBefore, "Badak must NOT collapse before player enters Room 2");

            // Now enter Room 2 with Player1 -> wait 5.3s -> BOTH NPCs must collapse (Downed)!
            Vector3 p1Orig = p1.transform.position;
            Place(p1, new Vector3(-2.0f, 0.68f, 0.0f), Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.25f);
            Assert.IsTrue((bool)Prop(r2Ctrl, "Room2Entered"), "Entering Room 2 must arm the 5s collapse timer");
            Assert.IsFalse((bool)Prop(r2Ctrl, "CollapseTriggered"), "NPCs must not collapse instantaneously on entry");
            yield return Wait(5.15f);
            Assert.IsTrue((bool)Prop(r2Ctrl, "CollapseTriggered"), "5s after entering Room 2, collapse must trigger");
            string tStateAfter = Field(tAi, "currentState").ToString();
            string bStateAfter = Field(bAi, "currentState").ToString();
            CaptureCloseUp("Eval_Room2_Npcs_Collapsed_5s.png", new Vector3(4.3f, 0.8f, 0f), new Vector3(2.8f, 4.4f, -4.6f));
            report.AppendLine($"[Room2:NpcCollapse5s] After 5s in Room 2 -> Tupai={tStateAfter}, Badak={bStateAfter}");
            Assert.AreEqual("Downed", tStateAfter, "Tupai must be Downed (pingsan) 5s after player enters Room 2");
            Assert.AreEqual("Downed", bStateAfter, "Badak must be Downed (pingsan) 5s after player enters Room 2");
            Place(p1, p1Orig, Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.15f);
        }

        // 0c. Verify Room 2 Mixed Big+Small Fire Barrier blocks while lit and opens when extinguished
        {
            var f1 = GameObject.Find("Demo_BigFire_1");
            Assert.NotNull(f1, "Room 2 Demo_BigFire_1 must exist");
            var blocker = f1.transform.Find("FireBarrierCollider")?.GetComponent<Collider>();
            Assert.NotNull(blocker, "FireBarrierCollider must exist on Room 2 BigFire");
            Assert.IsTrue(blocker.enabled, "Fire barrier must block players while fire is lit");
            var fireComp = C(f1, "Fire");
            Call(fireComp, "TryExtinguish", 10f);
            yield return Wait(0.15f);
            Assert.IsFalse(blocker.enabled, "Fire barrier must automatically unlock once fire is extinguished");
            report.AppendLine("[Room2:BigFireBarrier] Locked while lit=True -> Unlocked after extinguish=True");
        }

        // 1. Room 1 Single Carry: Box_Small (2), Box_Medium (2), Demo_BigWoodenBox, Box_Big (2)
        foreach (string boxName in new[] { "Box_Small (2)", "Box_Medium (2)", "Demo_BigWoodenBox", "Box_Big (2)" })
        {
            var box = GameObject.Find(boxName);
            Assert.NotNull(box, boxName);
            Vector3 origPos = box.transform.position;
            Quaternion origRot = box.transform.rotation;
            var liftable = C(box, "HInteractions.Liftable");
            var provider = C(box, "TA.AdaptiveAnimation.GripPointProvider");
            var load = C(box, "TA.AdaptiveAnimation.CarryAnimationLoad");
            float kg = (float)Prop(load, "WeightKg");
            float speedPenalty = (float)Prop(liftable, "SpeedPenalty");
            float speedMult = 1f - speedPenalty;

            // Place in clean open spot in Room 1 far-left spawn lane
            Place(p1, new Vector3(-10.1f, 0.68f, -0.4f), Quaternion.identity);
            Place(box, new Vector3(-10.1f, origPos.y + 0.03f, 0.35f), Quaternion.identity);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", liftable);
            yield return Wait(1.2f);
            var errOn = MeasurePose(p1, provider, out float pitchOn, out float ikOn);
            var leanCtrl = p1.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectBodyLeanController"), true);
            float braceW = (float)Prop(leanCtrl, "HeavyLegBraceWeight");
            CaptureCloseUp($"Eval_{boxName.Replace(" ", "_")}_ON.png", p1.transform.position + Vector3.up * 0.52f, new Vector3(2.3f, 0.55f, 0.15f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            var errOff = MeasurePose(p1, provider, out float pitchOff, out float ikOff);
            CaptureCloseUp($"Eval_{boxName.Replace(" ", "_")}_OFF.png", p1.transform.position + Vector3.up * 0.52f, new Vector3(2.3f, 0.55f, 0.15f));

            report.AppendLine($"[CarryObject:{boxName} ({kg:0}kg, speed={speedMult:0.00}x, legBrace={braceW:0.00})] ON: {errOn}, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: {errOff}, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00} | deltaPitch={pitchOn - pitchOff:0.0}deg");
            Assert.That(ikOn, Is.GreaterThan(0.95f), boxName + " ON should reach full IK weight");
            Assert.That(ikOff, Is.LessThan(0.01f), boxName + " OFF should zero IK weight");
            if (boxName == "Box_Small (2)") Assert.That(speedMult, Is.GreaterThanOrEqualTo(0.93f), "Light object should use faster action speed");
            if (boxName == "Box_Medium (2)") Assert.That(speedMult, Is.GreaterThanOrEqualTo(0.76f), "Medium object should use faster action speed");
            if (kg >= 50f)
            {
                Assert.IsTrue(errOn.BothBelow(0.04f), $"{boxName} requires both hands below 4 cm: {errOn}");
                float expectedBrace = (bool)Field(leanCtrl, "enableStylizedLoadPose")
                    ? (float)Field(leanCtrl, "heavyLegBraceStrength") : 0f;
                Assert.That(braceW, Is.EqualTo(expectedBrace).Within(0.01f), boxName + " configured heavy leg brace");
                Assert.That(pitchOn - pitchOff, Is.GreaterThan(15f), boxName + " heavy backward lean should be clearly readable");
            }

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.15f);
            Place(box, origPos, origRot);
            yield return Wait(0.15f);
        }

        // 2. Cylinder Grip: Demo_FireExtinguisher
        {
            var apar = GameObject.Find("Demo_FireExtinguisher");
            Assert.NotNull(apar, "Demo_FireExtinguisher must exist");
            Vector3 origPos = apar.transform.position;
            Quaternion origRot = apar.transform.rotation;
            var liftable = C(apar, "HInteractions.Liftable");
            var provider = C(apar, "TA.AdaptiveAnimation.CylinderGripProvider");
            Assert.NotNull(provider);

            Place(p1, new Vector3(-9.8f, 0.68f, -0.4f), Quaternion.identity);
            Place(apar, new Vector3(-9.8f, 0.78f, 0.35f), Quaternion.Euler(-90f, 0f, 0f));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", liftable);
            yield return Wait(1.0f);
            var errOn = MeasurePose(p1, provider, out float pitchOn, out float ikOn);
            CaptureCloseUp("Eval_Cylinder_APAR_ON.png", p1.transform.position + Vector3.up * 0.55f, new Vector3(1.8f, 0.6f, 0.1f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.3f);
            var errOff = MeasurePose(p1, provider, out float pitchOff, out float ikOff);

            report.AppendLine($"[Cylinder:APAR (10kg)] ON: {errOn}, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: {errOff}, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00}");
            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.15f);
            Place(apar, origPos, origRot);
            yield return Wait(0.15f);
        }

        // 3. Cooperative Carry: Coop_HeavyCrate (2 Players)
        {
            var crate = GameObject.Find("Coop_HeavyCrate");
            Assert.NotNull(crate);
            var coop = C(crate, "TA.AdaptiveAnimation.CooperativeCarryObject");
            var provider = C(crate, "TA.AdaptiveAnimation.CooperativeGripProvider");
            var roleEnum = T("TA.AdaptiveAnimation.CarryRole");
            Vector3 backStance = (Vector3)Call(coop, "GetStance", Enum.Parse(roleEnum, "Back"), 0.68f);
            Vector3 frontStance = (Vector3)Call(coop, "GetStance", Enum.Parse(roleEnum, "Front"), 0.68f);

            Place(p1, backStance, Quaternion.identity);
            Place(p2, frontStance, Quaternion.Euler(0f, 180f, 0f));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", coop);
            Call(actor2, "PickUpObject", coop);
            yield return Wait(1.2f);
            var errOn1 = MeasurePose(p1, provider, out float pitchOn1, out float ikOn1);
            var errOn2 = MeasurePose(p2, provider, out float pitchOn2, out float ikOn2);
            CaptureCloseUp("Eval_Coop_Crate_ON.png", crate.transform.position + Vector3.up * 0.45f, new Vector3(2.4f, 1.5f, -2.0f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            var errOff1 = MeasurePose(p1, provider, out float pitchOff1, out float ikOff1);
            var errOff2 = MeasurePose(p2, provider, out float pitchOff2, out float ikOff2);
            CaptureCloseUp("Eval_Coop_Crate_OFF.png", crate.transform.position + Vector3.up * 0.45f, new Vector3(2.4f, 1.5f, -2.0f));

            report.AppendLine($"[CoopCarry:HeavyCrate (30kg/p)] P1 ON: {errOn1}, pitch={pitchOn1:0.0}deg, ikW={ikOn1:0.00} | OFF: {errOff1}, pitch={pitchOff1:0.0}deg, ikW={ikOff1:0.00}");
            report.AppendLine($"[CoopCarry:HeavyCrate (30kg/p)] P2 ON: {errOn2}, pitch={pitchOn2:0.0}deg, ikW={ikOn2:0.00} | OFF: {errOff2}, pitch={pitchOff2:0.0}deg, ikW={ikOff2:0.00}");

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.3f);
        }

        // 4. Carry Survivor: Demo_TupaiSurvivor (1P fast Gameloop shoulder carry + dynamic motion)
        {
            var tupai = GameObject.Find("Demo_TupaiSurvivor");
            Assert.NotNull(tupai);
            var liftable = C(tupai, "HInteractions.Liftable");
            var provider = C(tupai, "TA.AdaptiveAnimation.SurvivorGripProvider");
            var survAnim1 = C(p1, "TA.AdaptiveAnimation.SurvivorCarryAnimation");
            Assert.NotNull(survAnim1, "Player1 must have SurvivorCarryAnimation from Gameloop_Demo");

            Place(p1, tupai.transform.position + Vector3.back * 0.48f + Vector3.up * (0.68f - tupai.transform.position.y), Quaternion.identity);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            float t0 = Time.time;
            Call(actor1, "BeginPickup", liftable);
            yield return null;
            for (float until = Time.time + 4f; ((bool)Prop(actor1, "IsPickingUp") || Prop(actor1, "HeldObject") == null) && Time.time < until;) yield return null;
            float pickupDuration = Time.time - t0;
            yield return Wait(0.45f);

            bool shoulderPose = (bool)Prop(survAnim1, "UsesShoulderPose");
            var errOn = MeasurePose(p1, provider, out float pitchOn, out float ikOn);
            CaptureCloseUp("Eval_Survivor_Tupai_ON.png", p1.transform.position + Vector3.up * 0.55f, new Vector3(1.6f, 0.9f, -1.4f));

            report.AppendLine($"[Survivor1P:Tupai (12kg, shoulderPose={shoulderPose}, pickup={pickupDuration:0.00}s)] ON: {errOn}, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00}");
            Assert.NotNull(Prop(actor1, "HeldObject"), "Player1 should hold Tupai after BeginPickup");
            Assert.IsTrue(shoulderPose, "1P Tupai must use Gameloop_Demo shoulder carry animation");
            Assert.That(pickupDuration, Is.LessThan(1.8f), "Tupai pickup animation should be accelerated");

            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.35f);
            // Keep released Tupai clear of the Z=0 Door 2 corridor before testing Badak's straight walk-through
            Place(tupai, new Vector3(4.2f, 1.0f, -2.6f), Quaternion.identity);
            yield return Wait(0.1f);
        }

        // 5. Carry Survivor 2P: Demo_BadakSurvivor (Side-by-Side "Dipapah Berdua" + Room 3 SafeZone Delivery!)
        {
            var badak = GameObject.Find("Demo_BadakSurvivor");
            Assert.NotNull(badak);
            var coop = C(badak, "TA.AdaptiveAnimation.CooperativeCarryObject");
            var sbs = C(badak, "TA.AdaptiveAnimation.SideBySideSurvivorGrip");
            Assert.NotNull(sbs, "Demo_BadakSurvivor must have SideBySideSurvivorGrip");
            var survAnim1 = C(p1, "TA.AdaptiveAnimation.SurvivorCarryAnimation");
            var survAnim2 = C(p2, "TA.AdaptiveAnimation.SurvivorCarryAnimation");

            // Face Badak cleanly toward Room 3 (+X) before 2P pickup so formation walks straight through Door 2
            Place(badak, new Vector3(4.8f, 1.15f, 0.0f), Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.15f);
            // Approach Badak from left & right sides facing inward (like real gameplay),
            // then CooperativeCarryObject aligns both players side-by-side facing +X!
            Vector3 approachLeft = badak.transform.position - badak.transform.right * 0.65f;
            approachLeft.y = 0.68f;
            Vector3 approachRight = badak.transform.position + badak.transform.right * 0.65f;
            approachRight.y = 0.68f;
            Place(p1, approachLeft, Quaternion.LookRotation(badak.transform.right, Vector3.up));
            Place(p2, approachRight, Quaternion.LookRotation(-badak.transform.right, Vector3.up));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "BeginPickup", coop);
            Call(actor2, "BeginPickup", coop);
            yield return null;
            for (float until = Time.time + 4f; ((bool)Prop(actor1, "IsPickingUp") || (bool)Prop(actor2, "IsPickingUp") || Prop(actor1, "HeldObject") == null || Prop(actor2, "HeldObject") == null) && Time.time < until;) yield return null;
            yield return Wait(1.5f);

            float facingDiff = Quaternion.Angle(p1.transform.rotation, p2.transform.rotation);
            bool p1SideAnim = (bool)Prop(survAnim1, "UsesSideBySidePose");
            bool p2SideAnim = (bool)Prop(survAnim2, "UsesSideBySidePose");
            var errOn1 = MeasurePose(p1, sbs, out float pitchOn1, out float ikOn1);
            var errOn2 = MeasurePose(p2, sbs, out float pitchOn2, out float ikOn2);

            // Verify Bug 2 Fix: Badak head bone must NEVER spin across frames!
            Transform badakVisual = badak.transform.Find("Badak");
            Transform badakHead = FindBone(badakVisual ? badakVisual : badak.transform, "spine.006");
            Assert.NotNull(badakHead, "Badak spine.006 head bone must exist");
            Quaternion headStart = badakHead.rotation;
            float maxHeadDelta = 0f;
            for (int f = 0; f < 25; f++)
            {
                yield return null;
                maxHeadDelta = Mathf.Max(maxHeadDelta, Quaternion.Angle(headStart, badakHead.rotation));
            }
            Assert.That(maxHeadDelta, Is.LessThan(15f), "Badak head must remain stable and never spin uncontrollably");

            // Verify Bug 3 Fix: P2 (Right, Front) head tilt must be procedurally mirrored vs P1 (Left, Back)!
            Transform p1Head = FindBone(p1.transform.Find("CharacterAppearance"), "spine.006");
            Transform p2Head = FindBone(p2.transform.Find("CharacterAppearance"), "spine.006");
            float p1HeadRollX = p1.transform.InverseTransformDirection(p1Head.up).x;
            float p2HeadRollX = p2.transform.InverseTransformDirection(p2Head.up).x;
            float p1HeadYawX = p1.transform.InverseTransformDirection(p1Head.forward).x;
            float p2HeadYawX = p2.transform.InverseTransformDirection(p2Head.forward).x;

            // Capture Front-3/4 (looking straight at the trio like the reference image!) and Side-3/4
            Vector3 fwd = badak.transform.forward;
            Vector3 right = badak.transform.right;
            CaptureCloseUp("Eval_Badak_SideBySide_Front.png", badak.transform.position + Vector3.up * 0.25f, fwd * 2.4f + Vector3.up * 0.55f);
            CaptureCloseUp("Eval_Badak_SideBySide_Angle.png", badak.transform.position + Vector3.up * 0.25f, fwd * 2.0f + right * 1.4f + Vector3.up * 0.85f);

            report.AppendLine($"[Survivor2P:Badak SideBySide] facingDiff={facingDiff:0.0}deg, sideAnim=({p1SideAnim},{p2SideAnim}), maxHeadDrift={maxHeadDelta:0.0}deg | P1: {errOn1}, ikW={ikOn1:0.00}, headUpX={p1HeadRollX:0.000}, headFwdX={p1HeadYawX:0.000} | P2: {errOn2}, ikW={ikOn2:0.00}, headUpX={p2HeadRollX:0.000}, headFwdX={p2HeadYawX:0.000}");
            Assert.That(facingDiff, Is.LessThan(15f), "Both side-by-side rescuers must face the same forward direction");
            Assert.IsTrue(p1SideAnim && p2SideAnim, "Both rescuers must use CarrySurvivor base animation for side-by-side carry");
            Assert.That(ikOn1, Is.GreaterThan(0.9f), "Left rescuer IK must be active");
            Assert.That(ikOn2, Is.GreaterThan(0.9f), "Right rescuer IK must be active");
            Assert.That(p1HeadRollX * p2HeadRollX, Is.LessThan(0f), "Right-side rescuer head roll must mirror left-side rescuer");

            // Open BOTH leaves of Double Door 2 (Room 2 -> Room 3), then ACTUALLY WALK 2P Badak through Door 2 into SafeZone!
            var door2S = GameObject.Find("Door2_South");
            var door2N = GameObject.Find("Door2_North");
            Assert.NotNull(door2S, "Door2_South must exist");
            Assert.NotNull(door2N, "Door2_North must exist");
            var doorCtrl1 = C(p1, "HPlayer.DoorInteractionController");
            foreach (var dObj in new[] { door2S, door2N })
            {
                var di = C(dObj, "HGame.Objects.DoorInteractable");
                Call(di, "TryReserve", doorCtrl1, true);
                Call(di, "PerformReservedAction", doorCtrl1);
                Call(di, "Release", doorCtrl1);
            }
            yield return Wait(0.75f);

            // Center trio on Z=0 lane in Room 2 right (X=5.1), then drive MoveTogether(+X) straight through Double Door 2 (X=6.5) into SafeZone!
            Vector3 startLane = new Vector3(5.1f, badak.transform.position.y, 0.0f);
            Vector3 shift = startLane - badak.transform.position;
            Place(badak, startLane, Quaternion.Euler(0f, 90f, 0f));
            Place(p1, p1.transform.position + shift, Quaternion.Euler(0f, 90f, 0f));
            Place(p2, p2.transform.position + shift, Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.25f);

            bool capturedMidDoor = false;
            var safeZone = GameObject.Find("SafeZone");
            Assert.NotNull(safeZone, "Room 3 SafeZone must exist");
            for (float until = Time.time + 22.0f; badak.transform.position.x < 9.0f && Time.time < until;)
            {
                Call(coop, "MoveTogether", new Vector2(1f, 0f), new Vector2(1f, 0f));
                if (!capturedMidDoor && badak.transform.position.x >= 6.4f)
                {
                    CaptureCloseUp("Eval_Badak_Through_DoubleDoor2.png", badak.transform.position + Vector3.up * 0.4f, new Vector3(2.8f, 3.2f, -3.5f));
                    capturedMidDoor = true;
                }
                yield return null;
            }
            float walkedX = badak.transform.position.x;
            report.AppendLine($"[DoubleDoor2:BadakWalkThrough] Final Badak X={walkedX:0.00} (Door2 at X=6.50, SafeZone at X={safeZone.transform.position.x:0.00})");
            Assert.That(walkedX, Is.GreaterThan(8.20f), "2P side-by-side Badak must physically walk cleanly through open Double Door 2 into Room 3 SafeZone!");

            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.55f);

            var victimAi = C(badak, "VictimAI");
            bool isSafe = (bool)Field(victimAi, "isSafe");
            CaptureCloseUp("Eval_Room3_SafeZone_Rescued.png", safeZone.transform.position + Vector3.up * 0.5f, new Vector3(-3.5f, 3.2f, -4.0f));
            report.AppendLine($"[Room3:SafeZone Delivery] Badak isSafe={isSafe}, state={Field(victimAi, "currentState")}");
            Assert.IsTrue(isSafe, "Dropping survivor inside Room 3 SafeZone must mark survivor as safe/rescued");
        }

        // 6. Fire Hose Interaction: Front + Rear
        {
            var nozzle = GameObject.Find("HoseNozzle");
            var rear = GameObject.Find("Hose_RearGrip");
            Assert.NotNull(nozzle);
            Assert.NotNull(rear);
            var frontGrip = C(nozzle, "TA.AdaptiveAnimation.CooperativeHoseGrip");
            var rearGrip = C(rear, "TA.AdaptiveAnimation.CooperativeHoseGrip");
            var frontProvider = C(nozzle, "TA.AdaptiveAnimation.HoseGripProvider");

            Place(p1, new Vector3(nozzle.transform.position.x, 0.68f, nozzle.transform.position.z - 0.45f), Quaternion.identity);
            Place(p2, new Vector3(rear.transform.position.x, 0.68f, rear.transform.position.z - 0.45f), Quaternion.identity);
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", frontGrip);
            Call(actor2, "PickUpObject", rearGrip);
            yield return Wait(0.8f);
            Assert.AreSame(frontGrip, Prop(actor1, "HeldObject"));
            Assert.AreSame(rearGrip, Prop(actor2, "HeldObject"));
            var driverOn = MeasurePose(p1, frontProvider, out float pitchOn, out float ikOn);
            var on = CooperativeHoseTests.MeasureNozzleWrists(actor1);
            var errOn = new HandErrors(on.left, on.right);
            var side = (int)Prop(frontGrip, "PickupSide");
            var gaps = new System.Collections.Generic.List<float>();
            var surface = GameObject.Find("Demo Hose Surface").GetComponent<MeshFilter>();
            CooperativeHoseTests.CheckDemoContact(actor1, side, surface, gaps);
            Assert.That(gaps, Has.Count.EqualTo(4));
            Assert.That(gaps, Has.All.InRange(-.015f, .008f), "Nozzle palm and finger contact");
            var handle = GameObject.Find("Demo Nozzle Handle").transform;
            var offset = p1.transform.TransformDirection(new Vector3(side * 1.31f, .48f, .84f));
            CaptureCloseUp("Eval_FireHose_ON.png", handle.position, offset);

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            Assert.AreSame(frontGrip, Prop(actor1, "HeldObject"));
            Assert.AreSame(rearGrip, Prop(actor2, "HeldObject"));
            Assert.AreEqual(side, Prop(frontGrip, "PickupSide"));
            var driverOff = MeasurePose(p1, frontProvider, out float pitchOff, out float ikOff);
            var off = CooperativeHoseTests.MeasureNozzleWrists(actor1);
            var errOff = new HandErrors(off.left, off.right);
            CaptureCloseUp("Eval_FireHose_OFF.png", handle.position, offset);

            Assert.Greater(ikOn, .95f);
            Assert.AreEqual(0f, ikOff);
            Assert.IsTrue(errOn.BothBelow(.04f), $"Nozzle visible wrists: {errOn}");
            Assert.IsTrue(errOff.Valid, $"Nozzle control: {errOff}");
            report.AppendLine($"[FireHose:FrontNozzle] reference=visible FrontWrist, P1 side={side} ON: {errOn}, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: {errOff}, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00}");
            report.AppendLine($"[FireHose:DriverApproach] legacy visible-to-driver distances ON: {driverOn} | OFF: {driverOff}");
            // CheckDemoContact samples the pickup side first, then the opposite hand.
            int l = side < 0 ? 0 : 2, r = 2 - l;
            report.AppendLine($"[FireHose:HandleSurface] ON signed gaps, palm L={gaps[l]:F5}m R={gaps[r]:F5}m, fingers L={gaps[l+1]:F5}m R={gaps[r+1]:F5}m");

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.25f);
        }

        // 7. Object Interaction: Props_Lamp_Interactive (verify whether Procedural Layer changes pose)
        {
            var lamp = GameObject.Find("Props_Lamp_Interactive");
            Assert.NotNull(lamp);
            var lampComp = C(lamp, "HGame.Objects.LampInteractable");
            var doorCtrl = C(p1, "HPlayer.DoorInteractionController");
            var pt = (Transform)Call(lampComp, "GetInteractionPoint", 0);

            Place(p1, new Vector3(pt.position.x, 0.68f, pt.position.z), pt.rotation);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(doorCtrl, "TryInteract");
            yield return Wait(0.35f);
            MeasureBody(p1, out _, out float pitchOn, out float ikOn);
            for (float until = Time.time + 4f; (bool)Prop(doorCtrl, "IsInteractingWithObject") && Time.time < until;) yield return null;

            Call(toggle, "SetProceduralEnabled", false);
            Call(doorCtrl, "TryInteract");
            yield return Wait(0.35f);
            MeasureBody(p1, out _, out float pitchOff, out float ikOff);
            for (float until = Time.time + 4f; (bool)Prop(doorCtrl, "IsInteractingWithObject") && Time.time < until;) yield return null;

            report.AppendLine($"[ObjectInteraction:LampSwitch] handErr=N/A ON: spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00} | deltaPitch={pitchOn - pitchOff:0.0}deg");
            Call(toggle, "SetProceduralEnabled", true);
        }

        // Write full quantitative report to Temp/EvalShowcase/evaluation_metrics.txt
        Directory.CreateDirectory(OutputDir);
        File.WriteAllText(Path.Combine(OutputDir, "evaluation_metrics.txt"), report.ToString());
        Debug.Log(report.ToString());
    }
}
