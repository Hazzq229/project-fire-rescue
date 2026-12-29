using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

// Use the saved menu and real Input System/UI events. These checks deliberately
// do not bypass missing selection by invoking the Play button's callback.
public class GameplayFlowAuditTests
{
    const string MenuScene = "Assets/Scenes/MainMenu.unity";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(name)).First(t => t != null);
    static object P(object value, string name) => value.GetType().GetProperty(name).GetValue(value);
    static object F(object value, string name) => value.GetType().GetField(name, Flags).GetValue(value);
    static object Call(object value, string name, params object[] args) => value.GetType().GetMethods(Flags)
        .First(m => m.Name == name && m.GetParameters().Length == args.Length &&
            m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(v => v))
        .Invoke(value, args);
    static object SessionCall(string name, params object[] args) => T("LocalCoopSession")
        .GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, args);
    static Component Menu() => (Component)Object.FindObjectOfType(T("MainMenuUIManager"));
    static GameObject Panel(Component menu, string name) => (GameObject)F(menu, name);
    static GameObject Selected()
    {
        var system = T("UnityEngine.EventSystems.EventSystem").GetProperty("current").GetValue(null);
        Assert.IsNotNull(system, "The saved menu needs an EventSystem");
        return (GameObject)P(system, "currentSelectedGameObject");
    }
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests)
        .GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic)
        .Invoke(null, new object[] { keys });
    static void ReleaseKeyboard() => typeof(CooperativeHoseTests)
        .GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    static IEnumerator Wait(float seconds)
    {
        for (float until = Time.unscaledTime + seconds; Time.unscaledTime < until;)
            yield return null;
    }
    static IEnumerator Press(string key)
    {
        Keys(key); yield return Wait(.1f);
        Keys(); yield return Wait(.1f);
    }
    static Vector2 ReadMove(object playerInput)
    {
        var action = Call(P(playerInput, "actions"), "FindAction", "Move", false);
        return (Vector2)action.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == "ReadValue" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0)
            .MakeGenericMethod(typeof(Vector2)).Invoke(action, null);
    }
    static Component AssertUsableSelection(GameObject panel)
    {
        var selected = Selected();
        Assert.IsNotNull(selected, "Opening a panel must select a button for keyboard/gamepad navigation");
        Assert.IsTrue(selected.activeInHierarchy, "The selected control must be visible");
        Assert.IsTrue(selected.transform.IsChildOf(panel.transform), "Selection must belong to the visible panel");
        var button = selected.GetComponent(T("UnityEngine.UI.Button"));
        Assert.IsNotNull(button, "Selection must be an actionable menu button");
        Assert.IsTrue((bool)P(button, "interactable"), "Selection must become usable after players join");
        return button;
    }
    static IEnumerator AssertKeyboardNavigation(GameObject panel)
    {
        var before = AssertUsableSelection(panel);
        string key = null;
        Component neighbor = null;
        foreach (var direction in new[] { "Right", "Down", "Left", "Up" })
        {
            neighbor = (Component)Call(before, "FindSelectableOn" + direction);
            if (neighbor != null && neighbor.gameObject.activeInHierarchy && (bool)P(neighbor, "interactable"))
            {
                key = direction + "Arrow";
                break;
            }
        }
        Assert.IsNotNull(key, "The character selection needs a reachable neighboring control");
        yield return Press(key);
        Assert.AreSame(neighbor.gameObject, Selected(), "Actual UI Navigate input must move the selection");
        AssertUsableSelection(panel);
    }
    static IEnumerator CheckRepeatedJoin(string firstKey, string otherKey, string firstScheme, string otherScheme)
    {
        var menu = Menu();
        Assert.IsNotNull(menu);
        Call(menu, "ShowCharacterSelect");
        yield return Press(firstKey);
        Assert.IsTrue((bool)SessionCall("IsJoined", 0));
        Assert.IsFalse((bool)SessionCall("IsJoined", 1));
        yield return Press(firstKey);
        Assert.IsFalse((bool)SessionCall("IsJoined", 1),
            "Repeating the joined keyboard scheme must not consume the other player's slot");
        yield return Press(otherKey);
        Assert.IsTrue((bool)SessionCall("IsJoined", 1), "The other keyboard scheme must still be allowed to share the device");
        var slot1 = SessionCall("GetPlayer", 0);
        var slot2 = SessionCall("GetPlayer", 1);
        Assert.AreEqual(firstScheme, P(slot1, "ControlScheme"));
        Assert.AreEqual(otherScheme, P(slot2, "ControlScheme"));
        var devices1 = (Array)P(slot1, "Devices");
        var devices2 = (Array)P(slot2, "Devices");
        Assert.AreEqual(1, devices1.Length);
        Assert.AreEqual(1, devices2.Length);
        Assert.AreSame(devices1.GetValue(0), devices2.GetValue(0), "Distinct keyboard schemes intentionally share one physical keyboard");
        var input1 = P(slot1, "LobbyInput");
        var input2 = P(slot2, "LobbyInput");
        Assert.AreNotSame(input1, input2);
        Keys(firstKey);
        T("UnityEngine.InputSystem.InputSystem").GetMethod("Update", Type.EmptyTypes).Invoke(null, null);
        Assert.Greater(ReadMove(input1).sqrMagnitude, .5f);
        Assert.Less(ReadMove(input2).sqrMagnitude, .0001f, "Player 2 must not read Player 1's movement keys");
        Keys(); yield return Wait(.1f);
        Keys(otherKey);
        T("UnityEngine.InputSystem.InputSystem").GetMethod("Update", Type.EmptyTypes).Invoke(null, null);
        Assert.Less(ReadMove(input1).sqrMagnitude, .0001f, "Player 1 must not read Player 2's movement keys");
        Assert.Greater(ReadMove(input2).sqrMagnitude, .5f);
        Keys(); yield return Wait(.1f);
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (Application.isPlaying)
        {
            ReleaseKeyboard();
            var menu = Menu();
            if (menu != null) Call(menu, "ShowMainMenu");
            SessionCall("Reset");
            yield return new ExitPlayMode();
        }
        SessionCall("Reset");
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
    }

    [Test]
    public void FirstEnabledBuildSceneIsMainMenu()
    {
        Assert.AreEqual(MenuScene, EditorBuildSettings.scenes.First(s => s.enabled).path,
            "A normal player launch must enter the menu that creates the local co-op session");
    }

    [UnityTest]
    public IEnumerator RepeatedWasdJoinPreservesArrowSlotAndIndependentInput()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return CheckRepeatedJoin("W", "UpArrow", "KeyboardWASD", "KeyboardArrows");
    }

    [UnityTest]
    public IEnumerator RepeatedArrowJoinPreservesWasdSlotAndIndependentInput()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return CheckRepeatedJoin("UpArrow", "W", "KeyboardArrows", "KeyboardWASD");
    }

    [UnityTest]
    public IEnumerator FreshKeyboardSubmitOpensCharacterSelectAndCanNavigateAfterJoining()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return Press("Enter");
        var menu = Menu();
        Assert.IsTrue(Panel(menu, "selectCharacterPanel").activeInHierarchy,
            "A fresh menu must accept keyboard Submit on Play without a pointer click");
        yield return Press("W");
        yield return Press("UpArrow");
        Assert.IsTrue((bool)SessionCall("IsJoined", 0));
        Assert.IsTrue((bool)SessionCall("IsJoined", 1));
        yield return AssertKeyboardNavigation(Panel(menu, "selectCharacterPanel"));
    }

    [UnityTest]
    public IEnumerator DirectSpawnUsesIndependentHoseAndActionBindings()
    {
        SessionCall("Reset");
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.4f);
        AssertKeyboardPlayers();
        var p1 = GameObject.Find("Player1").GetComponent(T("HPlayer.LocalPlayerInput"));
        var p2 = GameObject.Find("Player2").GetComponent(T("HPlayer.LocalPlayerInput"));
        var update = T("UnityEngine.InputSystem.InputSystem").GetMethod("Update", Type.EmptyTypes);
        Keys("J", "Period", "F", "RightShift"); update.Invoke(null, null);
        Assert.IsTrue((bool)P(p1, "IsReady") && (bool)P(p2, "IsReady"));
        Assert.IsTrue((bool)P(p2, "DoorPressed"));
        Assert.IsFalse((bool)P(p1, "DoorPressed"));
        Assert.Less(((Vector2)P(p1, "HoseAim")).x, -.9f);
        Assert.Greater(((Vector2)P(p2, "HoseAim")).x, .9f);
        Assert.IsTrue((bool)P(p1, "GrabHeld"));
        Assert.IsFalse((bool)P(p2, "GrabHeld"));
        Keys("Comma", "Enter"); update.Invoke(null, null);
        Assert.Less(((Vector2)P(p2, "HoseAim")).x, -.9f);
        Assert.IsTrue((bool)P(p2, "ToolHeld"));
        Assert.IsFalse((bool)P(p1, "ToolHeld"));
        Keys("P"); update.Invoke(null, null);
        Assert.Less(((Vector2)P(p2, "HoseAim")).x, -.9f, "Keep the demo aim binding");
        Assert.IsFalse((bool)P(p2, "ToolHeld"));
        Keys();
    }

    [UnityTest]
    public IEnumerator TutorialRequiresTwoPlayersAndLoadsAdaptiveDoorBindings()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return Press("Enter");
        var tutorial = (Component)F(Menu(), "tutorialButton");
        yield return Press("W");
        Assert.IsFalse((bool)P(tutorial, "interactable"));
        yield return Press("UpArrow");
        Assert.IsTrue((bool)P(tutorial, "interactable"));
        Call(tutorial, "Select");
        Assert.AreSame(tutorial.gameObject, Selected());
        yield return Press("Enter");
        yield return Wait(.7f);
        Assert.AreEqual("AdaptiveAnimation_Demo", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(name);
            Assert.NotNull(player);
            Assert.IsNotNull(player.GetComponent("AdaptiveDoorReach"));
            Assert.IsNotNull(player.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")));
            Assert.IsTrue((bool)P(player.GetComponent(T("HPlayer.LocalPlayerInput")), "IsReady"));
        }
    }

    [UnityTest]
    public IEnumerator IjunBuildSceneStartsWithRoundControlsAndAdaptivePlayers()
    {
        SessionCall("Reset");
        const string path = "Assets/Scenes/Gameloop_Demo_IJUN.unity";
        Assert.IsTrue(EditorBuildSettings.scenes.Any(s => s.enabled && s.path == path &&
            s.guid.ToString() == AssetDatabase.AssetPathToGUID(path)));
        EditorSceneManager.OpenScene(path);
        yield return new EnterPlayMode();
        ReleaseKeyboard();
        yield return Wait(.8f);
        AssertKeyboardPlayers("Gameloop_Demo_IJUN");
        var manager = GameManager();
        Assert.AreEqual("Playing", P(manager, "CurrentState").ToString());
        Assert.IsTrue((bool)F(manager, "autoCreateRoundUI"));
        Assert.IsNotNull(Object.FindObjectOfType(T("UnityEngine.InputSystem.UI.InputSystemUIInputModule")));
        Assert.IsNull(Object.FindObjectOfType(T("UnityEngine.EventSystems.StandaloneInputModule")));
        Assert.IsNotNull(GameObject.Find("BadakSurvivor"));
        var hose = GameObject.Find("HoseNozzle").GetComponent(T("TA.AdaptiveAnimation.CooperativeFireHose"));
        Assert.IsTrue((bool)F(hose, "showWorldPressureBar"));
        Assert.That((float)F(hose, "pressureRise"), Is.EqualTo(.5f));
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(name);
            Assert.IsNotNull(player.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")));
            Assert.IsTrue((bool)P(player.GetComponent(T("HPlayer.LocalPlayerInput")), "IsReady"));
            Assert.IsTrue(player.GetComponent<Animator>().HasState(0, Animator.StringToHash("Base Layer.ObjectInteraction")));
        }
    }

    [UnityTest]
    public IEnumerator StartWaitsForBothKeyboardPlayersAndPreservesTheirAssignments()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return Press("Enter");
        var menu = Menu();
        var start = (Component)F(menu, "startGameButton");
        Assert.AreEqual("Rubah", P(F(menu, "characterNameLabel"), "text"));
        Assert.AreEqual("Kucing", P(F(menu, "characterNameLabelP2"), "text"));
        yield return Press("W");
        Assert.IsFalse((bool)P(start, "interactable"));
        Assert.IsFalse((bool)P(F(menu, "tutorialButton"), "interactable"));
        yield return Press("UpArrow");
        Assert.AreSame(start.gameObject, Selected());
        Assert.IsTrue(((Behaviour)start.GetComponent(T("UnityEngine.UI.Outline"))).enabled);
        StringAssert.Contains("WASD", (string)P(F(menu, "player1JoinStatusLabel"), "text"));
        StringAssert.Contains("Panah", (string)P(F(menu, "player2JoinStatusLabel"), "text"));
        yield return Press("Enter");
        yield return Wait(.5f);
        AssertKeyboardPlayers();
    }

    static void AssertKeyboardPlayers(string expectedScene = "Gameloop_Demo")
    {
        Assert.AreEqual(expectedScene, UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        for (int i = 0; i < 2; i++)
        {
            var actor = GameObject.Find("Player" + (i + 1));
            Assert.NotNull(actor);
            var input = actor.GetComponent(T("UnityEngine.InputSystem.PlayerInput"));
            Assert.AreEqual(i == 0 ? "KeyboardWASD" : "KeyboardArrows", P(input, "currentControlScheme"));
            Assert.AreEqual(i, P(SessionCall("GetPlayer", i), "CharacterIndex"));
            var slot = actor.GetComponent(T("TA.AdaptiveAnimation.CharacterModelSlot"));
            Assert.AreEqual(i == 0 ? "Rubah_P1" : "Kucing", ((GameObject)F(slot, "appliedModel")).name);
            Assert.NotNull(actor.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")));
        }
    }

    static Component GameManager() => (Component)Object.FindObjectOfType(T("GameManager"));
    static Component[] Victims(Component manager) => ((IList)F(manager, "activeVictims")).Cast<Component>().ToArray();
    static string Text(Component manager, string field) => (string)P(F(manager, field), "text");

    static void AssertResult(Component manager, string state, string title, string detail)
    {
        Assert.AreEqual(state, P(manager, "CurrentState").ToString());
        Assert.AreEqual(0f, Time.timeScale);
        Assert.IsTrue(Panel(manager, "endScreenPanel").activeInHierarchy);
        Assert.AreEqual(title, Text(manager, "endTitleText"));
        StringAssert.Contains(detail, Text(manager, "endSummaryText"));
        Assert.AreSame(F(manager, "endRestartButton"), AssertUsableSelection(Panel(manager, "endScreenPanel")));
    }

    [UnityTest]
    public IEnumerator RecoveryFinishesBeforeVictoryThenRestartAndLossReturnToMenu()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        yield return Press("Enter");
        yield return Press("W");
        yield return Press("UpArrow");
        yield return Press("Enter");
        yield return Wait(.5f);
        AssertKeyboardPlayers();
        var manager = GameManager();
        var victims = Victims(manager);
        Assert.AreEqual(2, victims.Length);
        Assert.IsFalse(((Component)F(manager, "stateText")).gameObject.activeInHierarchy);
        yield return Press("Escape");
        Assert.IsTrue(Panel(Menu(), "pausePanel").activeInHierarchy);
        yield return Press("Escape");
        Assert.AreEqual(1f, Time.timeScale);

        // Drive only the delivery event. Both saved rigs must play their real recovery.
        manager.GetType().GetField("currentFireDamage", Flags).SetValue(manager, 299f);
        manager.GetType().GetField("damageIncreaseRate", Flags).SetValue(manager, 0f);
        foreach (var victim in victims)
        {
            victim.GetType().GetField("isSafe", Flags).SetValue(victim, true);
            Call(victim, "ShowState", Enum.Parse(F(victim, "currentState").GetType(), "Recovering"));
        }
        yield return null;
        Assert.AreEqual("Victory", P(manager, "CurrentState").ToString());
        Assert.AreEqual(1f, Time.timeScale);
        Assert.AreEqual("API 99%", Text(manager, "runtimeDamageLabel"));
        float deadline = Time.realtimeSinceStartup + 12f;
        while (Time.timeScale > 0 && Time.realtimeSinceStartup < deadline) yield return null;
        foreach (var victim in victims)
        {
            Assert.AreEqual("Rescued", F(victim, "currentState").ToString());
            var animator = victim.GetComponentInChildren<Animator>();
            Assert.IsFalse(animator.IsInTransition(0));
            Assert.IsTrue(animator.GetCurrentAnimatorStateInfo(0).IsName("Base Layer.Idle"));
        }
        AssertResult(manager, "Victory", "MISI BERHASIL!", "2 / 2");
        yield return Press("Escape");
        Assert.IsFalse(Panel(Menu(), "pausePanel").activeInHierarchy);
        Assert.AreEqual(0f, Time.timeScale);
        yield return Press("Enter");
        yield return Wait(.5f);
        Assert.IsTrue(manager == null, "Restart must unload the completed round");
        AssertKeyboardPlayers();
        manager = GameManager();
        Assert.AreEqual(1f, Time.timeScale);
        Assert.AreEqual("Playing", P(manager, "CurrentState").ToString());
        Assert.AreEqual("0", Text(manager, "victimRescuedText"));
        var casualty = Victims(manager)[0];
        Call(casualty, "ApplyFireDamage", 10000f);
        yield return null;
        Assert.AreEqual("Downed", F(casualty, "currentState").ToString());
        Assert.AreEqual("Playing", P(manager, "CurrentState").ToString());
        Call(casualty, "DieFromFire");
        yield return null;
        AssertResult(manager, "GameOver", "MISI GAGAL", "tidak tertolong");
        yield return Press("RightArrow");
        Assert.AreSame(((Component)F(manager, "endMainMenuButton")).gameObject, Selected());
        yield return Press("Enter");
        yield return Wait(.5f);
        Assert.AreEqual(MenuScene, UnityEngine.SceneManagement.SceneManager.GetActiveScene().path);
        Assert.AreEqual(1f, Time.timeScale);
        Assert.IsTrue(Panel(Menu(), "introPanel").activeInHierarchy);
    }

    [UnityTest]
    public IEnumerator CreditsAndMainMenuTransitionsRestoreKeyboardSubmitTarget()
    {
        EditorSceneManager.OpenScene(MenuScene);
        yield return new EnterPlayMode();
        ReleaseKeyboard(); yield return Wait(.3f);
        var menu = Menu();
        Call(menu, "ShowCredits");
        yield return null;
        AssertUsableSelection(Panel(menu, "creditsPanel"));
        yield return Press("Enter");
        Assert.IsTrue(Panel(menu, "mainMenuPanel").activeInHierarchy, "Credits Back must accept keyboard Submit");
        Assert.AreSame(((Component)F(menu, "playButton")).gameObject, Selected(), "Returning to the menu must restore Play selection");
        yield return Press("Enter");
        Assert.IsTrue(Panel(menu, "selectCharacterPanel").activeInHierarchy, "Play must remain keyboard-operable after changing panels");
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)]
    public void WallOcclusionBindingToleratesUnspawnedSlots(int occupiedSlot)
    {
        // Keep the fixture inactive so Awake cannot fill absent slots through
        // the Editor-only direct-scene keyboard fallback. Exercise the same
        // binding routine that Awake calls after valid/failed player spawns.
        var fixture = new GameObject("Gameplay flow null-slot fixture");
        fixture.SetActive(false);
        var profile = ScriptableObject.CreateInstance(T("DisasterSquad.WallOcclusion.WallOcclusionProfile"));
        profile.GetType().GetField("enableHighlight").SetValue(profile, false);
        try
        {
            var wall = fixture.AddComponent(T("DisasterSquad.WallOcclusion.WallOcclusionController"));
            wall.GetType().GetProperty("Profile").SetValue(wall, profile);
            var spawner = fixture.AddComponent(T("GameplayPlayerSpawner"));
            spawner.GetType().GetField("wallOcclusionController", Flags).SetValue(spawner, wall);
            var players = (Array)F(spawner, "_spawnedPlayers");
            Transform playerTransform = null;
            if (occupiedSlot >= 0)
            {
                var player = new GameObject("Only spawned player");
                player.transform.SetParent(fixture.transform);
                players.SetValue(player.AddComponent(T("UnityEngine.InputSystem.PlayerInput")), occupiedSlot);
                playerTransform = player.transform;
            }
            Assert.DoesNotThrow(() => Call(spawner, "AssignWallOcclusionTargets"),
                "An absent/rejected player must not make wall-target binding throw");
            var targets = (IList)P(wall, "FocusTargets");
            Assert.AreEqual(occupiedSlot < 0 ? 0 : 1, targets.Count);
            if (playerTransform != null) Assert.AreSame(playerTransform, targets[0]);
        }
        finally
        {
            Object.DestroyImmediate(fixture);
            Object.DestroyImmediate(profile);
        }
    }
}
