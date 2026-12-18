using UnityEngine;
using UnityEngine.UI;

namespace TA.AdaptiveAnimation
{
    internal sealed class CooperativePropPrompt : MonoBehaviour
    {
        private Renderer targetRenderer;
        private Sprite approachSprite;
        private Sprite waitingSprite;
        private GameObject popup;
        private Image icon;

        internal void Configure(Transform visual, Renderer renderer, Sprite twoPlayerSprite, Sprite partnerSprite)
        {
            targetRenderer = renderer;
            approachSprite = twoPlayerSprite;
            waitingSprite = partnerSprite ? partnerSprite : twoPlayerSprite;

            if (!approachSprite) return;
            foreach (var head in visual.GetComponentsInChildren<ItemHeadUI>(true))
            {
                var image = head.GetComponentInChildren<Image>(true);
                if (!image || image.sprite != approachSprite) continue;
                icon = image;
                popup = head.gameObject;
                if (!head.targetRenderer)
                    head.targetRenderer = targetRenderer;
                popup.SetActive(false);
                break;
            }
        }

        internal void SetVisible(bool visible, bool waiting)
        {
            Sprite sprite = waiting ? waitingSprite : approachSprite;
            if (!visible || !sprite)
            {
                if (popup)
                    popup.SetActive(false);
                return;
            }

            if (!popup)
                CreatePopup();

            if (icon.sprite != sprite)
                icon.sprite = sprite;
            popup.SetActive(true);
        }

        private void CreatePopup()
        {
            popup = new GameObject("Cooperative Carry Popup", typeof(RectTransform), typeof(Canvas),
                typeof(Image), typeof(ItemHeadUI));
            var rect = (RectTransform)popup.transform;
            rect.SetParent(transform, false);
            rect.pivot = new Vector2(.5f, 0f);
            rect.sizeDelta = new Vector2(60f, 60f);
            rect.localScale = Vector3.one * .008f;
            popup.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            icon = popup.GetComponent<Image>();
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            popup.GetComponent<ItemHeadUI>().targetRenderer = targetRenderer;

            int layer = LayerMask.NameToLayer("WorldSpace UI");
            if (layer >= 0)
                popup.layer = layer;
        }
    }
}
