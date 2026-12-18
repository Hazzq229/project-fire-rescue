using UnityEngine;
using UnityEngine.UI;

public sealed class FireIntensityBar : MonoBehaviour
{
    [SerializeField] private Image fill;
    [SerializeField, Min(0f)] private float secondsVisibleAfterHit = 3f;
    [SerializeField, Min(0f)] private float heightAboveCollider = 0.35f;

    private Fire fire;
    private Collider fireCollider;
    private float hideAt;

    public void ShowAfterWaterHit(Fire source, Collider sourceCollider)
    {
        fire = source;
        fireCollider = sourceCollider;
        hideAt = Time.time + secondsVisibleAfterHit;
        Refresh();
        gameObject.SetActive(true);
    }

    private void LateUpdate()
    {
        if (Time.time >= hideAt)
        {
            gameObject.SetActive(false);
            return;
        }

        Refresh();
    }

    private void Refresh()
    {
        fill.fillAmount = Mathf.Clamp01(fire.GetIntensity());

        Bounds bounds = fireCollider.bounds;
        transform.position = new Vector3(bounds.center.x, bounds.max.y + heightAboveCollider, bounds.center.z);

        Camera view = Camera.main;
        if (view)
            transform.rotation = view.transform.rotation;
    }
}
