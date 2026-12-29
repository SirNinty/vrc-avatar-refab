// Part of step 5 of VRC Avatar Refab: keeps the floor collider at the feet in Play mode.
//
// Without a standing animation, Unity sinks an avatar until its hips are at the ground. A floor collider then sits at hip height,
// so long hair and tails lie flat on it. In Somnium the avatar stands, and the floor is where it should be.
// This lowers it during Play mode only: Unity puts it back when Play mode ends.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SomniumAvatarToolkit
{
    [InitializeOnLoad]
    internal static class PlayFloor
    {
        static readonly HashSet<Component> done = new HashSet<Component>();
        static double next;

        static PlayFloor()
        {
            EditorApplication.update += Update;
        }

        static void Update()
        {
            if (!Application.isPlaying)
            {
                if (done.Count > 0) done.Clear();
                return;
            }
            if (EditorApplication.timeSinceStartup < next) return;
            next = EditorApplication.timeSinceStartup + 0.5;
            if (Time.frameCount < 3) return; // the animator has to pose the avatar first

            foreach (var animator in SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<Animator>()))
            {
                if (!animator.isHuman) continue;
                var root = animator.transform;
                var floors = root.GetComponentsInChildren<MonoBehaviour>().Where(c => IsFloor(c, root) && !done.Contains(c)).ToList();
                if (floors.Count == 0) continue;
                var feet = new[] { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes }.Select(b => animator.GetBoneTransform(b)).Where(t => t != null).ToList();
                if (feet.Count == 0) continue;
                if (feet.Min(f => root.InverseTransformPoint(f.position).y) > -0.1f) continue; // it stands
                // As far below the hips as when it stands. Its knees are bent now, so at its feet the floor would still be too high for long hair.
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                float down = root.InverseTransformPoint(hips.position).y - animator.humanScale * 1.05f / Mathf.Max(Mathf.Abs(root.lossyScale.y), 0.00001f);
                if (down > -0.1f) continue;
                foreach (var floor in floors)
                {
                    done.Add(floor);
                    floor.transform.position += root.TransformVector(Vector3.up * down);
                }
                Debug.Log("VRC Avatar Refab: " + root.name + " has no standing pose in Play mode, so it sinks into the ground. Its floor collider was lowered to standing height until Play mode ends. In Somnium the avatar stands, so nothing needs to change.", root);
            }
        }

        static bool IsFloor(MonoBehaviour part, Transform root)
        {
            if (part == null || !part.name.StartsWith("MC_Collider_") && !part.name.StartsWith("DB_Collider_")) return false;
            string type = part.GetType().Name;
            return (type == "MagicaPlaneCollider" || type == "DynamicBonePlaneCollider") && Mathf.Abs(root.InverseTransformPoint(part.transform.position).y) < 0.1f;
        }
    }
}
