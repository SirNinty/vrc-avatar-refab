// Part of step 5 of VRC Avatar Refab: PhysBone settings as MagicaCloth 2.
//
// SOMNIUM_TOOLKIT_MAGICACLOTH is switched on by MagicaClothCheck.cs when MagicaCloth 2 is in the project.
// If you removed MagicaCloth 2 and get errors here, take that word out of Project Settings > Player > Scripting Define Symbols.

#if SOMNIUM_TOOLKIT_MAGICACLOTH
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MagicaCloth2;
using UnityEditor;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    internal class MagicaPhysics : PhysicsSystem
    {
        const int MaxCloths = 50, MaxColliders = 64; // from Somnium's documentation

        public override string Name { get { return "MagicaCloth 2"; } }
        public override string Prefix { get { return "MC_"; } }
        public override bool CanIgnore { get { return false; } }
        public override bool CanKeepInside { get { return false; } }

        public override void AddPhysics(GameObject on, PhysicsPage.Group group, List<Component> colliders, float size)
        {
            var cloth = on.AddComponent<MagicaCloth>();
            Apply(cloth.SerializeData, group);
            cloth.SerializeData.colliderCollisionConstraint.colliderList.AddRange(colliders.Cast<ColliderComponent>());
            EditorUtility.SetDirty(cloth);
        }

        public override Component AddCollider(GameObject on, int kind, float radius, float height, bool inside)
        {
            if (kind == 2) return on.AddComponent<MagicaPlaneCollider>();
            if (kind == 0)
            {
                var sphere = on.AddComponent<MagicaSphereCollider>();
                sphere.SetSizeX(radius);
                return sphere;
            }
            var capsule = on.AddComponent<MagicaCapsuleCollider>();
            capsule.direction = MagicaCapsuleCollider.Direction.Y;
            capsule.alignedOnCenter = true;
            capsule.SetSize(radius, radius, height);
            return capsule;
        }

        public override void Report(Transform root, StringBuilder log, List<string> warnings)
        {
            Total("MagicaCloth components", root.GetComponentsInChildren<MagicaCloth>(true).Length, MaxCloths, log, warnings);
            Total("MagicaCloth colliders", root.GetComponentsInChildren<ColliderComponent>(true).Length, MaxColliders, log, warnings);
        }

        static void Apply(ClothSerializeData data, PhysicsPage.Group group)
        {
            var from = group.Settings;
            data.clothType = ClothProcess.ClothType.BoneCloth;
            data.rootBones = group.Starts;
            data.connectionMode = RenderSetupData.BoneConnectionMode.Line;
            data.rootRotation = 1f; // the first bone of a PhysBone turns fully too
            data.rotationalInterpolation = 1f;
            data.animationPoseRatio = from.Animated ? 1f : 0f;

            data.gravity = Mathf.Clamp(Mathf.Abs(from.Gravity) * 5f, 0f, 10f); // 5 is MagicaCloth's normal gravity
            data.gravityDirection = new Vector3(0f, from.Gravity < 0f ? 1f : -1f, 0f);
            data.gravityFalloff = Mathf.Clamp01(from.GravityFalloff);
            data.damping.SetValue(Mathf.Lerp(0.3f, 0.08f, from.Spring));
            SetCurve(data.radius, Mathf.Max(group.Radius, 0.003f), from.RadiusCurve);

            data.angleRestorationConstraint.useAngleRestoration = true;
            data.angleRestorationConstraint.stiffness.SetValue(Mathf.Clamp(0.5f * Mathf.Sqrt(Mathf.Max(0f, from.Pull)) + 0.3f * from.Stiffness, 0.05f, 1f));
            data.angleRestorationConstraint.velocityAttenuation = Mathf.Lerp(0.9f, 0.55f, from.Spring);
            float angle = PhysicsPage.Angle(from);
            data.angleLimitConstraint.useAngleLimit = angle < 180f;
            SetCurve(data.angleLimitConstraint.limitAngle, angle, from.Limit == 0 ? null : from.AngleCurve);
            data.angleLimitConstraint.stiffness = 1f;
            // A hard limit makes long chains shake without end once they lie on something, such as a braid on the floor.
            // These are the values of MagicaCloth's own preset for long hair.
            if (group.Starts.Max(s => PhysicsPage.Depth(s, group.Ignore)) > 6)
            {
                data.angleLimitConstraint.stiffness = 0.3f;
                data.angleRestorationConstraint.velocityAttenuation = Mathf.Max(data.angleRestorationConstraint.velocityAttenuation, 0.8f);
            }

            // Without any inertia nothing swings at all. VRChat avatars do use the full amount, to ignore only walking around.
            float loose = 1f - Mathf.Clamp01(from.Immobile);
            bool walkingOnly = from.ImmobileKind == 2 || from.ImmobileKind == 0 && loose < 0.01f;
            data.inertiaConstraint.worldInertia = Mathf.Max(loose, 0.2f);
            data.inertiaConstraint.localInertia = walkingOnly ? 1f : Mathf.Max(loose, 0.05f);
            data.colliderCollisionConstraint.mode = ColliderCollisionConstraint.Mode.Point;
        }

        static void SetCurve(CurveSerializeData to, float value, AnimationCurve curve)
        {
            if (curve != null && curve.length > 1) to.SetValue(value, curve);
            else to.SetValue(value);
        }
    }
}
#endif
