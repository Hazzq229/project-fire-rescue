using System.Collections.Generic;
using HInteractions;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    // Each station is exclusive. Two separate stations express roles without binding them to P1/P2.
    [DisallowMultipleComponent]
    public sealed class CooperativeHoseGrip : Liftable
    {
        private static readonly List<CooperativeHoseGrip> dropped = new();
        internal static IReadOnlyList<CooperativeHoseGrip> Dropped => dropped;

        [SerializeField] private CooperativeFireHose hose;
        [SerializeField] private CarryRole role = CarryRole.Front;
        public CooperativeFireHose Hose => hose;
        public CarryRole Role => role;
        public int PickupSide { get; private set; }
        internal DemoHosePresentation Presentation { get; set; }
        internal int SideRelativeTo(Transform player)
        {
            if (Presentation) return Presentation.PickupSide(this, player);
            float offset = Vector3.Dot(transform.position - player.position, player.right);
            return offset < -.01f ? -1 : 1;
        }
        public InteractionController Holder => Holders.Count == 1 ? Holders[0] as InteractionController : null;
        public override float SpeedPenalty => .15f;
        protected override void Awake() { base.Awake(); maxHolders = 1; }
        public override void PickUp(IObjectHolder holder, int layer)
        {
            var player = holder as InteractionController;
            if (!hose || !hose.isActiveAndEnabled || !player || player.HeldObject ||
                player.ExternalInteractionLocked || !CanBePickedUp() ||
                player.GetComponent<ThirdPersonPlayerController>().IsKnockedBack) return;
            base.PickUp(holder, gameObject.layer);
            if (Holder != player) return;
            PickupSide = player.PendingHoseSide != 0 ? player.PendingHoseSide : SideRelativeTo(player.transform);
            hose.Joined(this);
        }
        // The hose coordinator owns physics and restores the nozzle once both stations are released.
        protected override void OnFirstPickup() => dropped.Remove(this);
        protected override void OnAllDropped()
        {
            // Only loose demo stations need pickup from beside the player.
            if (Presentation && isActiveAndEnabled) dropped.Add(this);
        }
        public override void Drop(IObjectHolder holder)
        {
            if (!Holders.Contains(holder)) return;
            if (holder is InteractionController player)
                player.GetComponent<ThirdPersonPlayerController>().CooperativeHose = null;
            base.Drop(holder);
            PickupSide = 0;
            if (hose) hose.ReleaseTeam();
        }
        private void OnDisable()
        {
            if (Application.isPlaying && hose) hose.ReleaseTeam();
            dropped.Remove(this);
        }
    }
}
