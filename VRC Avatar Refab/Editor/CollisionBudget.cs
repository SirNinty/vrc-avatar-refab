// Part of step 5 of VRC Avatar Refab: which colliders each chain keeps, when a physics system has a limit on collision checks.
//
// Every moving bone is checked against every collider of its component, so long hair with a dozen colliders goes far over the limit.
// Most of those checks are wasted: a fringe never reaches an elbow. This keeps the colliders that a chain is most likely to hit.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal static class CollisionBudget
    {
        internal class Shape
        {
            public Vector3 Position, Up;
            public int Kind; // 0 sphere, 1 capsule along Up, 2 plane facing Up
            public float Radius, Height;
            public bool Inside; // keeps bones in, so it always matters
            public bool Hand; // goes anywhere, so its place in the scene says nothing
        }

        // One chain, or several that have to keep the same colliders.
        internal class Unit
        {
            public List<Vector3> Bones = new List<Vector3>(); // without the first bone of a chain, which stays in place
            public List<float> Lengths = new List<float>(); // from the start of the chain to each of those bones
            public List<float> Give = new List<float>(); // how far the bend limits let each of those bones move out of place
            public float Radius, Angle; // Angle is how far a bone may bend, up to 180
            public int Cost; // the number of moving bones, as Somnium counts them
            public List<int> Wanted = new List<int>(); // the colliders it had in VRChat, by number
            public List<int> Kept = new List<int>();
        }

        class Pair
        {
            public Unit Unit;
            public int Collider, Place;
            public float Score;
        }

        // Fills Kept. Returns the number of checks that are left.
        public static int Choose(List<Unit> units, List<Shape> shapes, int limit)
        {
            foreach (var unit in units) unit.Kept = new List<int>();
            var open = units.SelectMany((u, i) => u.Wanted.Distinct().Select(c => new Pair { Unit = u, Place = i, Collider = c, Score = Score(u, shapes[c]) })).Where(p => p.Score > 0.01f).ToList();
            int used = 0;
            while (open.Count > 0)
            {
                // Each next collider on the same chain counts for less, so every chain gets its best one before another gets its fifth.
                // The second hand doesn't, so a chain gets both.
                var best = open.OrderByDescending(p => p.Score * Mathf.Pow(0.8f, p.Unit.Kept.Count(c => !shapes[p.Collider].Hand || !shapes[c].Hand)))
                    .ThenBy(p => p.Unit.Cost).ThenBy(p => p.Place).ThenBy(p => p.Collider).First();
                open.Remove(best);
                if (used + best.Unit.Cost > limit) continue; // a smaller one may still fit
                best.Unit.Kept.Add(best.Collider);
                used += best.Unit.Cost;
            }
            foreach (var unit in units)
            {
                // One hand that works and one that doesn't would look like a fault.
                if (unit.Wanted.Count(c => shapes[c].Hand) == 2 && unit.Kept.Count(c => shapes[c].Hand) == 1) used -= unit.Kept.RemoveAll(c => shapes[c].Hand) * unit.Cost;
                unit.Kept.Sort();
            }
            return used;
        }

        // How likely the bones are to touch this collider, from 0 to 1.
        internal static float Score(Unit unit, Shape shape)
        {
            if (shape.Inside) return 1f;
            // Short parts such as ears are what people touch, and they cost little.
            if (shape.Hand) return 0.6f / Mathf.Sqrt(Mathf.Max(1, unit.Cost));
            if (unit.Bones.Count == 0) return 0f;
            float bend = 2f * Mathf.Sin(Mathf.Min(unit.Angle, 90f) * 0.5f * Mathf.Deg2Rad), sum = 0f;
            for (int i = 0; i < unit.Bones.Count; i++)
            {
                float gap = Distance(unit.Bones[i], shape) - unit.Radius, reach = unit.Lengths[i] * bend;
                sum += gap <= 0f ? 1f : reach <= 0f ? 0f : Mathf.Clamp01(1f - gap / reach);
            }
            return sum / unit.Bones.Count;
        }

        // Hair that rests against the head already touches its collider. Dynamic Bone would push it away for good, and it would seem to float.
        // VRChat pushes it too, but only as far as the bend limits allow: a stiff fringe stays, and a long braid is held away from the hips.
        // A collider that would push a bone much further than its limits can't be used at all: this says which ones.
        internal static bool Buried(Unit unit, Shape shape)
        {
            return !shape.Inside && !shape.Hand && unit.Bones.Where((b, i) => Distance(b, shape) + unit.Give[i] < unit.Radius * 0.25f).Any();
        }

        // For the others, the bone gets thinner until it isn't pushed further than that.
        internal static float Room(Vector3 bone, float give, float radius, IEnumerable<Shape> shapes)
        {
            foreach (var shape in shapes) if (!shape.Inside && !shape.Hand) radius = Mathf.Min(radius, Mathf.Max(0f, Distance(bone, shape) + give));
            return radius;
        }

        // From a point to the surface. Below 0 is inside.
        internal static float Distance(Vector3 point, Shape shape)
        {
            var from = point - shape.Position;
            if (shape.Kind == 2) return Vector3.Dot(from, shape.Up);
            float half = shape.Kind == 1 ? Mathf.Max(0f, shape.Height * 0.5f - shape.Radius) : 0f;
            float along = Mathf.Clamp(Vector3.Dot(from, shape.Up), -half, half);
            return (from - shape.Up * along).magnitude - shape.Radius;
        }
    }
}
