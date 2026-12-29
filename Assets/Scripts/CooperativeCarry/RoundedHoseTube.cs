using System.Collections.Generic;
using HPhysic;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    // Quadratic B-spline through the contact and guide points. The render mesh
    // uses parallel-transported rings, independent of the low-resolution springs.
    internal sealed class RoundedHoseTube
    {
        private const int Steps = 10, Sides = 16, Knots = 12;
        internal const float GripRadius = .15f;
        private const int Rings = Steps * Knots + 1;
        private readonly PhysicCable cable;
        private readonly List<Renderer> replaced = new();
        private readonly Mesh mesh;
        private readonly MeshRenderer surface;
        private readonly MeshRenderer gripMarker;
        private readonly Vector3[] knots = new Vector3[Knots];
        private readonly Vector3[] centers = new Vector3[Rings];
        private readonly Vector3[] vertices = new Vector3[Rings * Sides], normals = new Vector3[Rings * Sides];
        private readonly Vector2[] circle = new Vector2[Sides];
        private bool guidingTeam;
        internal Quaternion RearTurn { get; private set; } = Quaternion.identity;
        private readonly MeshRenderer endBall, endBarrel;
        private readonly Transform nozzleHead, barrel, handle, bracket;
        internal Vector3 Contact(bool rear, bool supporting)
        {
            if (rear) return centers[supporting ? 35 : 25];
            return handle.position;
        }

        public RoundedHoseTube(PhysicCable cable, CooperativeHoseGrip rear)
        {
            this.cable = cable;
            gripMarker = rear.GetComponentInChildren<MeshRenderer>();
            int end = cable.Points.Count - 1;
            // Replace only the filler renderers. The authentic outlet and
            // spray origin remain attached to the unmodified physics chain.
            endBall = cable.Points[end].Find("Point").GetComponent<MeshRenderer>();
            endBarrel = cable.Points[end].Find("Cylinder").GetComponent<MeshRenderer>();
            nozzleHead = cable.Points[end].Find("CableContactMale/male");
            var shaft = new GameObject("Demo Nozzle Barrel", typeof(MeshFilter), typeof(MeshRenderer));
            shaft.layer = endBarrel.gameObject.layer;
            shaft.GetComponent<MeshFilter>().sharedMesh = endBarrel.GetComponent<MeshFilter>().sharedMesh;
            shaft.GetComponent<MeshRenderer>().sharedMaterial = nozzleHead.Find("Main").GetComponent<MeshRenderer>().sharedMaterial;
            barrel = shaft.transform;
            barrel.SetParent(cable.transform, false);
            handle = Object.Instantiate(barrel, cable.transform, false);
            handle.name = "Demo Nozzle Handle";
            bracket = Object.Instantiate(barrel, cable.transform, false);
            bracket.name = "Demo Nozzle Bracket";
            for (int i = end - 4; i < end; i++)
            {
                Add(cable.Connectors[i]);
                if (i > end - 4) Add(cable.Points[i]);
            }
            var go = new GameObject("Demo Hose Surface", typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(cable.transform, false);
            go.layer = cable.gameObject.layer;
            surface = go.GetComponent<MeshRenderer>();
            surface.sharedMaterial = cable.Points[end - 3].GetComponentInChildren<MeshRenderer>().sharedMaterial;
            mesh = new Mesh { name = "Rounded hose span" };
            mesh.MarkDynamic();
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            for (int i = 0; i < Sides; i++)
            {
                float angle = i * 2f * Mathf.PI / Sides;
                circle[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
            var triangles = new int[(Rings - 1) * Sides * 6];
            int k = 0;
            for (int ring = 0; ring < Rings - 1; ring++)
                for (int i = 0; i < Sides; i++)
                {
                    int a = ring * Sides + i, b = ring * Sides + (i + 1) % Sides;
                    triangles[k++] = a; triangles[k++] = b; triangles[k++] = a + Sides;
                    triangles[k++] = b; triangles[k++] = b + Sides; triangles[k++] = a + Sides;
                }
            mesh.vertices = vertices;
            mesh.triangles = triangles;
        }

        private void Add(Transform parent)
        {
            foreach (var r in parent.GetComponentsInChildren<MeshRenderer>())
                if (r.enabled && !r.forceRenderingOff) replaced.Add(r);
        }

        public void Hide()
        {
            guidingTeam = false;
            if (surface) surface.enabled = false;
            if (barrel) barrel.gameObject.SetActive(false);
            if (handle) handle.gameObject.SetActive(false);
            if (bracket) bracket.gameObject.SetActive(false);
            if (endBall) endBall.forceRenderingOff = false;
            if (endBarrel) endBarrel.forceRenderingOff = false;
            if (gripMarker) gripMarker.forceRenderingOff = false;
            foreach (var r in replaced) if (r) r.forceRenderingOff = false;
        }

        public void Dispose()
        {
            Hide();
            if (surface) Object.Destroy(surface.gameObject);
            if (barrel) Object.Destroy(barrel.gameObject);
            if (handle) Object.Destroy(handle.gameObject);
            if (bracket) Object.Destroy(bracket.gameObject);
            Object.Destroy(mesh);
        }

        private static Vector3 Mount(CooperativeHoseGrip station, float x, float y, float z)
        {
            Transform t = station.Holder.transform;
            return t.position + t.rotation * new Vector3(HoseGripProvider.ShoulderCenter + station.PickupSide * x, y, z);
        }

        public void Draw(CooperativeHoseGrip front, CooperativeHoseGrip rear, Vector3 rearTravel, float frontReach)
        {
            surface.enabled = true;
            endBall.forceRenderingOff = endBarrel.forceRenderingOff = front.Holder;
            if (gripMarker) gripMarker.forceRenderingOff = rear.Holder;
            foreach (var r in replaced) r.forceRenderingOff = true;
            var points = cable.Points;
            int end = points.Count - 1;
            knots[0] = points[end - 4].position;
            knots[1] = rear.Holder ? Mount(rear, .56f, .42f, -.19f) : points[end - 3].position;
            knots[2] = rear.Holder ? Mount(rear, .52f, .38f, .16f) : Vector3.Lerp(knots[1], points[end - 2].position, .3f);
            knots[3] = rear.Holder ? Mount(rear, .205f, .235f, .425f) : Vector3.Lerp(knots[1], points[end - 2].position, .65f);
            // Prevent a visible pop when physics chooses a different detour.
            // Only filter free bends, never lag the hands or the nozzle.
            bool team = front.Holder && rear.Holder;
            float blend = team && guidingTeam ? 1f - Mathf.Exp(-24f * Time.deltaTime) : 1f;
            // On opposite sides leave the supporting hand in the direction of
            // the crossing, without doubling back to the outside of the elbow.
            bool crossing = team && front.PickupSide != rear.PickupSide;
            Vector3 guide = points[end - 2].position;
            if (team) guide = Mount(front, crossing ? .39f : .54f, .18f, -.50f);
            knots[5] = Vector3.Lerp(knots[5], guide, blend);
            if (team)
            {
                // A supported hose hangs below the chin in the free span,
                // including while the rear operator turns or takes a stride.
                knots[5].y = knots[3].y - .075f;
            }
            guidingTeam = team;
            knots[4] = rear.Holder ? Mount(rear, crossing ? .04f : .29f, .228f, .54f) : Vector3.Lerp(knots[3], knots[5], .5f);
            for (int i = 1; i <= 4; i++) knots[i] += rearTravel;
            barrel.gameObject.SetActive(front.Holder);
            handle.gameObject.SetActive(front.Holder);
            bracket.gameObject.SetActive(front.Holder);
            if (front.Holder)
            {
                // The supply hose follows the pickup side. Both hands brace
                // the same forward-facing nozzle below the muzzle.
                Vector3 forward = nozzleHead.forward;
                Vector3 tip = nozzleHead.position;
                Vector3 socket = tip - forward * .212f;
                knots[6] = Mount(front, .57f, .18f, -.27f);
                knots[7] = Mount(front, .56f, .13f, .13f);
                knots[8] = Mount(front, .455f, .075f, .47f);
                knots[9] = Mount(front, .17f, .055f, .55f);
                knots[10] = socket - forward * .045f;
                knots[11] = socket;
                FitCylinder(barrel, socket, tip, GripRadius);
                Vector3 center = DemoHosePresentation.HandleCenter(front, frontReach);
                FitCylinder(bracket, center, socket + forward * .045f + nozzleHead.up * .095f, .036f);
                Vector3 half = nozzleHead.right * .25f;
                FitCylinder(handle, center - half, center + half, .022f);
            }
            else
            {
                knots[6] = points[end - 1].position;
                knots[11] = points[end].position;
                for (int i = 7; i <= 10; i++)
                    knots[i] = Vector3.Lerp(knots[6], knots[11], (i - 6) * .2f);
            }
            for (int i = 0; i < Knots; i++)
            {
                Vector3 p = knots[i];
                Vector3 a = (knots[Mathf.Max(0, i-1)] + p) * .5f;
                Vector3 b = (p + knots[Mathf.Min(Knots-1, i+1)]) * .5f;
                for (int j = 0; j < Steps; j++)
                {
                    float t = j / (float)Steps;
                    centers[i * Steps + j] = a * ((1-t)*(1-t)) + p * (2*t*(1-t)) + b * (t*t);
                }
            }
            centers[Rings-1] = knots[Knots-1];
            Vector3 up = Vector3.up;
            var toLocal = surface.transform.worldToLocalMatrix;
            Vector3 frontCenter = BodyCenter(front.Holder);
            Vector3 rearCenter = BodyCenter(rear.Holder);
            // Turn the two grips and their neighbouring rings together. Clipping
            // each ring independently folds the hose through the support palm.
            RearTurn = team ? ClearGripArc(frontCenter, rearCenter, rear.PickupSide) : Quaternion.identity;
            for (int i = 1; i < Rings - 1; i++)
            {
                float frontRadius = Mathf.SmoothStep(.39f, .275f, (i - 68) / 12f) + GripRadius;
                float rearRadius = Mathf.SmoothStep(.39f, .275f, Mathf.Min(i - 8, 52 - i) / 12f) + GripRadius;
                if (front.Holder) ClearBody(ref centers[i], frontCenter, frontRadius);
                if (rear.Holder) ClearBody(ref centers[i], rearCenter, rearRadius);
                if (team) ClearOverlap(ref centers[i], frontCenter, rearCenter, frontRadius, rearRadius);
            }
            for (int i = 0; i < Rings; i++)
            {
                Vector3 tangent = centers[Mathf.Min(Rings-1,i+1)] - centers[Mathf.Max(0,i-1)];
                Vector3.OrthoNormalize(ref tangent, ref up);
                Vector3 cross = Vector3.Cross(tangent, up);
                for (int j = 0; j < Sides; j++)
                {
                    Vector3 n = up * circle[j].x + cross * circle[j].y;
                    vertices[i * Sides + j] = toLocal.MultiplyPoint3x4(centers[i] + n * GripRadius);
                    normals[i * Sides + j] = toLocal.MultiplyVector(n);
                }
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.RecalculateBounds();
        }

        private Quaternion ClearGripArc(Vector3 front, Vector3 rear, int side)
        {
            Vector3 toFront = Vector3.ProjectOnPlane(front - rear, Vector3.up);
            float distance = toFront.magnitude;
            if (distance < .001f || distance > 1.4f) return Quaternion.identity;
            const float radius = .39f + GripRadius;
            float turn = 0;
            // The pads and fingers span six rings either side of seats 25 and 35.
            for (int i = 19; i <= 41; ++i)
            {
                Vector3 radial = Vector3.ProjectOnPlane(centers[i] - rear, Vector3.up);
                float r = Mathf.Max(radial.magnitude, .275f + GripRadius);
                float cosine = (distance * distance + r * r - radius * radius) / (2f * distance * r);
                if (cosine >= 1f) continue;
                float angle = Mathf.Acos(Mathf.Clamp(cosine,-1f,1f)) * Mathf.Rad2Deg;
                float current = side * Vector3.SignedAngle(toFront, radial, Vector3.up);
                if (Mathf.Abs(current) < angle)
                    turn = Mathf.Max(turn, angle - current);
            }
            if (turn <= .001f) return Quaternion.identity;
            var rotation = Quaternion.AngleAxis(side * Mathf.Min(65f,turn),Vector3.up);
            for (int i = 6; i < 55; ++i)
            {
                float blend = Mathf.SmoothStep(0f, 1f, Mathf.Min(i - 6, 55 - i) / 13f);
                centers[i] = rear + Quaternion.Slerp(Quaternion.identity,rotation,blend) * (centers[i] - rear);
            }
            return rotation;
        }

        private void FitCylinder(Transform part, Vector3 from, Vector3 to, float radius)
        {
            Vector3 axis = to - from;
            part.SetPositionAndRotation((from + to) * .5f, Quaternion.FromToRotation(Vector3.up, axis));
            part.localScale = new Vector3(radius * 2f, axis.magnitude * .5f, radius * 2f) / cable.transform.lossyScale.x;
        }

        private static Vector3 BodyCenter(Component holder) => holder
            ? holder.transform.position + holder.transform.right * HoseGripProvider.ShoulderCenter
            : Vector3.zero;

        private static void ClearBody(ref Vector3 p, Vector3 center, float keepOut)
        {
            Vector3 delta = Vector3.ProjectOnPlane(p - center, Vector3.up);
            float distance = delta.magnitude;
            if (distance < keepOut)
                p += distance > .0001f ? delta * ((keepOut - distance) / distance) : Vector3.forward * keepOut;
        }

        // When the players stand side by side, clearing the rear body can
        // push a ring back inside the front body. Use the nearer intersection
        // of the two clearance circles so both constraints hold at once.
        private static void ClearOverlap(ref Vector3 p, Vector3 a, Vector3 b, float ra, float rb)
        {
            a.y = b.y = p.y;
            if ((p - a).sqrMagnitude >= ra * ra - .000001f) return;
            float distance = Vector3.Distance(a, b);
            if (distance <= Mathf.Abs(ra - rb))
            {
                ClearBody(ref p, a, ra);
                return;
            }
            Vector3 axis = (b - a) / distance;
            Vector3 side = Vector3.Cross(Vector3.up, axis);
            float along = (ra * ra - rb * rb + distance * distance) / (2f * distance);
            float offset = Mathf.Sqrt(Mathf.Max(0f, ra * ra - along * along));
            p = a + axis * along + side * (Mathf.Sign(Vector3.Dot(p - a, side)) * offset);
        }
    }
}
