using UnityEngine;
using UnityEngine.Rendering;

// Read the rendered feet after pose evaluation. Never drive the animator or physics.
[DefaultExecutionOrder(500), DisallowMultipleComponent]
public sealed class PlayerFootDust : MonoBehaviour
{
    [SerializeField] Material dustMaterial;
    const float StepLength = .30f;
    ThirdPersonPlayerController player;
    ParticleSystem dust;
    Transform left, right;
    Vector3 lastPosition;
    float distance;
    bool leftStep;

    void Awake()
    {
        player = GetComponent<ThirdPersonPlayerController>();
        if (!player || !dustMaterial) { enabled = false; return; }

        var child = new GameObject("Foot Dust");
        child.transform.SetParent(transform, false);
        dust = child.AddComponent<ParticleSystem>();
        dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = dust.main;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.scalingMode = ParticleSystemScalingMode.Shape;
        main.maxParticles = 24;
        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
        var emission = dust.emission;
        emission.enabled = false;
        var shape = dust.shape;
        shape.enabled = false;

        var size = dust.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
            new Keyframe(0, .43f, 4, 4), new Keyframe(.24f, 1), new Keyframe(1, .12f)));
        var tint = new Gradient();
        tint.SetKeys(new[] {
            new GradientColorKey(new Color32(255, 246, 230, 255), 0),
            new GradientColorKey(new Color32(235, 207, 173, 255), 1)
        }, new[] {
            new GradientAlphaKey(.35f, 0), new GradientAlphaKey(.73f, .16f),
            new GradientAlphaKey(.62f, .55f), new GradientAlphaKey(0, 1)
        });
        var color = dust.colorOverLifetime;
        color.enabled = true;
        color.color = tint;
        var view = dust.GetComponent<ParticleSystemRenderer>();
        view.sharedMaterial = dustMaterial;
        view.shadowCastingMode = ShadowCastingMode.Off;
        view.receiveShadows = false;
    }

    void Start()
    {
        var visual = transform.Find("CharacterAppearance");
        if (!visual) return;
        foreach (var bone in visual.GetComponentsInChildren<Transform>(true))
        {
            if (bone.name == "foot.L") left = bone;
            if (bone.name == "foot.R") right = bone;
        }
    }

    void OnEnable()
    {
        lastPosition = transform.position;
        distance = 0;
        if (dust) dust.Play();
    }

    void OnDisable()
    {
        if (dust) dust.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    void LateUpdate()
    {
        Vector3 travel = transform.position - lastPosition;
        lastPosition = transform.position;
        travel.y = 0;
        float step = travel.magnitude;
        if (step > .5f || player.IsKnockedBack || player.LocomotionVelocity.sqrMagnitude < .015f)
        {
            distance = 0;
            return;
        }

        // Measure actual travel, so pushing against a wall cannot leave a smoke pile.
        distance += step;
        if (distance < StepLength || step == 0) return;
        distance %= StepLength;
        Vector3 forward = travel / step;
        leftStep = !leftStep;
        if (left && right && Mathf.Abs(left.position.y - right.position.y) > .015f)
            leftStep = left.position.y < right.position.y;
        var foot = leftStep ? left : right;
        Vector3 side = transform.right * (leftStep ? -1f : 1f);
        Vector3 origin = foot ? foot.position : lastPosition + side * .1f;
        origin.y = lastPosition.y - player.FreeWalkFloorOffset + .085f;
        origin -= forward * .09f;

        Vector3 drift = -.52f * forward + .16f * Vector3.up;
        Puff(origin, drift, .285f, .49f);
        Puff(origin + side * .085f, drift + side * .24f, .19f, .40f);
        Puff(origin - forward * .09f, drift * 1.65f - side * .25f, .115f, .34f);
    }

    void Puff(Vector3 position, Vector3 velocity, float diameter, float lifetime)
    {
        dust.Emit(new ParticleSystem.EmitParams {
            position = position, velocity = velocity, startSize = diameter, startLifetime = lifetime
        }, 1);
    }
}
