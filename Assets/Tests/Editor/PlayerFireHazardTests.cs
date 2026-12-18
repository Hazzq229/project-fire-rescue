using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

/// <summary>
/// Automated EditMode/PlayMode verification suite for the standalone modular Player Fire Hazard system
/// (PlayerFireHazardHandler, PlayerDamageVisualFeedback, SpawnRespawnCountdownUI) across Player.prefab
/// and Player_Kucing.prefab.
/// </summary>
public class PlayerFireHazardTests
{
    private const string DemoScene = "Assets/Scenes/Gameloop_Demo.unity";
    private const string PlayerPrefabPath = "Assets/Prefabs/Player.prefab";
    private const string PlayerKucingPrefabPath = "Assets/Prefabs/Player_Kucing.prefab";
    private const string FirePrefabPath = "Assets/Prefabs/Fire.prefab";

    private const string HandlerTypeName = "DisasterSquad.PlayerHazard.PlayerFireHazardHandler";
    private const string VisualFeedbackTypeName = "DisasterSquad.PlayerHazard.PlayerDamageVisualFeedback";
    private const string CountdownUiTypeName = "DisasterSquad.PlayerHazard.SpawnRespawnCountdownUI";

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Vector3 TestPlatformCenter = new Vector3(120f, 30f, 120f);

    private List<Object> _spawnedTestObjects;

    private TObject Track<TObject>(TObject obj) where TObject : Object
    {
        if (obj != null)
        {
            if (_spawnedTestObjects == null) _spawnedTestObjects = new List<Object>();
            _spawnedTestObjects.Add(obj);
        }
        return obj;
    }

    private static Type T(string fullName)
    {
        Type found = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(fullName))
            .FirstOrDefault(t => t != null);
        Assert.IsNotNull(found, "Missing runtime type: " + fullName);
        return found;
    }

    private static Component C(GameObject go, string fullName)
    {
        Assert.IsNotNull(go, "GameObject is null when requesting " + fullName);
        return go.GetComponent(T(fullName));
    }

    private static object P(object target, string propName)
    {
        Assert.IsNotNull(target, "Target null when reading property " + propName);
        PropertyInfo prop = target.GetType().GetProperty(propName, Flags);
        Assert.IsNotNull(prop, "Missing property " + target.GetType().FullName + "." + propName);
        return prop.GetValue(target);
    }

    private static object F(object target, string fieldName)
    {
        Assert.IsNotNull(target, "Target null when reading field " + fieldName);
        FieldInfo field = FindField(target.GetType(), fieldName);
        Assert.IsNotNull(field, "Missing field " + target.GetType().FullName + "." + fieldName);
        return field.GetValue(target);
    }

    private static void SetField(object target, string fieldName, object value)
    {
        Assert.IsNotNull(target, "Target null when setting field " + fieldName);
        FieldInfo field = FindField(target.GetType(), fieldName);
        Assert.IsNotNull(field, "Missing field " + target.GetType().FullName + "." + fieldName);
        field.SetValue(target, value);
    }

    private static FieldInfo FindField(Type type, string name)
    {
        while (type != null)
        {
            FieldInfo f = type.GetField(name, Flags);
            if (f != null) return f;
            type = type.BaseType;
        }
        return null;
    }

    private static object Call(object target, string methodName, params object[] args)
    {
        Assert.IsNotNull(target, "Target null when calling " + methodName);
        MethodInfo method = target.GetType().GetMethods(Flags)
            .FirstOrDefault(m => m.Name == methodName &&
                                 m.GetParameters().Length == args.Length &&
                                 m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(ok => ok));
        Assert.IsNotNull(method, "Missing method " + target.GetType().FullName + "." + methodName);
        return method.Invoke(target, args);
    }

    private static IEnumerator Wait(float seconds)
    {
        float end = Time.time + seconds;
        while (Time.time < end) yield return null;
    }

    private static IEnumerator WaitFor(Func<bool> condition, float timeoutSeconds, string message)
    {
        float deadline = Time.realtimeSinceStartup + timeoutSeconds;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.IsTrue(condition(), message);
    }

    private GameObject CreateTestPlatform()
    {
        GameObject floor = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        floor.name = "FireHazardTestPlatform";
        floor.transform.position = TestPlatformCenter + Vector3.down * 0.25f;
        floor.transform.localScale = new Vector3(40f, 0.5f, 40f);
        Physics.SyncTransforms();
        return floor;
    }

    private static float GetStandingY(GameObject player)
    {
        CapsuleCollider capsule = player.GetComponent<CapsuleCollider>();
        float offset = player.transform.position.y - capsule.bounds.min.y;
        return TestPlatformCenter.y + offset + 0.02f;
    }

    private static void TeleportPlayer(GameObject player, Vector3 position, Quaternion rotation)
    {
        Rigidbody rb = player.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.position = position;
            rb.rotation = rotation;
            if (!rb.isKinematic)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }
        player.transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
    }

    private static void DisableSceneAmbientFires()
    {
        foreach (Behaviour spawner in Object.FindObjectsOfType(T("FireSpawner")))
        {
            spawner.enabled = false;
        }
        foreach (Behaviour fire in Object.FindObjectsOfType(T("Fire")))
        {
            fire.enabled = false;
            Collider col = fire.GetComponent<Collider>();
            if (col != null) col.enabled = false;
        }
    }

    private GameObject SpawnTriggerFirePrefab(Vector3 worldPos)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FirePrefabPath);
        Assert.IsNotNull(prefab, "Missing Fire.prefab at " + FirePrefabPath);
        GameObject instance = Track(Object.Instantiate(prefab, worldPos, Quaternion.identity));
        instance.name = "TestTriggerFire";
        Physics.SyncTransforms();
        return instance;
    }

    private GameObject SpawnSolidBarrierFire(Vector3 worldPos, Vector3 barrierSize)
    {
        GameObject root = Track(new GameObject("TestSolidBarrierFire"));
        root.transform.position = worldPos;

        // Root trigger collider kept tiny inside the solid barrier so contact comes strictly from the solid barrier.
        BoxCollider rootCol = root.AddComponent<BoxCollider>();
        rootCol.isTrigger = true;
        rootCol.size = new Vector3(0.2f, 0.2f, 0.2f);
        rootCol.center = new Vector3(0f, 0.9f, 0f);

        root.AddComponent(T("Fire"));

        GameObject barrier = new GameObject("FireBarrierCollider");
        barrier.transform.SetParent(root.transform, false);
        barrier.transform.localPosition = new Vector3(0f, barrierSize.y * 0.5f, 0f);
        BoxCollider solidCol = barrier.AddComponent<BoxCollider>();
        solidCol.isTrigger = false;
        solidCol.size = barrierSize;

        Component blocker = root.AddComponent(T("TA.AdaptiveAnimation.DemoFireBarrierBlocker"));
        SetField(blocker, "blockerCollider", solidCol);

        Physics.SyncTransforms();
        return root;
    }

    private GameObject SpawnSingleCarryBox(Vector3 worldPos)
    {
        GameObject box = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        box.name = "TestSingleCarryBox";
        box.transform.position = worldPos;
        box.transform.localScale = new Vector3(0.45f, 0.45f, 0.45f);
        Rigidbody rb = box.AddComponent<Rigidbody>();
        rb.mass = 5f;
        box.AddComponent(T("HInteractions.Liftable"));
        box.AddComponent(T("HInteractions.StableCarryAttachment"));
        Physics.SyncTransforms();
        return box;
    }

    private GameObject SpawnCooperativeCarryCrate(Vector3 worldPos)
    {
        GameObject crate = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        crate.name = "TestCoopCarryCrate";
        crate.transform.position = worldPos;
        crate.transform.localScale = new Vector3(1.1f, 0.65f, 0.7f);
        Rigidbody rb = crate.AddComponent<Rigidbody>();
        rb.mass = 40f;
        crate.AddComponent(T("TA.AdaptiveAnimation.CarryAnimationLoad"));
        crate.AddComponent(T("TA.AdaptiveAnimation.CooperativeCarryObject"));
        Physics.SyncTransforms();
        return crate;
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (_spawnedTestObjects != null)
        {
            for (int i = _spawnedTestObjects.Count - 1; i >= 0; i--)
            {
                if (_spawnedTestObjects[i] != null)
                {
                    Object.Destroy(_spawnedTestObjects[i]);
                }
            }
            _spawnedTestObjects.Clear();
        }

        if (Application.isPlaying)
        {
            yield return new ExitPlayMode();
        }

        Type sessionType = T("LocalCoopSession");
        sessionType.GetMethod("Reset", Flags)?.Invoke(null, null);
        EditorSceneManager.OpenScene(DemoScene);
    }

    [Test]
    public void PrefabsHaveFireHazardComponentsAndValidDefaults()
    {
        foreach (string path in new[] { PlayerPrefabPath, PlayerKucingPrefabPath })
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.IsNotNull(prefab, "Could not load prefab: " + path);

            Component handler = C(prefab, HandlerTypeName);
            Component visual = C(prefab, VisualFeedbackTypeName);
            Component countdown = C(prefab, CountdownUiTypeName);

            Assert.IsNotNull(handler, path + " must have PlayerFireHazardHandler");
            Assert.IsNotNull(visual, path + " must have PlayerDamageVisualFeedback");
            Assert.IsNotNull(countdown, path + " must have SpawnRespawnCountdownUI");

            Assert.AreEqual(4, (int)F(handler, "maxFireHits"), path + " default maxFireHits");
            Assert.AreEqual(600, (int)F(handler, "damageRecheckDelayMs"), path + " default damageRecheckDelayMs");
            Assert.That((float)F(handler, "healIntervalSeconds"), Is.EqualTo(4f).Within(0.001f), path + " default healIntervalSeconds");
            Assert.That((float)F(handler, "respawnDelaySeconds"), Is.EqualTo(3f).Within(0.001f), path + " default respawnDelaySeconds");
            Assert.That((float)F(handler, "minActiveFireIntensity"), Is.EqualTo(0.05f).Within(0.001f), path + " default minActiveFireIntensity");
            Assert.IsTrue((bool)F(handler, "detectTouchingBurningObjects"), path + " default detectTouchingBurningObjects");
            Assert.IsTrue((bool)F(handler, "detectBurningHeldObject"), path + " default detectBurningHeldObject");
            Assert.IsFalse((bool)F(handler, "detectBurningPendingPickup"), path + " default detectBurningPendingPickup");
            Assert.IsTrue((bool)F(handler, "damageOnIgnitedObjects"), path + " default damageOnIgnitedObjects");
            Assert.IsTrue((bool)F(handler, "damageOnBurningObjects"), path + " default damageOnBurningObjects");
            Assert.IsTrue((bool)F(handler, "propagateHeldBurningHitToCoopPartners"), path + " default propagateHeldBurningHitToCoopPartners");
        }

        GameObject kucing = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerKucingPrefabPath);
        Component slot = C(kucing, "TA.AdaptiveAnimation.CharacterModelSlot");
        GameObject generatedVisuals = (GameObject)F(slot, "generatedVisuals");
        Assert.IsNotNull(generatedVisuals, "Player_Kucing must resolve active CharacterModelSlot.generatedVisuals");
        Assert.AreEqual("CharacterAppearance", generatedVisuals.name);
        Assert.IsTrue(generatedVisuals.activeSelf, "Player_Kucing generatedVisuals must be active");
    }

    [UnityTest]
    public IEnumerator TriggerFireAndSolidBarrierFireDamagePlayer_ExtinguishedAndHandOnlyIgnored()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunTriggerAndSolidBarrierChecks();
    }

    private IEnumerator RunTriggerAndSolidBarrierChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        Assert.IsNotNull(p1, "Player1 must be spawned by GameplayPlayerSpawner");
        Component handler = C(p1, HandlerTypeName);
        SetField(handler, "damageRecheckDelayMs", 200);
        SetField(handler, "healIntervalSeconds", 10f);
        Call(handler, "ResetHazardState");

        float y = GetStandingY(p1);
        Vector3 safePos = new Vector3(TestPlatformCenter.x - 10f, y, TestPlatformCenter.z);
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.1f);

        // (a) Hand trigger inside Fire.prefab while body CapsuleCollider stays outside -> MUST NOT hit.
        // Fire.prefab BoxCollider spans roughly [-1.25, +1.15] in X/Z around its root.
        // Player body radius = 0.32 (+ 0.05 padding = 0.37). Hand trigger reaches ~+0.98 in +Z.
        Vector3 triggerFirePos = new Vector3(TestPlatformCenter.x, TestPlatformCenter.y, TestPlatformCenter.z + 2.0f);
        GameObject triggerFire = SpawnTriggerFirePrefab(triggerFirePos);
        BoxCollider fireBox = triggerFire.GetComponent<BoxCollider>();
        float fireMinZ = fireBox.bounds.min.z;

        // Place player facing +Z so Hand (+0.586..+0.98) overlaps fireMinZ while body max Z (z + 0.37) is safely 0.30m short.
        TeleportPlayer(p1, new Vector3(triggerFirePos.x, y, fireMinZ - 0.68f), Quaternion.identity);
        yield return Wait(0.2f);
        Assert.AreEqual(0, (int)P(handler, "CurrentFireHits"), "Hand trigger alone must never cause fire damage");

        // (b) Solid wall between player and trigger fire blocks damage when checkLineOfSight is true.
        GameObject wall = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        wall.name = "FireBlockingWall";
        wall.transform.position = new Vector3(triggerFirePos.x, TestPlatformCenter.y + 1f, fireMinZ + 0.35f);
        wall.transform.localScale = new Vector3(4f, 2.5f, 0.2f);
        Physics.SyncTransforms();

        // Body overlaps the outer edge of fire trigger box on the near side of the wall, separated from fire core by wall.
        TeleportPlayer(p1, new Vector3(triggerFirePos.x, y, fireMinZ - 0.1f), Quaternion.identity);
        yield return Wait(0.2f);
        Assert.AreEqual(0, (int)P(handler, "CurrentFireHits"), "Solid wall between body and fire core must block damage");
        Object.Destroy(wall);
        yield return null;
        Physics.SyncTransforms();

        // (c) Body touching active Trigger Fire -> Hit 1.
        TeleportPlayer(p1, new Vector3(triggerFirePos.x, y, fireMinZ + 0.1f), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 1, 1.5f, "Body overlapping active Trigger Fire must register Hit 1");

        // Move back to safe spot and let recheck cooldown expire.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.3f);
        Assert.AreEqual(1, (int)P(handler, "CurrentFireHits"), "Leaving fire must not deal burn DOT");

        // (d) Body touching solid FireBarrierCollider (isTrigger = false) on active Fire -> Hit 2.
        Vector3 barrierFirePos = new Vector3(TestPlatformCenter.x + 6f, TestPlatformCenter.y, TestPlatformCenter.z);
        GameObject barrierFire = SpawnSolidBarrierFire(barrierFirePos, new Vector3(1.0f, 1.9f, 1.6f));
        // Solid barrier spans X in [barrierFirePos.x - 0.5, barrierFirePos.x + 0.5].
        // Place body capsule flush against barrier edge (center at -0.5 - 0.32 - 0.02 = -0.84, within 0.05 padding).
        TeleportPlayer(p1, new Vector3(barrierFirePos.x - 0.84f, y, barrierFirePos.z), Quaternion.LookRotation(Vector3.right));
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.5f, "Body touching solid FireBarrierCollider must register Hit 2");

        // (e) Extinguish barrier fire -> intensity <= 0.05 / disabled -> must NOT deal Hit 3.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.3f);

        Component fireComp = C(barrierFire, "Fire");
        Call(fireComp, "TryExtinguish", 1.0f);
        yield return null;
        Assert.IsFalse(((Behaviour)fireComp).isActiveAndEnabled, "Extinguished fire must be disabled");

        TeleportPlayer(p1, new Vector3(barrierFirePos.x, y, barrierFirePos.z), Quaternion.identity);
        yield return Wait(0.35f);
        Assert.AreEqual(2, (int)P(handler, "CurrentFireHits"), "Extinguished fire must never injure player");
    }

    [UnityTest]
    public IEnumerator SinglePlayerForceDrop_AndMidPickupAbortClearsMovementLock()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunSinglePlayerForceDropChecks();
    }

    private IEnumerator RunSinglePlayerForceDropChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        Component handler = C(p1, HandlerTypeName);
        Component interaction = C(p1, "HPlayer.InteractionController");
        Component controller = C(p1, "ThirdPersonPlayerController");
        SetField(handler, "damageRecheckDelayMs", 250);
        SetField(handler, "healIntervalSeconds", 10f);
        Call(handler, "ResetHazardState");

        float y = GetStandingY(p1);
        Vector3 safePos = new Vector3(TestPlatformCenter.x - 8f, y, TestPlatformCenter.z);
        TeleportPlayer(p1, safePos, Quaternion.identity);

        // (a) Single-player StableCarryAttachment carry -> touch fire -> forced drop immediately.
        GameObject box = SpawnSingleCarryBox(safePos + Vector3.forward * 0.8f);
        Component liftable = C(box, "HInteractions.Liftable");
        Component attachment = C(box, "HInteractions.StableCarryAttachment");
        Call(interaction, "PickUpObject", liftable);
        yield return Wait(0.1f);
        Assert.AreSame(liftable, P(interaction, "HeldObject"), "Player must hold single-carry box before fire hit");
        Assert.IsTrue((bool)F(attachment, "activeCarry"), "StableCarryAttachment must be active while carrying");

        Vector3 firePos = new Vector3(TestPlatformCenter.x + 2f, TestPlatformCenter.y, TestPlatformCenter.z);
        SpawnTriggerFirePrefab(firePos);

        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 1, 1.5f, "Player must receive fire hit");

        Assert.IsNull(P(interaction, "HeldObject"), "Fire hit must immediately release single-player HeldObject");
        Assert.IsFalse((bool)F(attachment, "activeCarry"), "StableCarryAttachment must end carry cleanly");
        Assert.IsFalse(box.transform.IsChildOf(p1.transform), "Dropped box must no longer be parented under player");

        // Move away and wait for cooldown to expire.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.35f);

        // (b) Mid-pickup abort: begin pickup (IsPickingUp == true, _movementLocked == true) then hit fire immediately.
        box.transform.position = safePos + Vector3.forward * 0.7f;
        Rigidbody boxRb = box.GetComponent<Rigidbody>();
        boxRb.velocity = Vector3.zero;
        boxRb.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();

        Call(interaction, "BeginPickup", liftable);
        Assert.IsTrue((bool)P(interaction, "IsPickingUp"), "Player must enter IsPickingUp state");
        Assert.IsTrue((bool)F(controller, "_movementLocked"), "Movement must be locked during pickup animation");

        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.5f, "Mid-pickup player must still take fire hit");

        Assert.IsFalse((bool)P(interaction, "IsPickingUp"), "IsPickingUp must be cleared on fire hit");
        Assert.IsNull(P(interaction, "PendingPickupObject"), "PendingPickupObject must be cleared on fire hit");
        Assert.IsFalse((bool)F(controller, "_movementLocked"), "Movement lock must not stay stuck after mid-pickup fire hit");

        // Wait past full pickup animation duration to verify delayed Pickup_Grab never grabs the box afterward.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.9f);
        Assert.IsNull(P(interaction, "HeldObject"), "Aborted pickup must never complete later");
    }

    [UnityTest]
    public IEnumerator CooperativeCarryAndCooperativeHoseForceDropBothPlayers()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunCooperativeForceDropChecks();
    }

    private IEnumerator RunCooperativeForceDropChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        GameObject p2 = GameObject.Find("Player2");
        Assert.IsNotNull(p1);
        Assert.IsNotNull(p2);

        Component h1 = C(p1, HandlerTypeName);
        Component h2 = C(p2, HandlerTypeName);
        Component ic1 = C(p1, "HPlayer.InteractionController");
        Component ic2 = C(p2, "HPlayer.InteractionController");
        Component ctrl1 = C(p1, "ThirdPersonPlayerController");
        Component ctrl2 = C(p2, "ThirdPersonPlayerController");

        SetField(h1, "damageRecheckDelayMs", 300);
        SetField(h2, "damageRecheckDelayMs", 300);
        SetField(h1, "healIntervalSeconds", 10f);
        SetField(h2, "healIntervalSeconds", 10f);
        Call(h1, "ResetHazardState");
        Call(h2, "ResetHazardState");

        float y1 = GetStandingY(p1);
        float y2 = GetStandingY(p2);

        // (a) 2-Player CooperativeCarryObject -> P1 touches fire -> BOTH P1 and P2 immediately drop!
        Vector3 cratePos = new Vector3(TestPlatformCenter.x - 4f, TestPlatformCenter.y + 0.35f, TestPlatformCenter.z);
        GameObject crate = SpawnCooperativeCarryCrate(cratePos);
        Component coopCarry = C(crate, "TA.AdaptiveAnimation.CooperativeCarryObject");

        TeleportPlayer(p1, new Vector3(cratePos.x, y1, cratePos.z - 0.8f), Quaternion.identity);
        TeleportPlayer(p2, new Vector3(cratePos.x, y2, cratePos.z + 0.8f), Quaternion.LookRotation(Vector3.back));
        yield return Wait(0.1f);

        Call(ic1, "PickUpObject", coopCarry);
        Call(ic2, "PickUpObject", coopCarry);
        yield return Wait(0.15f);

        Assert.AreSame(coopCarry, P(ic1, "HeldObject"), "P1 must hold CooperativeCarryObject");
        Assert.AreSame(coopCarry, P(ic2, "HeldObject"), "P2 must hold CooperativeCarryObject");
        Assert.AreEqual(2, ((ICollection)P(coopCarry, "Holders")).Count, "Co-op object must have 2 holders");

        // Place active fire right on P1 only (P2 stays outside fire).
        GameObject coopFire = SpawnTriggerFirePrefab(new Vector3(p1.transform.position.x, TestPlatformCenter.y, p1.transform.position.z - 0.8f));
        yield return WaitFor(() => (int)P(h1, "CurrentFireHits") == 1, 1.5f, "P1 must register fire hit");

        Assert.IsNull(P(ic1, "HeldObject"), "Hit P1 must drop CooperativeCarryObject");
        Assert.IsNull(P(ic2, "HeldObject"), "Partner P2 must ALSO immediately drop CooperativeCarryObject");
        Assert.AreEqual(0, ((ICollection)P(coopCarry, "Holders")).Count, "CooperativeCarryObject must have 0 holders (OnAllDropped)");
        Assert.IsNull(P(ctrl1, "CooperativeCarry"), "P1 CooperativeCarry reference must be cleared");
        Assert.IsNull(P(ctrl2, "CooperativeCarry"), "P2 CooperativeCarry reference must be cleared");
        Assert.AreEqual(0, (int)P(h2, "CurrentFireHits"), "Unaffected partner P2 must not take damage");

        Object.Destroy(coopFire);
        yield return Wait(0.35f);

        // (b) 2-Player CooperativeFireHose (FrontGrip + RearGrip) -> P2 touches fire -> BOTH drop & water stops!
        GameObject nozzle = GameObject.Find("HoseNozzle");
        GameObject rearGripGo = GameObject.Find("Hose_RearGrip");
        Assert.IsNotNull(nozzle, "Gameloop_Demo must contain HoseNozzle");
        Assert.IsNotNull(rearGripGo, "Gameloop_Demo must contain Hose_RearGrip");

        Component hose = C(nozzle, "TA.AdaptiveAnimation.CooperativeFireHose");
        Component frontGrip = C(nozzle, "TA.AdaptiveAnimation.CooperativeHoseGrip");
        Component rearGrip = C(rearGripGo, "TA.AdaptiveAnimation.CooperativeHoseGrip");

        Vector3 frontPos = new Vector3(nozzle.transform.position.x, 0.39f, nozzle.transform.position.z - 0.45f);
        Vector3 rearPos = new Vector3(rearGripGo.transform.position.x, 0.39f, rearGripGo.transform.position.z - 0.42f);
        TeleportPlayer(p1, frontPos, Quaternion.identity);
        TeleportPlayer(p2, rearPos, Quaternion.identity);
        yield return Wait(0.15f);

        Call(ic1, "PickUpObject", frontGrip);
        Call(ic2, "PickUpObject", rearGrip);
        yield return Wait(0.2f);

        Assert.AreSame(frontGrip, P(ic1, "HeldObject"), "P1 must hold front hose grip");
        Assert.AreSame(rearGrip, P(ic2, "HeldObject"), "P2 must hold rear hose grip");
        Assert.IsTrue((bool)P(hose, "HasTeam"), "Hose must have active 2-player team");

        // Build pressure (StepPressure clamps dt to 0.1s per call) so hose is actively spraying before hit.
        for (int step = 0; step < 10; step++)
        {
            Call(hose, "StepPressure", true, 0.1f);
        }
        Assert.Greater((float)P(hose, "Pressure"), 0.1f, "Hose must have active spray pressure before hit");

        int p1HitsBeforeHoseFire = (int)P(h1, "CurrentFireHits");
        Vector3 awayFromP1 = p2.transform.position - p1.transform.position;
        awayFromP1.y = 0f;
        awayFromP1 = awayFromP1.sqrMagnitude > 0.01f ? awayFromP1.normalized : Vector3.back;

        // Spawn fire offset behind P2 so ONLY P2 touches the fire while P1 stays safely outside.
        SpawnTriggerFirePrefab(new Vector3(
            p2.transform.position.x + awayFromP1.x * 0.9f,
            p2.transform.position.y - 0.2f,
            p2.transform.position.z + awayFromP1.z * 0.9f));
        yield return WaitFor(() => (int)P(h2, "CurrentFireHits") == 1, 1.5f, "Rear hose player P2 must register fire hit");

        Assert.IsNull(P(ic1, "HeldObject"), "Front hose player P1 must ALSO drop hose immediately");
        Assert.IsNull(P(ic2, "HeldObject"), "Rear hose player P2 must drop hose immediately");
        Assert.AreEqual(p1HitsBeforeHoseFire, (int)P(h1, "CurrentFireHits"), "Unaffected front hose player P1 must not take damage");
        Assert.IsFalse((bool)P(hose, "HasTeam"), "Hose team must be released");
        Assert.That((float)P(hose, "Pressure"), Is.EqualTo(0f).Within(0.001f), "Hose spray pressure must reset to 0");
        Assert.IsNull(P(ctrl1, "CooperativeHose"), "P1 CooperativeHose must be cleared");
        Assert.IsNull(P(ctrl2, "CooperativeHose"), "P2 CooperativeHose must be cleared");
    }

    [UnityTest]
    public IEnumerator SingleHitRecheckDelayMsLoopsInsideFireAndStopsOutsideFire()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunRecheckDelayLoopChecks();
    }

    private IEnumerator RunRecheckDelayLoopChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        Component handler = C(p1, HandlerTypeName);
        SetField(handler, "maxFireHits", 4);
        SetField(handler, "damageRecheckDelayMs", 600);
        SetField(handler, "healIntervalSeconds", 10f);
        Call(handler, "ResetHazardState");

        float y = GetStandingY(p1);
        Vector3 safePos = new Vector3(TestPlatformCenter.x - 10f, y, TestPlatformCenter.z);
        Vector3 firePos = new Vector3(TestPlatformCenter.x, TestPlatformCenter.y, TestPlatformCenter.z);
        SpawnTriggerFirePrefab(firePos);

        // Enter fire -> Hit 1 immediately.
        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 1, 1.0f, "Immediate Hit 1 on fire entry");
        Assert.IsTrue((bool)P(handler, "IsInRecheckCooldown"), "Must enter RecheckCooldown right after Hit 1");

        // Rapidly exit & re-enter inside the 600ms cooldown window -> anti-spam must keep hits at 1.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.06f);
        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return Wait(0.08f);
        Assert.AreEqual(1, (int)P(handler, "CurrentFireHits"), "Re-entering fire during recheck delay must not spam hits");

        // Stay inside fire past 600ms -> automatic recheck triggers Hit 2.
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.5f, "Staying inside fire past delay must trigger Hit 2");

        // Exit fire before Hit 2's cooldown completes -> loop must stop (no Hit 3, no burn DOT).
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.85f);
        Assert.AreEqual(2, (int)P(handler, "CurrentFireHits"), "Exiting fire must stop damage loop without DOT");
        Assert.AreEqual("Recovering", P(handler, "State").ToString(), "Must transition to Recovering outside fire");
    }

    [UnityTest]
    public IEnumerator GradualRecoveryOutsideFireAndTimerResetOnNewHit()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunGradualRecoveryChecks();
    }

    private IEnumerator RunGradualRecoveryChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        Component handler = C(p1, HandlerTypeName);
        SetField(handler, "maxFireHits", 4);
        SetField(handler, "damageRecheckDelayMs", 150);
        SetField(handler, "healIntervalSeconds", 0.45f);
        Call(handler, "ResetHazardState");

        float y = GetStandingY(p1);
        Vector3 safePos = new Vector3(TestPlatformCenter.x - 10f, y, TestPlatformCenter.z);
        Vector3 firePos = new Vector3(TestPlatformCenter.x, TestPlatformCenter.y, TestPlatformCenter.z);
        SpawnTriggerFirePrefab(firePos);

        // Accumulate 2 hits then step outside fire.
        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.5f, "Must reach 2 fire hits");
        TeleportPlayer(p1, safePos, Quaternion.identity);

        // Wait cooldown (0.15s) + 1 heal interval (0.45s) -> drops from 2 to 1.
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 1, 1.2f, "Must recover -1 hit after healIntervalSeconds");

        // Wait half a heal interval (0.22s), then touch fire again -> hits go to 2 AND heal timer resets!
        yield return Wait(0.22f);
        TeleportPlayer(p1, new Vector3(firePos.x, y, firePos.z), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.0f, "Re-entering fire must add hit back to 2");
        TeleportPlayer(p1, safePos, Quaternion.identity);

        // Wait 0.15s cooldown + 0.25s (< 0.45s heal interval): must STILL be 2 because heal timer was reset!
        yield return Wait(0.35f);
        Assert.AreEqual(2, (int)P(handler, "CurrentFireHits"), "New fire hit must reset recovery timer");

        // Remain outside fire until both hits recover cleanly to 0 -> Normal state.
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 0, 2.0f, "Must gradually recover all hits back to 0");
        Assert.AreEqual("Normal", P(handler, "State").ToString(), "State must return to Normal at 0 hits");
    }

    [UnityTest]
    public IEnumerator FourthHitTriggersThreeSecondDeathCountdownAtSpawnAndRespawnsVulnerable()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunDeathCountdownAndRespawnChecks();
    }

    private IEnumerator RunDeathCountdownAndRespawnChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        GameObject p2 = GameObject.Find("Player2");
        Assert.IsNotNull(p1);
        Assert.IsNotNull(p2);

        Component h1 = C(p1, HandlerTypeName);
        Component h2 = C(p2, HandlerTypeName);
        Component vis1 = C(p1, VisualFeedbackTypeName);
        Component ui1 = C(p1, CountdownUiTypeName);
        Component ctrl1 = C(p1, "ThirdPersonPlayerController");
        Component ic1 = C(p1, "HPlayer.InteractionController");
        Component door1 = C(p1, "HPlayer.DoorInteractionController");
        Component pi1Before = C(p1, "UnityEngine.InputSystem.PlayerInput");
        Rigidbody rb1Before = p1.GetComponent<Rigidbody>();
        CapsuleCollider cap1 = p1.GetComponent<CapsuleCollider>();

        // Verify GameplayPlayerSpawner spawn position was captured cleanly (distinct for P1 vs P2).
        Vector3 spawnerCapturedP1 = (Vector3)P(h1, "InitialSpawnPosition");
        Vector3 spawnerCapturedP2 = (Vector3)P(h2, "InitialSpawnPosition");
        Assert.Greater(Vector3.Distance(spawnerCapturedP1, spawnerCapturedP2), 0.25f,
            "P1 and P2 must independently capture their own GameplayPlayerSpawner spawn points");

        // Configure test spawn points on isolated test platform to verify exact teleport + countdown position.
        float y1 = GetStandingY(p1);
        float y2 = GetStandingY(p2);
        Vector3 p1Spawn = new Vector3(TestPlatformCenter.x - 8f, y1, TestPlatformCenter.z);
        Quaternion p1SpawnRot = Quaternion.Euler(0f, 45f, 0f);
        Vector3 p2Pos = new Vector3(TestPlatformCenter.x - 8f, y2, TestPlatformCenter.z + 4f);

        TeleportPlayer(p1, p1Spawn, p1SpawnRot);
        TeleportPlayer(p2, p2Pos, Quaternion.identity);
        Call(h1, "SetSpawnPoint", p1Spawn, p1SpawnRot);
        Call(h2, "SetSpawnPoint", p2Pos, Quaternion.identity);

        // Keep real 3-second respawn delay; shorten only recheck delay so 4 hits happen quickly.
        SetField(h1, "maxFireHits", 4);
        SetField(h1, "damageRecheckDelayMs", 80);
        SetField(h1, "respawnDelaySeconds", 3f);
        float heightOffset = (float)F(h1, "countdownHeightOffset");

        // Subscribe to countdown & lifecycle events.
        var observedCountdown = new List<int>();
        bool diedFired = false;
        bool respawnedFired = false;
        EventInfo countdownEvent = h1.GetType().GetEvent("OnRespawnCountdownChanged");
        EventInfo diedEvent = h1.GetType().GetEvent("OnPlayerDied");
        EventInfo respawnedEvent = h1.GetType().GetEvent("OnPlayerRespawned");
        countdownEvent.AddEventHandler(h1, (Action<int>)(s => observedCountdown.Add(s)));
        diedEvent.AddEventHandler(h1, (Action)(() => diedFired = true));
        respawnedEvent.AddEventHandler(h1, (Action)(() => respawnedFired = true));

        // Force outline highlight visible on P1 before death to verify outline is hidden during death.
        Component outline1 = p1.GetComponent(T("DisasterSquad.WallOcclusion.CharacterOutlineHighlight"));
        if (outline1 != null) Call(outline1, "SetOccluded", true);

        // Move P1 into fire far away from spawn point and wait for 4th lethal hit.
        Vector3 deathFirePos = new Vector3(TestPlatformCenter.x + 6f, TestPlatformCenter.y, TestPlatformCenter.z);
        SpawnTriggerFirePrefab(deathFirePos);
        TeleportPlayer(p1, new Vector3(deathFirePos.x, y1, deathFirePos.z), Quaternion.identity);

        yield return WaitFor(() => (bool)P(h1, "IsDead"), 2.0f, "4th hit must put P1 into Dead/Respawning state");

        Assert.IsTrue(diedFired, "OnPlayerDied event must fire on 4th hit");
        Assert.AreEqual(4, (int)P(h1, "CurrentFireHits"));
        Assert.IsFalse(((Behaviour)ctrl1).enabled, "ThirdPersonPlayerController must be disabled while dead");
        Assert.IsFalse(((Behaviour)ic1).enabled, "InteractionController must be disabled while dead");
        Assert.IsFalse(((Behaviour)door1).enabled, "DoorInteractionController must be disabled while dead");
        Assert.IsFalse(cap1.enabled, "Body CapsuleCollider must be disabled while dead");
        Assert.IsFalse((bool)P(vis1, "AreVisualsVisible"), "Active character visuals must be hidden while dead");

        // Verify active character renderers and (Outline) renderers are disabled while original IDLE renderers remain disabled.
        var cachedRenderers = ((IEnumerable)P(vis1, "CachedCharacterRenderers")).Cast<Renderer>().ToArray();
        Assert.IsNotEmpty(cachedRenderers, "Character renderers cache must not be empty");
        Assert.IsTrue(cachedRenderers.All(r => !r.enabled), "All active character renderers must be disabled while dead");

        Renderer[] outlineRenderers = p1.GetComponentsInChildren<Renderer>(true)
            .Where(r => r.gameObject.name.EndsWith("(Outline)", StringComparison.Ordinal)).ToArray();
        Assert.IsTrue(outlineRenderers.All(r => !r.enabled), "Outline renderers must be disabled while dead");

        Component slot1 = C(p1, "TA.AdaptiveAnimation.CharacterModelSlot");
        Renderer[] originalRenderers = (Renderer[])F(slot1, "originalRenderers");
        Assert.IsTrue(originalRenderers.All(r => !r.enabled), "IDLE originalRenderers must stay disabled");

        // Verify P2 remains completely active and unaffected.
        Assert.IsFalse((bool)P(h2, "IsDead"), "P2 must remain alive and independent when P1 dies");
        Assert.AreEqual(0, (int)P(h2, "CurrentFireHits"), "P2 hit count must remain 0");
        Assert.IsTrue(((Behaviour)C(p2, "ThirdPersonPlayerController")).enabled, "P2 controller must stay enabled");

        // Verify world-space countdown UI at P1's initial spawn point on Layer 17 ("WorldSpace UI").
        Assert.IsTrue((bool)P(ui1, "IsVisible"), "Countdown UI must be visible during 3s respawn delay");
        GameObject uiObj = (GameObject)P(ui1, "ActiveInstance");
        Assert.IsNotNull(uiObj, "Countdown UI instance must exist");
        Assert.AreEqual(17, uiObj.layer, "Countdown UI must use Layer 17 (WorldSpace UI)");
        Vector3 expectedCountdownPos = p1Spawn + Vector3.up * heightOffset;
        Assert.That(Vector3.Distance(uiObj.transform.position, expectedCountdownPos), Is.LessThan(0.05f),
            "Countdown UI must appear at the player's initial spawn point");
        Assert.AreEqual(3, (int)P(ui1, "DisplayedSeconds"), "Countdown must start at 3");

        // Wait for countdown to tick through 2 -> 1 -> Respawn.
        yield return WaitFor(() => (int)P(ui1, "DisplayedSeconds") == 2, 2.0f, "Countdown must tick to 2");
        yield return WaitFor(() => (int)P(ui1, "DisplayedSeconds") == 1, 2.0f, "Countdown must tick to 1");
        yield return WaitFor(() => !(bool)P(h1, "IsDead"), 2.0f, "P1 must respawn after 3 seconds");

        Assert.IsTrue(respawnedFired, "OnPlayerRespawned event must fire");
        CollectionAssert.IsSubsetOf(new[] { 3, 2, 1, 0 }, observedCountdown, "Countdown sequence must emit 3, 2, 1, 0");
        Assert.IsFalse((bool)P(ui1, "IsVisible"), "Countdown UI must hide after respawn");

        // Verify exact spawn position/rotation, intact components (no Destroy/Instantiate), and visual restoration.
        Assert.AreSame(pi1Before, C(p1, "UnityEngine.InputSystem.PlayerInput"), "PlayerInput must never be destroyed/recreated");
        Assert.AreSame(rb1Before, p1.GetComponent<Rigidbody>(), "Rigidbody must remain identical");
        Assert.That(Vector3.Distance(p1.transform.position, p1Spawn), Is.LessThan(0.05f), "P1 must teleport to initial spawn point");
        Assert.That(p1.transform.position.y, Is.EqualTo(p1Spawn.y).Within(0.02f), "P1 Y height must match initial spawn Y");
        Assert.AreEqual(0, (int)P(h1, "CurrentFireHits"), "Fire hits must reset to 0 on respawn");
        Assert.IsTrue(((Behaviour)ctrl1).enabled, "ThirdPersonPlayerController must re-enable on respawn");
        Assert.IsTrue(((Behaviour)ic1).enabled, "InteractionController must re-enable on respawn");
        Assert.IsTrue(((Behaviour)door1).enabled, "DoorInteractionController must re-enable on respawn");
        Assert.IsTrue(cap1.enabled, "Body CapsuleCollider must re-enable on respawn");
        Assert.IsTrue(cachedRenderers.All(r => r.enabled), "Active character renderers must restore on respawn");
        Assert.IsTrue(originalRenderers.All(r => !r.enabled), "IDLE originalRenderers must NEVER be re-enabled on respawn");

        // Verify NO post-respawn invulnerability: fire placed at spawn immediately inflicts Hit 1.
        SpawnTriggerFirePrefab(new Vector3(p1Spawn.x, TestPlatformCenter.y, p1Spawn.z));
        yield return WaitFor(() => (int)P(h1, "CurrentFireHits") == 1, 0.35f,
            "Respawned player must have NO invulnerability and immediately take Hit 1 from fire");
    }

    [UnityTest]
    public IEnumerator VisualFlashAndHopTiltRestoreExactLocalTransformWithoutMovingRigidbodyY()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunVisualFlashAndHopTiltChecks();
    }

    private IEnumerator RunVisualFlashAndHopTiltChecks()
    {
        yield return Wait(0.4f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        foreach (string playerName in new[] { "Player1", "Player2" })
        {
            GameObject player = GameObject.Find(playerName);
            Assert.IsNotNull(player, "Missing " + playerName);

            Component vis = C(player, VisualFeedbackTypeName);
            SetField(vis, "hitFlashDuration", 0.22f);
            SetField(vis, "hitMotionDuration", 0.22f);
            SetField(vis, "hopHeight", 0.18f);
            SetField(vis, "hitRollDegrees", 14f);

            float y = GetStandingY(player);
            TeleportPlayer(player, new Vector3(TestPlatformCenter.x, y, TestPlatformCenter.z), Quaternion.identity);
            yield return Wait(0.35f);

            Rigidbody rb = player.GetComponent<Rigidbody>();
            Transform visualRoot = (Transform)P(vis, "VisualRoot");
            Assert.IsNotNull(visualRoot, playerName + " must resolve VisualRoot");

            var renderers = ((IEnumerable)P(vis, "CachedCharacterRenderers")).Cast<Renderer>().ToArray();
            Assert.IsNotEmpty(renderers, playerName + " must cache active character renderers");
            Material[][] originalSharedMats = renderers.Select(r => r.sharedMaterials.ToArray()).ToArray();

            float initialRbY = rb.position.y;
            Vector3 initialLocalPos = visualRoot.localPosition;
            Quaternion initialLocalRot = visualRoot.localRotation;

            // Trigger 3 rapid/repeated hits (including overlapping mid-hop) to stress zero-drift restoration.
            float peakHopDelta = 0f;
            float peakTiltAngle = 0f;
            bool observedFlash = false;

            for (int hit = 0; hit < 3; hit++)
            {
                Call(vis, "PlayHitFeedback");
                float sampleEnd = Time.time + (hit < 2 ? 0.10f : 0.14f);
                while (Time.time < sampleEnd)
                {
                    yield return null;
                    if ((bool)P(vis, "IsFlashing")) observedFlash = true;
                    peakHopDelta = Mathf.Max(peakHopDelta, visualRoot.localPosition.y - initialLocalPos.y);
                    peakTiltAngle = Mathf.Max(peakTiltAngle, Quaternion.Angle(initialLocalRot, visualRoot.localRotation));
                    Assert.That(rb.position.y, Is.EqualTo(initialRbY).Within(0.001f),
                        playerName + " hit hop must NEVER move Rigidbody.position.y");
                }
            }

            Assert.IsTrue(observedFlash, playerName + " must activate red flash");
            Assert.Greater(peakHopDelta, 0.05f, playerName + " must visibly hop CharacterAppearance upward");
            Assert.Greater(peakTiltAngle, 3f, playerName + " must visibly tilt CharacterAppearance");

            // Wait for flash and hop/tilt animation to complete cleanly.
            yield return WaitFor(() => !(bool)P(vis, "IsFlashing") && !(bool)P(vis, "IsAnimatingHitMotion"),
                1.5f, playerName + " flash and motion must finish");
            yield return Wait(0.1f);

            Assert.That(rb.position.y, Is.EqualTo(initialRbY).Within(0.001f), playerName + " Rigidbody.y must stay unchanged");
            Assert.That(Vector3.Distance(visualRoot.localPosition, initialLocalPos), Is.LessThan(0.005f),
                playerName + " CharacterAppearance.localPosition must return without drift");
            Assert.That(Quaternion.Angle(initialLocalRot, visualRoot.localRotation), Is.LessThan(0.1f),
                playerName + " CharacterAppearance.localRotation must return without drift");

            // Verify zero material leaks (sharedMaterials identical references, PropertyBlocks cleared).
            var checkMpb = new MaterialPropertyBlock();
            for (int i = 0; i < renderers.Length; i++)
            {
                CollectionAssert.AreEqual(originalSharedMats[i], renderers[i].sharedMaterials,
                    playerName + " must not instantiate or leak materials on " + renderers[i].name);
                for (int s = 0; s < originalSharedMats[i].Length; s++)
                {
                    renderers[i].GetPropertyBlock(checkMpb, s);
                    Assert.IsTrue(checkMpb.isEmpty,
                        playerName + " MaterialPropertyBlock must be cleared after flash on " + renderers[i].name);
                }
            }
        }
    }

    private static void SetCombustState(Component combust, string stateName)
    {
        Type stateType = T("CombustObject+ObjectState");
        SetField(combust, "state", Enum.Parse(stateType, stateName));
    }

    [UnityTest]
    public IEnumerator TouchingBurningCombustObjectDamagesPlayer_NormalExtinguishedAndHandOnlyIgnored()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunTouchingBurningObjectChecks();
    }

    private IEnumerator RunTouchingBurningObjectChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        Assert.IsNotNull(p1);
        Component handler = C(p1, HandlerTypeName);
        SetField(handler, "damageRecheckDelayMs", 200);
        SetField(handler, "healIntervalSeconds", 10f);
        Call(handler, "ResetHazardState");

        float y = GetStandingY(p1);
        Vector3 safePos = new Vector3(TestPlatformCenter.x - 10f, y, TestPlatformCenter.z);
        TeleportPlayer(p1, safePos, Quaternion.identity);

        // Create a solid CombustObject crate (no Fire.cs attached — simulates VFX-only burning props in scene).
        GameObject prop = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        prop.name = "TestCombustProp";
        prop.transform.position = new Vector3(TestPlatformCenter.x, TestPlatformCenter.y + 0.5f, TestPlatformCenter.z + 2.0f);
        prop.transform.localScale = new Vector3(1.0f, 1.0f, 1.0f);
        Component combust = prop.AddComponent(T("CombustObject"));
        SetField(combust, "firePrefab", null);
        Physics.SyncTransforms();

        float propMinZ = prop.GetComponent<BoxCollider>().bounds.min.z;

        // (a) Normal state -> touching with body causes 0 hits.
        TeleportPlayer(p1, new Vector3(prop.transform.position.x, y, propMinZ - 0.34f), Quaternion.identity);
        yield return Wait(0.2f);
        Assert.AreEqual(0, (int)P(handler, "CurrentFireHits"), "Normal CombustObject must not injure player");

        // (b) Ignited state -> Hand trigger only (body outside) causes 0 hits.
        SetCombustState(combust, "Ignited");
        TeleportPlayer(p1, new Vector3(prop.transform.position.x, y, propMinZ - 0.68f), Quaternion.identity);
        yield return Wait(0.2f);
        Assert.AreEqual(0, (int)P(handler, "CurrentFireHits"), "Hand trigger touching Ignited prop must not injure player");

        // (c) Ignited state -> body flush against burning prop causes Hit 1.
        TeleportPlayer(p1, new Vector3(prop.transform.position.x, y, propMinZ - 0.34f), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 1, 1.5f, "Body touching Ignited CombustObject must deal Hit 1");

        // Move away & let recheck delay expire.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.3f);

        // (d) Burning state -> body touching prop causes Hit 2.
        SetCombustState(combust, "Burning");
        TeleportPlayer(p1, new Vector3(prop.transform.position.x, y, propMinZ - 0.34f), Quaternion.identity);
        yield return WaitFor(() => (int)P(handler, "CurrentFireHits") == 2, 1.5f, "Body touching Burning CombustObject must deal Hit 2");

        // Move away & let recheck delay expire.
        TeleportPlayer(p1, safePos, Quaternion.identity);
        yield return Wait(0.3f);

        // (e) Extinguised state -> body touching prop causes NO new hit.
        SetCombustState(combust, "Extinguised");
        TeleportPlayer(p1, new Vector3(prop.transform.position.x, y, propMinZ - 0.34f), Quaternion.identity);
        yield return Wait(0.3f);
        Assert.AreEqual(2, (int)P(handler, "CurrentFireHits"), "Extinguised CombustObject must never injure player");
    }

    [UnityTest]
    public IEnumerator HoldingBurningObjectSingleAndCoop_DamagesAndDropsBothPlayers()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return RunHoldingBurningObjectChecks();
    }

    private IEnumerator RunHoldingBurningObjectChecks()
    {
        yield return Wait(0.35f);

        DisableSceneAmbientFires();
        CreateTestPlatform();

        GameObject p1 = GameObject.Find("Player1");
        GameObject p2 = GameObject.Find("Player2");
        Assert.IsNotNull(p1);
        Assert.IsNotNull(p2);

        Component h1 = C(p1, HandlerTypeName);
        Component h2 = C(p2, HandlerTypeName);
        Component vis1 = C(p1, VisualFeedbackTypeName);
        Component vis2 = C(p2, VisualFeedbackTypeName);
        Component ic1 = C(p1, "HPlayer.InteractionController");
        Component ic2 = C(p2, "HPlayer.InteractionController");

        SetField(h1, "damageRecheckDelayMs", 250);
        SetField(h2, "damageRecheckDelayMs", 250);
        SetField(h1, "healIntervalSeconds", 10f);
        SetField(h2, "healIntervalSeconds", 10f);
        Call(h1, "ResetHazardState");
        Call(h2, "ResetHazardState");

        float y1 = GetStandingY(p1);
        float y2 = GetStandingY(p2);
        Vector3 p1Safe = new Vector3(TestPlatformCenter.x - 8f, y1, TestPlatformCenter.z);
        Vector3 p2Safe = new Vector3(TestPlatformCenter.x - 8f, y2, TestPlatformCenter.z + 5f);
        TeleportPlayer(p1, p1Safe, Quaternion.identity);
        TeleportPlayer(p2, p2Safe, Quaternion.identity);

        // (a) Single-player picks up an ALREADY Ignited object -> immediately hit + flash + forced drop!
        GameObject burningBox = SpawnSingleCarryBox(p1Safe + Vector3.forward * 0.9f);
        Component boxCombust = burningBox.AddComponent(T("CombustObject"));
        SetField(boxCombust, "firePrefab", null);
        SetCombustState(boxCombust, "Ignited");
        Component boxLiftable = C(burningBox, "HInteractions.Liftable");
        Component boxAttachment = C(burningBox, "HInteractions.StableCarryAttachment");

        Call(ic1, "PickUpObject", boxLiftable);
        yield return WaitFor(() => (int)P(h1, "CurrentFireHits") == 1, 1.5f,
            "Picking up an already-Ignited single-carry object must immediately deal Hit 1");
        Assert.IsNull(P(ic1, "HeldObject"), "Player must immediately drop the burning object");
        Assert.IsFalse((bool)F(boxAttachment, "activeCarry"), "StableCarryAttachment must end cleanly on burning drop");
        Assert.IsTrue((bool)P(vis1, "IsFlashing"), "Red hit flash must trigger when holding burning object");

        // Remove Part (a) burning box and wait for recheck cooldown to expire.
        Object.Destroy(burningBox);
        TeleportPlayer(p1, p1Safe - Vector3.right * 4f, Quaternion.identity);
        yield return Wait(0.35f);

        // (b) Single-player holds a Normal object safely -> object ignites mid-carry -> immediate Hit 2 + drop!
        GameObject normalBox = SpawnSingleCarryBox(p1.transform.position + Vector3.forward * 0.9f);
        Component normalCombust = normalBox.AddComponent(T("CombustObject"));
        SetField(normalCombust, "firePrefab", null);
        SetField(normalCombust, "ignitionPoint", 1f);
        Component normalLiftable = C(normalBox, "HInteractions.Liftable");

        Call(ic1, "PickUpObject", normalLiftable);
        yield return Wait(0.2f);
        Assert.AreSame(normalLiftable, P(ic1, "HeldObject"), "Player should hold Normal CombustObject safely");
        Assert.AreEqual(1, (int)P(h1, "CurrentFireHits"), "Holding Normal CombustObject must not deal damage");

        // Ignite while held via CombustObject.ApplyHeat().
        Call(normalCombust, "ApplyHeat", 1000f);
        yield return WaitFor(() => (int)P(h1, "CurrentFireHits") == 2, 1.5f,
            "Held object igniting mid-carry must immediately deal Hit 2");
        Assert.IsNull(P(ic1, "HeldObject"), "Mid-carry ignition must force-drop the held object");

        // Remove Part (b) burning box and wait for P1 cooldown to expire before testing 2-player co-op burning carry.
        Object.Destroy(normalBox);
        TeleportPlayer(p1, p1Safe, Quaternion.identity);
        yield return Wait(0.35f);
        Assert.AreEqual(2, (int)P(h1, "CurrentFireHits"), "P1 must enter Part (c) cleanly at 2 hits");

        // (c) 2-Player CooperativeCarryObject with CombustObject -> catches fire -> BOTH P1 & P2 take hit AND BOTH drop!
        Vector3 cratePos = new Vector3(TestPlatformCenter.x + 2f, TestPlatformCenter.y + 0.35f, TestPlatformCenter.z);
        GameObject coopCrate = SpawnCooperativeCarryCrate(cratePos);
        Component coopCombust = coopCrate.AddComponent(T("CombustObject"));
        SetField(coopCombust, "firePrefab", null);
        SetField(coopCombust, "ignitionPoint", 1f);
        Component coopCarry = C(coopCrate, "TA.AdaptiveAnimation.CooperativeCarryObject");

        TeleportPlayer(p1, new Vector3(cratePos.x, y1, cratePos.z - 0.8f), Quaternion.identity);
        TeleportPlayer(p2, new Vector3(cratePos.x, y2, cratePos.z + 0.8f), Quaternion.LookRotation(Vector3.back));
        yield return Wait(0.1f);

        Call(ic1, "PickUpObject", coopCarry);
        Call(ic2, "PickUpObject", coopCarry);
        yield return Wait(0.2f);

        Assert.AreSame(coopCarry, P(ic1, "HeldObject"), "P1 must hold Normal co-op crate safely");
        Assert.AreSame(coopCarry, P(ic2, "HeldObject"), "P2 must hold Normal co-op crate safely");
        int p1HitsBefore = (int)P(h1, "CurrentFireHits");
        int p2HitsBefore = (int)P(h2, "CurrentFireHits");

        // Ignite co-op crate while both players carry it.
        SetCombustState(coopCombust, "Ignited");
        yield return WaitFor(() => (int)P(h1, "CurrentFireHits") == p1HitsBefore + 1 &&
                                   (int)P(h2, "CurrentFireHits") == p2HitsBefore + 1,
            1.5f, "Igniting a 2-player co-op object must injure BOTH P1 and P2");

        Assert.IsNull(P(ic1, "HeldObject"), "P1 must drop the burning co-op crate");
        Assert.IsNull(P(ic2, "HeldObject"), "P2 must drop the burning co-op crate");
        Assert.AreEqual(0, ((ICollection)P(coopCarry, "Holders")).Count, "Burning co-op crate must have 0 holders");
        Assert.IsTrue((bool)P(vis1, "IsFlashing"), "P1 must play red hit flash");
        Assert.IsTrue((bool)P(vis2, "IsFlashing"), "P2 must play red hit flash");
    }
}
