using UnityEngine;

public class ItemHeadUI : MonoBehaviour
{
    [Header("Position Settings")]
    public Renderer targetRenderer;
    public float heightOffset = 0.2f;

    private Camera mainCam;

    void Start()
    {
        mainCam = Camera.main;

        Canvas canvas = GetComponent<Canvas>();

        if (canvas != null && mainCam != null)
        {
            canvas.worldCamera = mainCam;
        }
    }

    void LateUpdate()
    {
        // Menjaga UI selalu berada di atas barang
        if (targetRenderer != null)
        {
            Bounds bounds = targetRenderer.bounds;

            transform.position = new Vector3(
                bounds.center.x,
                bounds.max.y + heightOffset,
                bounds.center.z
            );
        }

        // Mencari kamera jika belum tersedia
        if (mainCam == null)
        {
            mainCam = Camera.main;
        }

        // Menjaga UI selalu menghadap kamera
        if (mainCam != null)
        {
            transform.rotation = mainCam.transform.rotation;
        }
    }
}