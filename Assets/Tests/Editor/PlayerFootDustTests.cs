using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class PlayerFootDustTests
{
    const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests)
        .GetMethod("KeyboardState", Flags).Invoke(null, new object[] { keys });

    static IEnumerator Wait(float seconds)
    {
        for (float end = Time.time + seconds; Time.time < end;) yield return null;
    }

    static ParticleSystem Dust(string player) =>
        GameObject.Find(player).transform.Find("Foot Dust").GetComponent<ParticleSystem>();

    [UnityTest]
    public IEnumerator DustAppearsOnlyOnTravelAndFadesAfterStopping()
    {
        GameloopCarryMotionTests.OpenTableMotionScene();
        yield return new EnterPlayMode();
        float oldDelta = Time.captureDeltaTime;
        try
        {
            Time.captureDeltaTime = .02f;
            Keys();
            yield return Wait(.7f);
            var fox = Dust("Player1");
            var cat = Dust("Player2");
            Assert.Zero(fox.particleCount + cat.particleCount);
            Keys("S", "DownArrow");
            yield return Wait(.72f);
            foreach (var dust in new[] { fox, cat })
            {
                Assert.Greater(dust.particleCount, 0, dust.transform.parent.name);
                Assert.AreEqual(ParticleSystemSimulationSpace.World, dust.main.simulationSpace);
                var particles = new ParticleSystem.Particle[dust.particleCount];
                dust.GetParticles(particles);
                foreach (var p in particles)
                {
                    Assert.Less(Mathf.Abs(p.position.y - dust.transform.position.y), .2f);
                    Color32 tint = p.GetCurrentColor(dust);
                    Assert.Greater(tint.r, tint.b);
                    Assert.Less(tint.a, 255);
                }
                Debug.Log("DUST " + dust.transform.parent.name + " count=" + dust.particleCount);
            }
            Keys();
            yield return Wait(.8f);
            Assert.Zero(fox.particleCount + cat.particleCount);
        }
        finally
        {
            Time.captureDeltaTime = oldDelta;
        }
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (Application.isPlaying)
        {
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", Flags).Invoke(null, null);
            yield return new ExitPlayMode();
        }
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
    }
}
