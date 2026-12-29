using UnityEngine;

namespace TA.AdaptiveAnimation
{
    public sealed class HoseGripProvider : GripPointProvider
    {
        // Both gameplay rigs have a small leftward offset relative to the capsule.
        internal const float ShoulderCenter = -.04f;
        // Centreline includes the 15 cm hose radius and the padded sleeve.
        private const float SideOffset = .54f;
        internal static Vector3 ShoulderMount(int side) =>
            new Vector3(ShoulderCenter + side * SideOffset, .425f, .04f);
        internal static Vector3 NozzleMount(int side) =>
            new Vector3(ShoulderCenter + side * SideOffset, .315f, .24f);

        public override bool TryGetGripPoints(out Vector3 a, out Vector3 b)
        {
            a = b = default;
            if (!TryGetComponent<CooperativeHoseGrip>(out var station) || !station.Holder) return false;
            if (station.Presentation)
                return station.Presentation.GetWristTargets(station, out a, out b);
            int side = station.PickupSide;
            // The outside arm lifts the hose. The inside arm braces in front of
            // the chest instead of crossing the torso to reach the far shoulder.
            bool rear = station.Role == CarryRole.Back;
            Vector3 support = rear ? new Vector3(-side * .27f, -.064f, .047f)
                                   : new Vector3(-side * .28f, .046f, -.105f);
            Vector3 brace = new Vector3(ShoulderCenter - side * .05f, .38f, .185f);
            Vector3 outside = transform.position + transform.rotation * support;
            if (!rear)
            {
                // The hand stays on the hose as the rigid coupling slides forward.
                float slide = Vector3.Dot(transform.position - station.Holder.transform.position, transform.forward)
                    - NozzleMount(side).z;
                outside -= transform.forward * Mathf.Max(0f, slide);
            }
            Vector3 inside = station.Holder.transform.position + station.Holder.transform.rotation * brace;
            a = side < 0 ? outside : inside;
            b = side < 0 ? inside : outside;
            return true;
        }
    }
}
