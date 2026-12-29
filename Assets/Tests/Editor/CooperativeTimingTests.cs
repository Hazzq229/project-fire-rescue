using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

// Controller-level trials. No changes to serialized content, Input Actions or runtime components.
public class CooperativeTimingTests
{
    const string Scene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    const string Folder = "Temp/CooperativeTiming";
    const string Prefix = "TA.AdaptiveAnimation.";
    const int Samples = 40;
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(name)).First(t => t != null);
    static object P(Component c, string n) => c.GetType().GetProperty(n, Flags).GetValue(c);
    static object Call(Component c, string n, params object[] args) =>
        c.GetType().GetMethod(n, Flags).Invoke(c, args);
    static void Place(GameObject obj, Vector3 pos, Quaternion rot)
    {
        var body = obj.GetComponent<Rigidbody>();
        obj.transform.SetPositionAndRotation(pos, rot);
        body.position = pos;
        body.rotation = rot;
        if (!body.isKinematic) body.velocity = body.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
    }

    [UnityTearDown]
    public IEnumerator Close()
    {
        if (Application.isPlaying) yield return new ExitPlayMode();
    }

    [UnityTest]
    public IEnumerator B13FirstP1()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("B13", 1);
    }

    [UnityTest]
    public IEnumerator B13FirstP2()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("B13", 2);
    }

    [UnityTest]
    public IEnumerator B14FirstP1()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("B14", 1);
    }

    [UnityTest]
    public IEnumerator B14FirstP2()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("B14", 2);
    }

    [UnityTest]
    public IEnumerator K02FirstP1()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("K02", 1);
    }

    [UnityTest]
    public IEnumerator K02FirstP2()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("K02", 2);
    }

    [UnityTest]
    public IEnumerator S01FirstP1()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("S01", 1);
    }

    [UnityTest]
    public IEnumerator S01FirstP2()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Run("S01", 2);
    }

    static IEnumerator Run(string task, int first)
    {
        Directory.CreateDirectory(Folder);
        string path = $"{Folder}/{task}_P{first}";
        float old = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = Time.fixedDeltaTime;
            for (int j = 0; j < 30; ++j) yield return null;
            bool rescue = task == "K02", hose = task == "S01";
            GameObject[] players = { GameObject.Find("Player" + first), GameObject.Find("Player" + (3-first)) };
            Component[] actors = players.Select(p => p.GetComponent(T("HPlayer.InteractionController"))).ToArray();
            var target = GameObject.Find(rescue ? "Demo_BadakSurvivor" : hose ? "HoseNozzle" :
                task == "B13" ? "Coop_HeavyCrate" : "Demo_CoopTable");
            var control = target.GetComponent(T(Prefix + (hose ? "CooperativeFireHose" : "CooperativeCarryObject")));
            Assert.NotNull(control, task);
            Component[] items = { control, control };
            if (rescue)
            {
                var npc = GameObject.Find("Adaptive Animation System").GetComponent(T(Prefix + "DemoRoom2NpcController"));
                Assert.IsFalse((bool)P(npc, "Room2Entered"), "Neither player has entered Room 2 yet");
                // Only the first player crosses. Use the scene's own runtime bindings.
                for (int f = 0; f < 60 && !(bool)P(npc, "Room2Entered"); f++)
                {
                    Place(players[0], new Vector3(1f, .68f, -1f), Quaternion.identity);
                    yield return null;
                }
                Assert.IsTrue((bool)P(npc, "Room2Entered"), "Room 2 entry missing. NPC controller enabled=" + ((Behaviour)npc).isActiveAndEnabled);
                float enteredAt = Time.time;
                Assert.IsFalse((bool)P(npc, "CollapseTriggered"));
                for (float end = enteredAt + 7f; Time.time < end && !(bool)P(npc,"CollapseTriggered");) yield return null;
                Assert.IsTrue((bool)P(npc, "CollapseTriggered"), "Remaining: " + P(npc,"SecondsUntilCollapse"));
                float elapsed = Time.time - enteredAt;
                Assert.That(elapsed, Is.EqualTo(5f).Within(Time.captureDeltaTime * 2f), "Room 2 collapse delay");
                foreach (var victim in new[] { GameObject.Find("Demo_TupaiSurvivor"), target })
                    Assert.AreEqual("Downed", T("VictimAI").GetField("currentState", Flags)
                        .GetValue(victim.GetComponent(T("VictimAI"))).ToString(), victim.name);
                Debug.Log($"Room 2 entered by {players[0].name}, both survivors down after {elapsed:F3}s");
                for(int i=0;i<70;i++) yield return null;
                Place(GameObject.Find("Demo_TupaiSurvivor"), new Vector3(4.2f, 1f, -2.6f), Quaternion.identity);
                Place(target, new Vector3(4.8f, 1.15f, 0), Quaternion.Euler(0, 90, 0));
                for (int i = 0; i < 10; i++) yield return null;
                for (int i = 0; i < 2; i++)
                {
                    var side = target.transform.right * (i == 0 ? -1 : 1);
                    var pos = target.transform.position + side * .65f;
                    pos.y = .68f;
                    Place(players[i], pos, Quaternion.LookRotation(-side));
                }
            }
            else if (hose)
            {
                items[0] = target.GetComponent(T(Prefix + "CooperativeHoseGrip"));
                items[1] = GameObject.Find("Hose_RearGrip").GetComponent(T(Prefix + "CooperativeHoseGrip"));
                for (int i = 0; i < 2; i++)
                {
                    var pos = items[i].transform.position - Vector3.forward * .45f;
                    pos.y = .68f;
                    Place(players[i], pos, Quaternion.identity);
                }
            }
            else
            {
                // The same open lane removes the authored barricade as a motion confound.
                Place(target, new Vector3(-9.9f, target.transform.position.y, -.4f), Quaternion.identity);
                for (int i = 0; i < 2; i++)
                {
                    var role = Enum.Parse(T(Prefix + "CarryRole"), i == 0 ? "Back" : "Front");
                    var pos = (Vector3)Call(control, "GetStance", role, .68f);
                    Place(players[i], pos, Quaternion.Euler(0, 180 * i, 0));
                }
            }
            for (int i = 0; i < 20; i++) yield return null;

            // P2 may still be settling from its room-entry pose after the teleport.
            if(rescue) for(int f=0;f<100;f++) yield return null;
            var cmd = new double[2];
            var ack = new double[2];
            string[] roles = new string[2];
            void Grab(int i)
            {
                cmd[i] = Time.timeAsDouble;
                Call(actors[i], "PickUpObject", items[i]);
                Assert.AreSame(items[i], P(actors[i], "HeldObject"), task + " " + players[i].name);
                ack[i] = Time.timeAsDouble;
                roles[i] = (hose ? P(items[i], "Role") : Call(control, "GetRole", actors[i])).ToString();
                Assert.AreNotEqual("None", roles[i]);
            }
            if (!rescue)
            {
                Grab(0);
                for (int j = 0; j < 5; ++j) yield return null;
                if (hose) Place(players[1], (Vector3)Call(control, "RearStance"), Quaternion.identity);
                Grab(1);
                for (int j = 0; j < 100; ++j) yield return null;
                if (hose) Assert.IsTrue((bool)P(control, "ReadyToSpray"));
                else Assert.AreEqual("Carrying", P(control, "State").ToString(), task + " not aligned");
            }
            Transform Bone(int i, string name)
            {
                var slot = players[i].GetComponent(T(Prefix + "CharacterModelSlot"));
                var root = (GameObject)slot.GetType().GetField("generatedVisuals", Flags).GetValue(slot);
                return root.GetComponentsInChildren<Transform>().First(t => t.name == name);
            }
            var left = new[] { Bone(0, "hand.L"), Bone(1, "hand.L") };
            var right = new[] { Bone(0, "hand.R"), Bone(1, "hand.R") };
            var chest = new[] { Bone(0, "spine.003"), Bone(1, "spine.003") };
            float Read(int i)
            {
                if (rescue) return (left[i].position.y + right[i].position.y) * .5f;
                if (!hose) return players[i].transform.position.z;
                var up = players[i].transform.InverseTransformDirection(chest[i].up);
                Assert.Greater(up.y * up.y + up.z * up.z, 0);
                return Mathf.Atan2(-up.z, up.y) * Mathf.Rad2Deg;
            }

            var provider = rescue ? target.GetComponent(T(Prefix+"SideBySideSurvivorGrip")) : null;
            float SupportError(int i)
            {
                object[] args={actors[i], Vector3.zero, Vector3.zero};
                var v=typeof(Vector3).MakeByRefType();
                var method=provider.GetType().GetMethod("TryGetGripPoints", new[]{actors[i].GetType(),v,v});
                Assert.IsTrue((bool)method.Invoke(provider,args));
                return Mathf.Max(Vector3.Distance(left[i].position,(Vector3)args[1]),
                                 Vector3.Distance(right[i].position,(Vector3)args[2]));
            }

            string units = hose ? "chest_deg" : rescue ? "mean_wrist_y_m" : "world_z_m";
            var log = new StringBuilder("phase,frame,time_s,pressure,signal,first,second,first_delta,second_delta,object_y_m,object_z_m\n");
            var noise = new float[2];
            double[] onset = { double.NaN, double.NaN };
            double cue = double.NaN;
            for (int phase = 0; phase < 2; phase++)
            {
                if (phase == 1 && rescue)
                {
                    Grab(0);
                    // Consecutive commands in this frame isolate the response to the second grip.
                    Grab(1);
                }
                var start = new[] { Read(0), Read(1) };
                if (phase == 1)
                {
                    cue = Time.timeAsDouble;
                    if (hose)
                    {
                        for (int step = 0; step < 30; step++) Call(control, "StepPressure", true, .1f);
                        Assert.Greater((float)P(control, "Pressure"), 0f);
                    }
                }
                for (int frame = 0; frame <= Samples; frame++)
                {
                    double now = Time.timeAsDouble;
                    var diff = new float[2];
                    for (int i = 0; i < 2; i++)
                    {
                        float signal = Read(i);
                        Assert.IsFalse(float.IsNaN(signal) || float.IsInfinity(signal));
                        diff[i] = hose ? Mathf.Abs(Mathf.DeltaAngle(start[i], signal)) : signal - start[i];
                        if (phase == 0) noise[i] = Mathf.Max(noise[i], Mathf.Abs(diff[i]));
                        else
                        {
                            Assert.AreSame(items[i], P(actors[i], "HeldObject"));
                            // The inner arm can move down while the outer arm lifts. Measure actual bilateral contact.
                            bool response = rescue ? SupportError(i) < .04f : diff[i] > noise[i];
                            if (double.IsNaN(onset[i]) && response) onset[i] = now;
                        }
                    }
                    float pressure = hose ? (float)P(control, "Pressure") : 0;
                    var pos = target.transform.position;
                    log.AppendLine(FormattableString.Invariant($"{phase},{Time.frameCount},{now:R},{pressure:R},{units},{Read(0):R},{Read(1):R},{diff[0]:R},{diff[1]:R},{pos.y:R},{pos.z:R}"));
                    if (frame == Samples) break;
                    if (phase == 1 && !hose && !rescue) Call(control, "MoveTogether", Vector2.up, Vector2.up);
                    yield return null;
                }
            }
            Assert.AreNotEqual(roles[0], roles[1]);
            File.WriteAllText(path + "_samples.csv", log.ToString());
            var summary = "task,first,role1,second,role2,command1_s,ack1_s,command2_s,ack2_s,wait_ms,cue_s,onset1_s,onset2_s,delta_ms,step_ms,noise1,noise2,event\n" +
                FormattableString.Invariant($"{task},{players[0].name},{roles[0]},{players[1].name},{roles[1]},{cmd[0]:R},{ack[0]:R},{cmd[1]:R},{ack[1]:R},{1000*(ack[1]-ack[0]):F4},{cue:R},{onset[0]:R},{onset[1]:R},{1000*Math.Abs(onset[1]-onset[0]):F4},{1000*Time.captureDeltaTime:F4},{noise[0]:R},{noise[1]:R},{(rescue?"both_wrists_under_4cm":"motion_above_noise")}\n");
            File.WriteAllText(path + "_events.csv", summary);
            Assert.IsFalse(onset.Any(double.IsNaN), "Missing response. " + summary);
            if (rescue)
            {
                Assert.AreEqual("Carrying", P(control,"State").ToString());
                for(int f=0;f<55;f++)
                {
                    yield return null;
                    for(int i=0;i<2;i++) Assert.Less(SupportError(i),.04f,players[i].name+" "+roles[i]);
                }
            }
        }
        finally { Time.captureDeltaTime = old; }
    }
}
