// Part of step 7 of VRC Avatar Refab: finds where on the body the things sit that a toggle switches.
//
// Names of toggles can be misspelled, in another language, or say nothing. The bones that a mesh follows always tell where it is worn.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace SomniumAvatarToolkit
{
    class BodyPlaces
    {
        const float Clear = 0.6f; // this share of the points has to be in one place

        readonly Transform root;
        readonly Dictionary<Transform, string> bones = new Dictionary<Transform, string>();
        readonly Dictionary<Renderer, Dictionary<int, Dictionary<string, int>>> counted = new Dictionary<Renderer, Dictionary<int, Dictionary<string, int>>>();
        readonly Dictionary<AnimationClip, Dictionary<string, int>> clips = new Dictionary<AnimationClip, Dictionary<string, int>>();
        readonly Renderer body;

        BodyPlaces(GameObject avatar)
        {
            root = avatar.transform;
            var animator = avatar.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
                for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
                {
                    var found = animator.GetBoneTransform(bone);
                    if (found != null) bones[found] = PlaceOf(bone);
                }
            // The body changes with most clothes, so it says nothing about where they sit.
            body = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
        }

        // The place for each parameter whose meshes sit clearly in one place.
        public static Dictionary<string, string> Find(GameObject avatar, AnimatorController controller)
        {
            var places = new Dictionary<string, string>();
            var search = new BodyPlaces(avatar);
            if (search.bones.Count == 0) return places;
            var votes = new Dictionary<string, Dictionary<string, int>>();
            foreach (var layer in controller.layers.Where(l => l.stateMachine != null)) search.Read(layer.stateMachine, votes);
            foreach (var pair in votes)
            {
                int all = pair.Value.Values.Sum();
                var most = pair.Value.OrderByDescending(v => v.Value).FirstOrDefault();
                if (all > 0 && most.Value >= all * Clear) places[pair.Key] = most.Key;
            }
            return places;
        }

        static string PlaceOf(HumanBodyBones bone)
        {
            string name = bone.ToString();
            if (name.Contains("Leg") || name.Contains("Foot") || name.Contains("Toes")) return "Legs";
            if (name.Contains("Arm") || name.Contains("Hand") || Regex.IsMatch(name, "Thumb|Index|Middle|Ring|Little")) return "Arms";
            if (bone == HumanBodyBones.Hips || bone == HumanBodyBones.Spine) return "Waist";
            if (bone == HumanBodyBones.Neck) return "Neck";
            return name.Contains("Chest") || name.Contains("Shoulder") ? "Chest" : "Head"; // Head, Jaw and the eyes
        }

        void Read(AnimatorStateMachine machine, Dictionary<string, Dictionary<string, int>> votes)
        {
            var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions).Concat(machine.states.SelectMany(s => s.state.transitions));
            foreach (var child in machine.stateMachines)
            {
                transitions = transitions.Concat(machine.GetStateMachineTransitions(child.stateMachine));
                Read(child.stateMachine, votes);
            }
            foreach (var transition in transitions)
            {
                var clip = transition.destinationState != null ? transition.destinationState.motion as AnimationClip : null;
                if (clip == null) continue;
                foreach (string parameter in transition.conditions.Select(c => c.parameter).Distinct())
                {
                    Dictionary<string, int> found;
                    if (!votes.TryGetValue(parameter, out found)) votes.Add(parameter, found = new Dictionary<string, int>());
                    Add(found, SwitchedBy(clip));
                }
            }
        }

        static void Add(Dictionary<string, int> to, Dictionary<string, int> from)
        {
            foreach (var pair in from)
            {
                int now;
                to.TryGetValue(pair.Key, out now);
                to[pair.Key] = now + pair.Value;
            }
        }

        // How many points of the meshes that a clip switches on or off are in each place.
        Dictionary<string, int> SwitchedBy(AnimationClip clip)
        {
            Dictionary<string, int> found;
            if (clips.TryGetValue(clip, out found)) return found;
            clips.Add(clip, found = new Dictionary<string, int>());
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var tile = Regex.Match(binding.propertyName, "^material\\._UDIMDiscardRow([0-3])_([0-3])");
                if (!tile.Success && binding.propertyName != "m_IsActive" && binding.propertyName != "m_Enabled") continue;
                var target = root.Find(binding.path);
                if (target == null || target == root) continue;
                var renderers = tile.Success || binding.propertyName == "m_Enabled" ? target.GetComponents<Renderer>() : target.GetComponentsInChildren<Renderer>(true);
                int number = tile.Success ? int.Parse(tile.Groups[1].Value) * 4 + int.Parse(tile.Groups[2].Value) : -1;
                foreach (var renderer in renderers.Where(r => r != body))
                {
                    var places = Count(renderer);
                    if (number < 0) foreach (var part in places.Values) Add(found, part);
                    else if (places.ContainsKey(number)) Add(found, places[number]);
                }
            }
            return found;
        }

        // The points of a mesh by UV tile (-1 for a mesh without tiles) and place.
        Dictionary<int, Dictionary<string, int>> Count(Renderer renderer)
        {
            Dictionary<int, Dictionary<string, int>> found;
            if (counted.TryGetValue(renderer, out found)) return found;
            counted.Add(renderer, found = new Dictionary<int, Dictionary<string, int>>());
            var skinned = renderer as SkinnedMeshRenderer;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = skinned != null ? skinned.sharedMesh : renderer is MeshRenderer && filter != null ? filter.sharedMesh : null;
            if (mesh == null) return found;

            var uv = new List<Vector2>();
            var tiled = renderer.sharedMaterials.FirstOrDefault(m => m != null && Shaders.HidesTiles(m));
            if (tiled != null) mesh.GetUVs(Mathf.Clamp(Mathf.RoundToInt(tiled.GetFloat("_UDIMDiscardUV")), 0, 7), uv);
            string whole = PlaceOf(renderer.transform);
            var places = skinned != null ? skinned.bones.Select(PlaceOf).ToArray() : new string[0];
            var weights = skinned != null ? mesh.boneWeights : new BoneWeight[0]; // the heaviest bone comes first
            for (int i = 0; i < mesh.vertexCount; i++)
            {
                string place = i < weights.Length && weights[i].boneIndex0 < places.Length ? places[weights[i].boneIndex0] : whole;
                if (place == null) continue;
                int tile = -1;
                if (uv.Count == mesh.vertexCount)
                {
                    int x = Mathf.FloorToInt(uv[i].x), y = Mathf.FloorToInt(uv[i].y);
                    if (x >= 0 && x < 4 && y >= 0 && y < 4) tile = y * 4 + x;
                }
                Dictionary<string, int> part;
                if (!found.TryGetValue(tile, out part)) found.Add(tile, part = new Dictionary<string, int>());
                int now;
                part.TryGetValue(place, out now);
                part[place] = now + 1;
            }
            return found;
        }

        // A bone of its own, such as a strand of hair, belongs to the body part it hangs from.
        string PlaceOf(Transform bone)
        {
            for (var t = bone; t != null && t != root; t = t.parent)
            {
                string place;
                if (bones.TryGetValue(t, out place)) return place;
            }
            return null;
        }
    }
}
